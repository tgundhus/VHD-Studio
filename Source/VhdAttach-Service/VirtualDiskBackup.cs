using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using VhdAttach;

namespace VhdAttachCommon {

    /// <summary>
    /// Verified copies of virtual disk files, taken before any operation that changes a file in place.
    /// The SHA-256 used for verification can be retained for a later independent recheck.
    /// </summary>
    internal static class VirtualDiskBackup {

        private const long SafetyMargin = 256L * 1024 * 1024; //never fill the volume completely

        /// <summary>
        /// Returns the default backup file name next to the original: "name.backup-yyyyMMdd-HHmmss.ext".
        /// </summary>
        public static string GetDefaultBackupPath(string fileName) {
            var directory = Path.GetDirectoryName(fileName);
            var name = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            return Path.Combine(directory, name + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + extension);
        }

        /// <summary>
        /// True if the destination volume has room for a copy of the file (plus a safety margin).
        /// </summary>
        public static bool HasRoomFor(string fileName, string destinationPath, out long required, out long available) {
            required = checked(new FileInfo(fileName).Length + SafetyMargin);
            available = GetFreeSpace(destinationPath);
            return available >= required;
        }

        /// <summary>
        /// Copies the file and verifies the copy with SHA-256. Writers are blocked on the source during the copy.
        /// Reading, hashing and writing are pipelined; the copy is flushed to disk once and then re-read
        /// bypassing the file cache, so verification checks what is really on disk.
        /// Only partial or unverified output is removed on failure. A verified copy may still need repair.
        /// </summary>
        public static void Create(string fileName, string backupPath, IProgress<VirtualDiskProgress> progress, CancellationToken cancellationToken, Action verified = null) {
            CreateCore(fileName, backupPath, progress, cancellationToken, verified, forReplay: false);
        }

        internal static bool CanResume(string source) => ResumableBackup.IsSupported(source) && Path.IsPathFullyQualified(source)
            && source[1] == ':' && new DriveInfo(Path.GetPathRoot(source)).DriveType is DriveType.Fixed or DriveType.Removable;

        internal static string CreateMaintenanceBackup(string source, string backupPath, IProgress<VirtualDiskProgress> progress,
            CancellationToken token, bool resume, bool forReplay, Action verified, Func<string, long, bool> confirmTail, Action<string> recordHash) {
            if (!CanResume(source)) {
                if (resume) { throw new IOException("Only local disk image backups can be resumed."); }
                return CreateCore(source, backupPath, progress, token, verified, forReplay, recordHash);
            }
            var purpose = forReplay ? ResumableBackup.Purpose.ReplayBackup : ResumableBackup.Purpose.Maintenance;
            return ResumableBackup.RunOperation(source, backupPath, resume, purpose, progress, token, sha256 => {
                // A retained, byte-exact copy can still be useful if Windows rejects its structure.
                // Record the digest while pinned. Only the subsequent checks may authorize maintenance.
                recordHash?.Invoke(sha256);
                if (!forReplay) { CheckUsability(source, backupPath); }
                verified();
            }, confirmTail);
        }

