using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using VhdAttachCommon;

namespace VhdAttach {
    /// <summary>Shared offline copy and verification. Only the caller can authorize subsequent disk changes.</summary>
    internal static class ResumableBackup {
        internal sealed record Progress(string Phase, long Current, long Total, double BytesPerSecond, TimeSpan? Remaining);
        internal enum Purpose { Manual, Maintenance, ReplayBackup, RecoveryCopy }
        private const int BlockSize = 4 * 1024 * 1024;
        private const long CheckpointInterval = 64L * 1024 * 1024;
        private const long Reserve = 256L * 1024 * 1024;

        internal static bool IsSupported(string source) =>
            Path.GetExtension(source)?.ToLowerInvariant() is ".vhd" or ".vhdx" or ".avhd" or ".avhdx" or ".vsux";

        internal static void RequireFileSize(long length, string fileSystem) {
            if (length > uint.MaxValue && fileSystem.StartsWith("FAT", StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("The destination file system cannot hold an image this large. Choose a different drive.");
            }
        }

        internal static void RequireRecoveryPaths(string source, string destination) {
            if (Path.GetExtension(source)?.ToLowerInvariant() is not (".vhdx" or ".vsux")
                || !string.Equals(Path.GetExtension(destination), ".vhdx", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Choose a standalone VHDX or VSUX source and a separate VHDX recovery copy.");
            }
        }

        private sealed class OperationProgress(IProgress<VirtualDiskProgress> target, long length) : IProgress<Progress> {
            public void Report(Progress p) => target.Report(new VirtualDiskProgress(
                p.Phase == "Verifying" ? length + p.Current : p.Current, 2 * length, p.Phase));
        }

        internal static string RunOperation(string source, string destination, bool resume, Purpose purpose,
            IProgress<VirtualDiskProgress> progress, CancellationToken token, Action<string> verified, Func<string, long, bool> confirmTail) =>
            Run(source, destination, resume, progress == null ? null : new OperationProgress(progress, new FileInfo(source).Length),
                token, confirmTail, verified, purpose);

        internal static string Run(string source, string destination, bool resume, IProgress<Progress> progress, CancellationToken token,
            Func<string, long, bool> confirmTail = null, Action<string> verified = null, Purpose purpose = Purpose.Manual) {
            token.ThrowIfCancellationRequested();
            source = LocalPath(source);
            destination = LocalPath(destination);
            bool recovery = purpose == Purpose.RecoveryCopy;
            if (recovery) { RequireRecoveryPaths(source, destination); }
            if (!recovery && (!IsSupported(source) || !string.Equals(Path.GetExtension(source), Path.GetExtension(destination), StringComparison.OrdinalIgnoreCase))) {
                throw new ArgumentException("Choose a new backup with the same disk image extension as the original.");
            }
            using var original = PathGuard.Open(source, directory: false, rejectHardLinks: true);
            using var folder = PathGuard.Open(Path.GetDirectoryName(destination), directory: true, rejectHardLinks: false);
            using var input = File.OpenHandle(original.FinalPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            if (VirtualDiskImage.IsAttached(original.FinalPath)) { throw new IOException("Safely detach the image before backing it up."); }
            var length = RandomAccess.GetLength(input);
            if (length == 0) { throw new IOException("The selected image is empty."); }
            RequireFileSize(length, new DriveInfo(Path.GetPathRoot(destination)).DriveFormat);
            var partial = destination + ".partial";
            var checkpoint = partial + ".resume";
            if (Path.Exists(destination) || (!resume && (Path.Exists(partial) || Path.Exists(checkpoint)))) {
                throw new IOException("The backup name is already in use. Choose a new name or open a matching partial backup.");
            }
            if (!resume) {
                if ((File.GetAttributes(folder.FinalPath) & FileAttributes.Encrypted) != 0) {
                    throw new IOException("Choose a backup folder without Windows EFS encryption.");
                }
                RequireRoom(destination, length);
            }
            token.ThrowIfCancellationRequested();

            using var output = OpenOwned(partial, resume, writable: true);
            using var receipt = OpenOwned(checkpoint, resume, writable: true);
            var identity = Identity(input, output, receipt, source, destination, purpose);
            if (!resume) { PlainFile.MakePlain(output); }
            var checkpoints = BackupCheckpoints.Open(receipt, identity, resume, allowLegacy: purpose == Purpose.Manual);
            long saved = RandomAccess.GetLength(output);
            if (saved < checkpoints.Offset || saved > length || (File.GetAttributes(output) & (FileAttributes.Compressed | FileAttributes.Encrypted | FileAttributes.SparseFile)) != 0) {
                throw new IOException("The partial file size or storage attributes changed. Choose a new backup name.");
            }
            if (resume) { RequireRoom(destination, length - saved); }
            var block = new VirtualDiskBackup.AlignedBlock(BlockSize);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // Recheck every byte, including both the authenticated prefix and any writes since its flush.
            // An interrupted final write is recoverable only beyond that prefix, with express consent.
            if (saved != 0) {
                var compare = new byte[BlockSize];
                var check = new Meter(progress, "Checking saved data", 0, saved);
                for (long offset = 0; offset < saved;) {
                    token.ThrowIfCancellationRequested();
                    long boundary = offset < checkpoints.Offset ? checkpoints.Offset : saved;
                    int size = (int)Math.Min(boundary - offset, BlockSize);
                    var bytes = block.AsSpan(0, size);
                    Read(input, bytes, offset);
                    Read(output, compare.AsSpan(0, size), offset);
                    if (!bytes.SequenceEqual(compare.AsSpan(0, size))) {
                        if (checkpoints.Legacy || offset < checkpoints.Offset || confirmTail == null) {
                            throw new IOException("Saved data differs from the original. The partial backup was left unchanged. Choose a new backup name.");
                        }
                        var preserved = partial + ".unverified-" + offset + "-" + Guid.NewGuid().ToString("N");
                        if (!confirmTail(preserved, saved - offset)) { throw new OperationCanceledException(token); }
                        // The preserved tail and remaining copy share a volume. The existing
                        // bytes in the partial are overwritten, so charge for the tail once.
                        RequireRoom(destination, length - saved, saved - offset);
                        PreserveTail(output, preserved, offset, saved, compare, token);
                        saved = offset;
                        break;
                    }
                    hash.AppendData(bytes);
                    check.Report(offset += size);
                    if (offset == checkpoints.Offset) { checkpoints.ValidatePrefix(hash.GetCurrentHash()); }
                }
            }

            var copy = new Meter(progress, "Copying", saved, length);
            long written = saved;
            try {
                for (long offset = saved; offset < length;) {
                    token.ThrowIfCancellationRequested();
                    int size = (int)Math.Min(length - offset, BlockSize);
                    var bytes = block.AsSpan(0, size);
                    Read(input, bytes, offset);
                    RandomAccess.Write(output, bytes, offset);
                    hash.AppendData(bytes);
                    offset += size;
                    written = offset;
                    bool checkpointDue = !checkpoints.Legacy && written - checkpoints.Offset >= CheckpointInterval;
                    if (checkpointDue) {
                        RandomAccess.FlushToDisk(output);
                        checkpoints.Save(written, hash.GetCurrentHash());
                    }
                    copy.Report(written, checkpointDue);
                }
            } finally {
                RandomAccess.FlushToDisk(output);
                if (written == length || (token.IsCancellationRequested && written == RandomAccess.GetLength(output))) {
                    checkpoints.Save(written, hash.GetCurrentHash());
                }
            }
            token.ThrowIfCancellationRequested();
            var digest = hash.GetHashAndReset();
            var verify = new Meter(progress, "Verifying", 0, length);
            // Transfer to an exclusively owned rename handle before verification. The checksum reader
            // can then deny writers across publication and acquisition of the final read-only guard.
            using var pin = File.OpenHandle(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            VirtualDiskBackup.RequireSameOutput(output, pin);
            output.Dispose();
            using var rename = OpenOwned(partial, resume: true, writable: false);
            VirtualDiskBackup.RequireSameOutput(pin, rename);
            using var reader = VirtualDiskBackup.OpenForSequentialRead(partial, FileShare.Read | FileShare.Delete);
            VirtualDiskBackup.RequireSameOutput(pin, reader);
            if (RandomAccess.GetLength(reader) != length) { throw new IOException("The backup has an unexpected length."); }
            for (long offset = 0; offset < length;) {
                token.ThrowIfCancellationRequested();
                int count = RandomAccess.Read(reader, block.AsSpan(), offset);
                if (count != Math.Min(length - offset, BlockSize)) { throw new IOException("Could not read the entire backup."); }
                hash.AppendData(block.AsSpan(0, count));
                verify.Report(offset += count);
            }
            if (!CryptographicOperations.FixedTimeEquals(digest, hash.GetHashAndReset())) {
                throw new IOException("SHA-256 verification failed. The partial file was retained. Choose a new backup name.");
            }
            checkpoints.Confirm(Identity(input, rename, receipt, source, destination, purpose));
            token.ThrowIfCancellationRequested();
            Publish(rename, destination);
            rename.Dispose();
            using var published = File.OpenHandle(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
            VirtualDiskBackup.RequireSameOutput(reader, published);
            // For recovery, the final checkpoint stays with the published copy until replay starts.
            if (!recovery) { RetireRecord(receipt); }
            var hex = Convert.ToHexString(digest);
            verified?.Invoke(hex);
            return hex;
        }

        internal static SafeFileHandle OpenRecoveryRecord(string destination) =>
            OpenOwned(LocalPath(destination) + ".partial.resume", resume: true, writable: true);

        internal static void RetireRecord(SafeFileHandle receipt) {
            // A leftover invalid record is harmless. Never retry deletion by filename.
            byte delete = 1;
            Native.SetFileInformationByHandle(receipt, 4, ref delete, 1);
        }

        internal static BackupCheckpoints VerifyRecoveryRecord(string source, string destination, SafeFileHandle input,
            SafeFileHandle output, SafeFileHandle receipt, string freshDigest, IProgress<VirtualDiskProgress> progress, CancellationToken token) {
            var length = RandomAccess.GetLength(input);
            var identity = Identity(input, output, receipt, LocalPath(source), LocalPath(destination), Purpose.RecoveryCopy);
            var saved = BackupCheckpoints.Open(receipt, identity, resume: true, allowLegacy: false);
            if (length == 0 || saved.Offset != length || RandomAccess.GetLength(output) != length) {
                throw new IOException("The recovery copy is incomplete or its size changed. Keep both files and choose a new destination.");
            }
            if (freshDigest != null) {
                // The current operation already read the entire published file with writers excluded.
                saved.ValidatePrefix(Convert.FromHexString(freshDigest));
                return saved;
            }
            var block = new VirtualDiskBackup.AlignedBlock(BlockSize);
            var compare = new byte[BlockSize];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var timer = Stopwatch.StartNew();
            for (long offset = 0; offset < length;) {
                token.ThrowIfCancellationRequested();
                int size = (int)Math.Min(length - offset, BlockSize);
                var bytes = block.AsSpan(0, size);
                if (RandomAccess.Read(output, block.AsSpan(), offset) != size) { throw new IOException("Could not read the entire recovery copy."); }
                Read(input, compare.AsSpan(0, size), offset);
                if (!bytes.SequenceEqual(compare.AsSpan(0, size))) {
                    throw new IOException("The recovery copy differs from the original. Neither image was changed. Choose a new destination.");
                }
                hash.AppendData(bytes);
                offset += size;
                if (offset == length || offset == size || timer.ElapsedMilliseconds >= 100) {
                    progress?.Report(new VirtualDiskProgress(offset, length, "Checking verified copy"));
                    timer.Restart();
                }
            }
            saved.ValidatePrefix(hash.GetHashAndReset());
            saved.Confirm(Identity(input, output, receipt, source, destination, Purpose.RecoveryCopy));
            return saved;
        }

        private static void Read(SafeFileHandle file, Span<byte> bytes, long offset) {
            while (!bytes.IsEmpty) {
                int count = RandomAccess.Read(file, bytes, offset);
                if (count == 0) { throw new EndOfStreamException("An image ended unexpectedly. The backup was stopped."); }
                bytes = bytes[count..];
                offset += count;
            }
        }

        private static void RequireRoom(string destination, long remaining, long tail = 0) =>
            RequireRoom(VirtualDiskBackup.GetFreeSpace(destination), remaining, tail);

        internal static void RequireRoom(long available, long remaining, long tail) {
            var bytes = checked(remaining + tail);
            if (available - Reserve < bytes) {
                throw new IOException($"Not enough free space. The backup needs {Math.Ceiling(bytes / 1048576.0):N0} MiB more, plus 256 MiB of free space.");
            }
        }

        private static string LocalPath(string path) {
            if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':')) {
                throw new ArgumentException("Choose a file on a local drive.");
            }
            var full = Path.GetFullPath(path);
            if (new DriveInfo(Path.GetPathRoot(full)).DriveType is not (DriveType.Fixed or DriveType.Removable)) {
                throw new ArgumentException("Choose a local fixed or removable drive.");
            }
            foreach (var segment in full.Split('\\')) {
                if (segment.EndsWith(' ') || segment.EndsWith('.')) { throw new ArgumentException("Trailing spaces and dots are unsupported."); }
            }
            return full;
        }

        private static byte[] Identity(SafeFileHandle input, SafeFileHandle output, SafeFileHandle receipt, string source, string destination, Purpose purpose) {
            // Bind both artifacts and the source to their original volumes and locations. A USB volume
            // can be assigned a different drive letter after restart.
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
            writer.Write(purpose == Purpose.Manual ? "VhdStudio.ResumableBackup.1" : "VhdStudio.ResumableBackup.2." + purpose);
            writer.Write(source[2..].ToUpperInvariant());
            writer.Write(destination[2..].ToUpperInvariant());
            writer.Write(RandomAccess.GetLength(input));
            writer.Write(File.GetLastWriteTimeUtc(input).Ticks);
            foreach (var handle in new[] { input, output, receipt }) {
                var id = PathGuard.GetIdentity(handle);
                writer.Write(id.Volume);
                writer.Write(id.IdLow);
                writer.Write(id.IdHigh);
                writer.Write(File.GetCreationTimeUtc(handle).Ticks);
            }
            return bytes.ToArray();
        }

        private static void PreserveTail(SafeFileHandle partial, string path, long start, long end, byte[] buffer, CancellationToken token) {
            using var copy = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (long offset = start; offset < end;) {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(end - offset, buffer.Length);
                Read(partial, buffer.AsSpan(0, count), offset);
                hash.AppendData(buffer, 0, count);
                RandomAccess.Write(copy, buffer.AsSpan(0, count), offset - start);
                offset += count;
            }
            RandomAccess.FlushToDisk(copy);
            var expected = hash.GetHashAndReset();
            for (long offset = 0; offset < end - start;) {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(end - start - offset, buffer.Length);
                Read(copy, buffer.AsSpan(0, count), offset);
                hash.AppendData(buffer, 0, count);
                offset += count;
            }
            if (!CryptographicOperations.FixedTimeEquals(expected, hash.GetHashAndReset())) {
                throw new IOException("Could not verify the preserved tail. The partial backup was left unchanged.");
            }
        }

        private static SafeFileHandle OpenOwned(string path, bool resume, bool writable) {
            const uint readDelete = 0x80010000, write = 0x40000000, openReparsePoint = 0x00200000;
            var file = Native.CreateFile(@"\\?\" + path, readDelete | (writable ? write : 0u), FileShare.Read,
                IntPtr.Zero, resume ? FileMode.Open : FileMode.CreateNew, openReparsePoint, IntPtr.Zero);
            if (!file.IsInvalid) { return file; }
            var error = new Win32Exception();
            file.Dispose();
            throw new IOException($"Could not open '{path}'. {error.Message}", error);
        }

        private static void Publish(SafeFileHandle output, string destination) {
            // FILE_RENAME_INFO, ReplaceIfExists = FALSE. The handle stays pinned from creation through publication.
            var name = Encoding.Unicode.GetBytes(destination);
            int lengthOffset = IntPtr.Size * 2;
            var info = new byte[lengthOffset + 4 + name.Length + 2];
            BitConverter.TryWriteBytes(info.AsSpan(lengthOffset), name.Length);
            name.CopyTo(info, lengthOffset + 4);
            if (!Native.SetFileInformationByHandle(output, 3, info, (uint)info.Length)) {
                var error = new Win32Exception();
                throw new IOException($"Could not rename the verified partial backup. Keep both partial files. {error.Message}", error);
            }
        }

        private sealed class Meter(IProgress<Progress> progress, string phase, long start, long total) {
            private readonly Stopwatch Timer = Stopwatch.StartNew();
            private long LastReport = -1;

            internal void Report(long current, bool checkpoint = false) {
                if (progress == null || (!checkpoint && LastReport >= 0 && current < total && Timer.ElapsedMilliseconds - LastReport < 100)) { return; }
                LastReport = Timer.ElapsedMilliseconds;
                var rate = (current - start) / Math.Max(0.001, Timer.Elapsed.TotalSeconds);
                double seconds = (total - current) / rate;
                progress.Report(new Progress(phase, current, total, rate, seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null));
            }
        }

        private static class Native {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
                FileMode disposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, byte[] info, uint size);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref byte info, uint size);
        }
    }
}