        private static string CreateCore(string fileName, string backupPath, IProgress<VirtualDiskProgress> progress, CancellationToken cancellationToken, Action verified, bool forReplay, Action<string> recordHash = null) {
            backupPath = Path.GetFullPath(backupPath);
            if (File.Exists(backupPath)) { throw new IOException(string.Format("Backup file \"{0}\" already exists.", backupPath)); }
            if (!HasRoomFor(fileName, backupPath, out var required, out var available)) {
                throw new IOException(string.Format(CultureInfo.CurrentCulture, "Not enough free space for a backup ({0:#,##0} MB needed, {1:#,##0} MB available).", required / 1048576, available / 1048576));
            }

            SafeFileHandle owner = null;
            var preserveVerifiedCopy = false;
            var phase = System.Diagnostics.Stopwatch.StartNew();
            using var source = OpenForSequentialRead(fileName, FileShare.Read);
            var length = RandomAccess.GetLength(source);
            var total = length * 2; //copy + verification pass
            cancellationToken.ThrowIfCancellationRequested();
            try {
                byte[] sourceHash;
                using (var target = CreateOutput(backupPath, out var unbuffered)) {
                    // Keep an independent handle to this exact file until verification or cleanup ends.
                    // No path-based reopen may ever truncate, normalize or write the destination.
                    owner = HoldOutput(target, backupPath);
                    PlainFile.MakePlain(target);
                    RandomAccess.SetLength(target, length);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long readOffset = 0, writeOffset = 0;
                    Pipeline(
                        block => { //reader thread: read and hash
                            var n = RandomAccess.Read(source, block.AsSpan(), readOffset);
                            readOffset += n;
                            if (n > 0) { hash.AppendData(block.AsSpan(0, n)); }
                            return n;
                        },
                        (block, n) => { //writer: overlaps with the next read
                            var count = n;
                            if (unbuffered && ((count % Sector) != 0)) { //unbuffered writes must be whole sectors: pad the last block, trim afterwards
                                var padded = (count + Sector - 1) / Sector * Sector;
                                block.AsSpan(count, padded - count).Clear();
                                count = padded;
                            }
                            RandomAccess.Write(target, block.AsSpan(0, count), writeOffset);
                            writeOffset += n;
                            progress?.Report(new VirtualDiskProgress(writeOffset, total));
                        },
                        cancellationToken);
                    if (writeOffset != length) { throw new IOException("The source changed size during the backup."); }
                    var copyTime = phase.Elapsed;
                    if (RandomAccess.GetLength(target) != length) { RandomAccess.SetLength(target, length); } //drop the padding of the last sector
                    if (!NativeMethods.FlushFileBuffers(target)) { throw new Win32Exception(); } //one flush instead of write-through per block
                    LastTimings = (copyTime, phase.Elapsed - copyTime, TimeSpan.Zero);
                    sourceHash = hash.GetHashAndReset();
                }

                byte[] backupHash;
                using (var verify = OpenForSequentialRead(backupPath, FileShare.Read))
                {
                    RequireSameOutput(owner, verify);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    if (RandomAccess.GetLength(verify) != length) { throw new IOException("Backup verification failed: the copy has a different size."); }
                    long offset = 0, hashed = 0;
                    Pipeline(
                        block => {
                            var n = RandomAccess.Read(verify, block.AsSpan(), offset);
                            offset += n;
                            return n;
                        },
                        (block, n) => {
                            hash.AppendData(block.AsSpan(0, n));
                            hashed += n;
                            progress?.Report(new VirtualDiskProgress(length + hashed, length * 2));
                        },
                        cancellationToken);
                    backupHash = hash.GetHashAndReset();
                    if (!CryptographicOperations.FixedTimeEquals(sourceHash, backupHash)) {
                        throw new IOException("Backup verification failed: the copy does not match the original.");
                    }
                    // The verification handle still denies writers and deletion: capture identity
                    // here so a later recovery can refuse a substituted destination before writing.
                    preserveVerifiedCopy = true;
                    var digest = Convert.ToHexString(backupHash);
                    recordHash?.Invoke(digest);
                    verified?.Invoke();
                    LastTimings = (LastTimings.Copy, LastTimings.Flush, phase.Elapsed - LastTimings.Copy - LastTimings.Flush);
                    if (!forReplay) { CheckUsability(fileName, backupPath); }
                    return digest;
                }
            } catch (Exception error) {
                if (owner != null && !preserveVerifiedCopy) {
                    try { RemovePartialOutput(backupPath, owner); }
                    catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or Win32Exception) {
                        throw new IOException($"{error.Message}\n\nCould not safely remove the incomplete backup. Check '{backupPath}'. {cleanup.Message}", error);
                    }
                }
                throw;
            } finally {
                owner?.Dispose();
            }
        }

        private static void CheckUsability(string fileName, string backupPath) {
            if (VirtualDiskImage.IsVhdx(fileName) && VhdxHeader.Read(backupPath, denyWriters: true)?.HasPendingLog == true) {
                throw new IOException("The verified copy still has a pending VHDX log. The operation stopped. Keep the copy at " + backupPath);
            }
            try { EnsureUsableAsVirtualDisk(fileName, backupPath); }
            catch (IOException error) {
                throw new IOException(error.Message + "\n\nThe checksum-verified copy was retained at " + backupPath, error);
            }
        }

        /// <summary>
        /// A byte-exact backup made for Replay log necessarily still has the pending journal.
        /// Windows can refuse an information-only open until replay. Never open the backup
        /// for writing to test it, or let a different operation skip the normal usability check.
        /// </summary>
        internal sealed class PendingLogReplay : IDisposable {
            private readonly string FileName;
            private readonly VhdxHeader Selection;
            private readonly SafeFileHandle Source;
            private SafeFileHandle Backup;
            private string BackupPath;
            private bool BackupRequested;
            internal bool HasVerifiedBackup => this.Backup is { IsClosed: false };

            public PendingLogReplay(string fileName) {
                if (!VirtualDiskImage.IsVhdx(fileName)) { throw new ArgumentException("Log replay requires a VHDX image."); }
                this.FileName = Path.GetFullPath(fileName);
                // Deny writers and replacement from confirmation through the entire verification pass.
                this.Source = File.OpenHandle(this.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
                try {
                    this.Selection = VhdxHeader.Read(this.FileName, denyWriters: true);
                    const int MiB = 1024 * 1024;
                    if (this.Selection?.HasPendingLog != true || this.Selection.LogOffset < MiB || this.Selection.LogOffset % MiB != 0
                        || this.Selection.LogLength < MiB || this.Selection.LogLength % MiB != 0
                        || this.Selection.LogOffset > RandomAccess.GetLength(this.Source) - this.Selection.LogLength) {
                        throw new InvalidDataException("No valid pending VHDX log header was found. No replay was attempted.");
                    }
                } catch { this.Dispose(); throw; }
            }

            public string CreateBackup(string backupPath, IProgress<VirtualDiskProgress> progress, CancellationToken cancellationToken,
                bool resume = false, Func<string, long, bool> confirmTail = null, Action<string> recordHash = null) {
                if (this.BackupRequested || this.Source.IsClosed) { throw new InvalidOperationException("Select the image again before starting a new backup."); }
                this.BackupRequested = true;
                return CreateMaintenanceBackup(this.FileName, backupPath, progress, cancellationToken, resume, forReplay: true,
                    () => this.HoldVerifiedBackup(backupPath), confirmTail, recordHash);
            }

            private void HoldVerifiedBackup(string backupPath) {
                // Acquire the guard before the checksum reader closes. The copy stays read-only through replay.
                try {
                    this.Backup = File.OpenHandle(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    this.BackupPath = Path.GetFullPath(backupPath);
                    if (PlainFile.GetProblem(backupPath) != null || !this.MatchesSelection(backupPath)) {
                        throw new IOException("The backup does not have the expected storage attributes or pending VHDX header.");
                    }
                } catch (Exception error) {
                    this.Backup?.Dispose();
                    this.Backup = null;
                    throw new IOException("The checksum matched but the pending-log backup could not be validated. No replay was attempted. Keep the copy at " + backupPath + "\n\n" + error.Message, error);
                }
            }

            private bool MatchesSelection(string path) {
                var header = VhdxHeader.Read(path, denyWriters: true);
                return header != null && header.LogGuid == this.Selection.LogGuid && header.SequenceNumber == this.Selection.SequenceNumber
                    && header.FileWriteGuid == this.Selection.FileWriteGuid && header.DataWriteGuid == this.Selection.DataWriteGuid
                    && header.LogOffset == this.Selection.LogOffset && header.LogLength == this.Selection.LogLength;
            }

            public void Replay() {
                if (this.Source.IsClosed || (this.BackupRequested && (!this.HasVerifiedBackup
                    || PathGuard.GetIdentity(this.Backup) != PathGuard.GetIdentity(this.BackupPath))) || !this.MatchesSelection(this.FileName)) {
                    throw new IOException("The pending image or its backup could not be confirmed. No replay was attempted.");
                }
                // Keep the file pinned against replacement while allowing Windows to update its journal.
                using var pin = File.OpenHandle(this.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (PathGuard.GetIdentity(this.Source) != PathGuard.GetIdentity(pin)) {
                    throw new IOException("The selected image changed. No replay was attempted.");
                }
                if (StrictSafety.Enabled && !this.HasVerifiedBackup) {
                    throw new InvalidOperationException("Strict data safety requires a verified full backup before replay.");
                }
                ImageSession.ForImage(this.FileName)?.Begin(this.FileName, readOnly: true);
                this.Source.Dispose();
                VirtualDiskImage.ReplayLog(this.FileName);
                if (VhdxHeader.Read(this.FileName, denyWriters: true)?.HasPendingLog != false) {
                    throw new IOException("A clean VHDX header could not be confirmed after log replay.");
                }
            }

            public void Dispose() {
                this.Backup?.Dispose();
                this.Source.Dispose();
            }
        }

        /// <summary>
        /// Duration of the phases of the last backup (diagnostics and benchmarks).
        /// </summary>
        internal static (TimeSpan Copy, TimeSpan Flush, TimeSpan Verify) LastTimings;

        private const int BlockSize = 16 * 1024 * 1024; //multiple of every sector size
        private const int BlockCount = 4;
        private const int Sector = 4096; //covers 512-byte and 4K-native disks
        private const FileOptions NoBuffering = (FileOptions)0x20000000; //FILE_FLAG_NO_BUFFERING

        /// <summary>
        /// Opens for unbuffered sequential reading (reads the device, not the cache, and does not evict other data);
        /// falls back to buffered reads where unbuffered I/O is not supported.
        /// </summary>
        internal static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForSequentialRead(string fileName, FileShare share) {
            try {
                return File.OpenHandle(fileName, FileMode.Open, FileAccess.Read, share, NoBuffering | FileOptions.SequentialScan);
            } catch (IOException ex) when (ex.HResult == unchecked((int)0x80070057)) { //ERROR_INVALID_PARAMETER: file system without unbuffered support
                return File.OpenHandle(fileName, FileMode.Open, FileAccess.Read, share, FileOptions.SequentialScan);
            }
        }

        /// <summary>
        /// Both paths must create the file themselves. Nothing may truncate an existing destination.
        /// </summary>
        private static SafeFileHandle CreateOutput(string fileName, out bool unbuffered) {
            try {
                unbuffered = true;
                return File.OpenHandle(fileName, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, NoBuffering);
            } catch (IOException ex) when (ex.HResult == unchecked((int)0x80070057)) { //ERROR_INVALID_PARAMETER: no unbuffered support
                unbuffered = false;
                return File.OpenHandle(fileName, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            }
        }

        private static SafeFileHandle HoldOutput(SafeFileHandle target, string path) {
            // The writer still denies deletion. The retained reader keeps the original file ID
            // alive even during the handoff from that writer to the uncached checksum reader.
            SafeFileHandle owner = null;
            try {
                owner = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                RequireSameOutput(target, owner);
                return owner;
            } catch (Exception error) {
                owner?.Dispose();
                throw new IOException($"Could not confirm ownership of the new backup. Check '{path}' for an empty file. {error.Message}", error);
            }
        }

        internal static void RequireSameOutput(SafeFileHandle owner, SafeFileHandle candidate) {
            if (PathGuard.GetIdentity(owner) != PathGuard.GetIdentity(candidate)) {
                throw new IOException("The backup destination was replaced. The replacement was left untouched.");
            }
        }

        internal static void RemovePartialOutput(string path, SafeFileHandle owner) {
            // Open the directory entry itself, denying replacement or writes. Deletion applies
            // to this checked handle only. Never fall back to deleting the name.
            const uint deleteAndReadAttributes = 0x00010080;
            const uint openReparsePoint = 0x00200000;
            using var candidate = NativeMethods.CreateFile(path, deleteAndReadAttributes, FileShare.Read,
                IntPtr.Zero, FileMode.Open, openReparsePoint, IntPtr.Zero);
            if (candidate.IsInvalid) { throw new Win32Exception(); }
            RequireSameOutput(owner, candidate);
            const int fileDispositionInfo = 4;
            byte delete = 1;
            if (!NativeMethods.SetFileInformationByHandle(candidate, fileDispositionInfo, ref delete, 1)) { throw new Win32Exception(); }
        }

        /// <summary>
        /// A backup of a virtual disk is only useful if Windows can open it as one. Checked after the checksum matched.
        /// </summary>
        private static void EnsureUsableAsVirtualDisk(string sourceFileName, string backupPath) {
            var extension = Path.GetExtension(sourceFileName).ToLowerInvariant();
            if ((extension != ".vhd") && (extension != ".vhdx") && (extension != ".avhd") && (extension != ".avhdx")) { return; }
            var problem = PlainFile.GetProblem(backupPath);
            if (problem != null) { throw new IOException("The backup was copied correctly, but Windows cannot use it as a virtual disk because " + problem + "."); }
            try {
                VirtualDiskImage.GetDetails(backupPath);
            } catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is NotSupportedException || ex is System.ComponentModel.Win32Exception) {
                throw new IOException("The backup was copied correctly, but Windows cannot open it as a virtual disk: " + ex.Message, ex);
            }
        }

        /// <summary>
        /// Producer/consumer over a few sector-aligned blocks: the producer runs on its own thread so that
        /// reading overlaps with hashing or writing. Exceptions from either side are propagated.
        /// </summary>
        private static void Pipeline(Func<AlignedBlock, int> produce, Action<AlignedBlock, int> consume, CancellationToken cancellationToken) {
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var free = new System.Collections.Concurrent.BlockingCollection<AlignedBlock>())
            using (var full = new System.Collections.Concurrent.BlockingCollection<(AlignedBlock Block, int Count)>(BlockCount)) {
                for (int i = 0; i < BlockCount; i++) { free.Add(new AlignedBlock(BlockSize)); }
                var producer = System.Threading.Tasks.Task.Factory.StartNew(() => {
                    try {
                        while (true) {
                            var block = free.Take(stop.Token);
                            var n = produce(block);
                            if (n <= 0) { break; }
                            full.Add((block, n), stop.Token);
                        }
                    } finally {
                        full.CompleteAdding();
                    }
                }, stop.Token, System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default);
                try {
                    foreach (var item in full.GetConsumingEnumerable(stop.Token)) {
                        consume(item.Block, item.Count);
                        free.Add(item.Block);
                    }
                } catch {
                    stop.Cancel();
                    try { producer.Wait(); } catch (AggregateException) { }
                    throw;
                }
                try {
                    producer.Wait();
                } catch (AggregateException ex) {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException ?? ex).Throw();
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        /// <summary>
        /// Buffer whose start is aligned to 4 KiB, as unbuffered I/O requires (pinned, so the address never moves).
        /// </summary>
        internal sealed class AlignedBlock {
            private const int Alignment = 4096;
            private readonly byte[] Storage;
            private readonly int Offset;
            public readonly int Length;

            public AlignedBlock(int length) {
                this.Storage = GC.AllocateArray<byte>(length + Alignment, pinned: true);
                var address = (long)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(this.Storage, 0);
                this.Offset = (int)((Alignment - (address % Alignment)) % Alignment);
                this.Length = length;
            }

            public Span<byte> AsSpan() => new Span<byte>(this.Storage, this.Offset, this.Length);
            public Span<byte> AsSpan(int start, int count) => new Span<byte>(this.Storage, this.Offset + start, count);
        }
        public static long GetFreeSpace(string path) {
            var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path));
            if (!Path.EndsInDirectorySeparator(directory)) { directory += Path.DirectorySeparatorChar; }
            var success = NativeMethods.GetDiskFreeSpaceEx(directory, out var available, out _, out _);
            return ConfirmFreeSpace(success, available, Marshal.GetLastWin32Error());
        }

        internal static long ConfirmFreeSpace(bool success, ulong available, int error) {
            if (!success) {
                var cause = new Win32Exception(error);
                throw new IOException("Windows could not verify available disk space. Check the drive and try again. " + cause.Message, cause);
            }
            return checked((long)available);
        }


        private static class NativeMethods {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte information, uint size);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool FlushFileBuffers(Microsoft.Win32.SafeHandles.SafeFileHandle hFile);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetDiskFreeSpaceEx(string lpDirectoryName, out ulong lpFreeBytesAvailable, out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);
        }

    }
}
