using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace VhdStudio.Vsux;

public sealed record MetadataRecoveryInfo(string SourcePath, bool NeedsLogReplay, bool IsLocked, long ImageLength, long SnapshotBytes) {
    public string FileIdentity { get; init; } = "";
    public string MetadataSha256 { get; init; } = "";
}
public sealed record MetadataRecoveryResult(string BackupDirectory, long SnapshotBytes, bool WasLocked, long ImageLength);

/// <summary>Explicit offline log replay after a verified metadata snapshot. This is not a full backup or a filesystem repair.</summary>
public static class VhdxLogRecovery {
    private const int MiB = 1024 * 1024;
    private const int Sector = 4096;
    private const int MaximumLogBytes = 16 * MiB;
    private const int MaximumSnapshotBytes = 128 * MiB;
    private static readonly Guid MetadataRegion = new("8B7CA206-4790-4B9A-B8FE-575F050F886E");
    private static readonly Guid BatRegion = new("2DC27766-F623-4200-9D64-115E9BFD4A08");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Validate the standalone source under the copy worker's read lock, without opening the virtual disk.</summary>
    public static void RequirePendingCopySource(string imagePath) {
        var path = ImagePath(imagePath);
        using var image = SignatureFile.Open(path, allowDamagedSignature: true, allowPendingLog: true, exclusive: false, readOnly: true);
        if (!VsuxOperations.IsVsuxPath(path) && !image.HasNormalSignature) {
            throw new InvalidDataException("An ordinary VHDX recovery source must have its normal VHDX signature.");
        }
        if (!image.NeedsLogReplay) { throw new IOException("The original image no longer has a pending log. No recovery copy was changed."); }
    }

    public static MetadataRecoveryInfo Inspect(string imagePath) {
        var path = ImagePath(imagePath);
        using var image = OpenReadOnly(path);
        var layout = InspectLayout(image);
        return new(path, image.NeedsLogReplay, image.IsLocked, image.Length, layout.SnapshotBytes) {
            FileIdentity = image.FileIdentity,
            MetadataSha256 = Hash(ReadSnapshot(image, layout.Ranges))
        };
    }

    /// <summary>
    /// Creates a new snapshot directory below an existing parent, verifies every captured byte, then lets Windows replay once.
    /// A locked image is left unlocked. No image is attached, formatted, deleted or automatically rolled back.
    /// </summary>
    public static MetadataRecoveryResult Repair(string imagePath, string backupParentDirectory, MetadataRecoveryInfo? expectedSelection = null, Action? beforeChange = null) {
        NativeDisk.RequireElevation();
        var path = ImagePath(imagePath);
        var parent = SignatureFile.ValidatePath(backupParentDirectory);
        if (!Directory.Exists(parent)) { throw new DirectoryNotFoundException("Choose an existing folder for the metadata snapshots."); }
        using var sourceFolder = SignatureFile.PinDirectory(path);
        using var parentFolder = SignatureFile.PinDirectory(Path.Combine(parent, "metadata-before.bin"));
        NativeDisk.EnsurePhysicalBackingVolume(path);

        string? backupDirectory = null;
        IDisposable? backupFolder = null;
        FileStream? snapshotGuard = null;
        FileStream? manifestGuard = null;
        Layout? layout = null;
        string? identity = null;
        long length = 0;
        bool wasLocked = false;
        bool replayStarted = false;
        try {
            byte[] before;
            Guid diskId;
            using (var image = OpenReadOnly(path)) {
                layout = InspectLayout(image);
                if (!image.NeedsLogReplay) { throw new InvalidOperationException("There is no pending VHDX log to replay."); }
                identity = image.FileIdentity;
                length = image.Length;
                diskId = image.DiskId;
                wasLocked = image.IsLocked;
                before = ReadSnapshot(image, layout.Ranges);
                if (expectedSelection != null &&
                    (!string.Equals(expectedSelection.SourcePath, path, StringComparison.OrdinalIgnoreCase) ||
                    expectedSelection.FileIdentity != identity || expectedSelection.ImageLength != length ||
                    expectedSelection.IsLocked != wasLocked || expectedSelection.NeedsLogReplay != image.NeedsLogReplay ||
                    expectedSelection.SnapshotBytes != layout.SnapshotBytes || expectedSelection.MetadataSha256 != Hash(before))) {
                    throw new IOException("The selected image changed after inspection. No backup directory was created and no image bytes were changed. Inspect it again before confirming recovery.");
                }
                if (new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace < layout.SnapshotBytes * 2L + 16L * MiB) {
                    throw new IOException("There is not enough space for the before and after metadata snapshots.");
                }
                var newDirectory = Path.Combine(parent, "VhdxMetadata-" + Guid.NewGuid().ToString("N"));
                if (!CreateDirectory(@"\\?\" + newDirectory, IntPtr.Zero)) { throw new Win32Exception(Marshal.GetLastWin32Error(), "Create a new metadata snapshot directory"); }
                backupDirectory = newDirectory;
                backupFolder = SignatureFile.PinDirectory(Path.Combine(backupDirectory, "metadata-before.bin"));
                var snapshotPath = Path.Combine(backupDirectory, "metadata-before.bin");
                var manifestPath = Path.Combine(backupDirectory, "manifest-before.json");
                SaveNew(snapshotPath, before);
                snapshotGuard = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var manifestBytes = SaveJson(manifestPath, new {
                    Format = "VHD Studio metadata snapshot 1", SourcePath = path, FileIdentity = identity, DiskId = diskId,
                    ImageLength = length, IsLocked = wasLocked, layout.LogGuid, layout.HeadSequence,
                    SnapshotBytes = before.Length, SnapshotSha256 = Hash(before),
                    Ranges = layout.Ranges.Select(r => new { r.FileOffset, r.Length, r.SnapshotOffset, Sha256 = Hash(before.AsSpan(r.SnapshotOffset, r.Length)) }),
                    CreatedUtc = DateTime.UtcNow,
                    Limitation = "Metadata only. This does not back up document contents, guarantee recovery or provide an automatic rollback."
                });
                manifestGuard = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                VerifySavedBytes(snapshotGuard, before);
                VerifySavedBytes(manifestGuard, manifestBytes);
            }

            var expected = (byte[])before.Clone();
            foreach (var update in layout.Updates) { ApplyUpdate(expected, layout.Ranges, update); }
            var replayBaseline = (byte[])before.Clone();
            if (wasLocked) { "vhdxfile"u8.CopyTo(replayBaseline); }

            // Recheck the exact captured bytes under the first write-capable handle before changing even the signature.
            using (var image = SignatureFile.Open(path, allowDamagedSignature: true, allowPendingLog: true)) {
                Match(image, identity, diskId, length);
                if (!ReadSnapshot(image, layout.Ranges).AsSpan().SequenceEqual(before)) { throw new IOException("The image changed after its metadata snapshot. No replay was attempted."); }
                beforeChange?.Invoke();
                SaveJson(Path.Combine(backupDirectory, "replay-started.json"), new {
                    SourcePath = path, FileIdentity = identity, StartedUtc = DateTime.UtcNow,
                    Action = "Restore the normal signature if masked, then perform one Windows offline VHDX log replay. No attachment or filesystem repair."
                });
                replayStarted = true;
                if (wasLocked) { image.SetLocked(false); }
            }
            // Keep the same file at this path while the Windows provider opens it. No delete sharing is granted.
            using (var guard = SignatureFile.Open(path, allowDamagedSignature: true, allowPendingLog: true, exclusive: false)) {
                Match(guard, identity, diskId, length);
                if (!guard.HasNormalSignature || !ReadSnapshot(guard, layout.Ranges).AsSpan().SequenceEqual(replayBaseline)) {
                    throw new IOException("The image changed before Windows could replay its log. No native replay was attempted.");
                }
                NativeDisk.ReplayLog(path);
            }

            var after = CaptureAfter(path, identity, length, layout.Ranges);
            SaveNew(Path.Combine(backupDirectory, "metadata-after.bin"), after);
            using (var recovered = OpenReadOnly(path, allowPendingLog: false)) {
                Match(recovered, identity, diskId, length);
                if (!recovered.HasNormalSignature) { throw new IOException("The normal VHDX signature was not preserved."); }
                var recoveredLayout = InspectLayout(recovered);
                if (!layout.Ranges.SequenceEqual(recoveredLayout.Ranges)) { throw new IOException("The declared metadata regions changed during replay."); }
            }
            foreach (var range in MergeRanges(layout.Updates.Where(u => u.Length != 0).Select(u => new SnapshotRange(u.FileOffset, u.Length)))) {
                int position = SnapshotPosition(layout.Ranges, range.FileOffset, range.Length);
                if (!after.AsSpan(position, range.Length).SequenceEqual(expected.AsSpan(position, range.Length))) {
                    throw new IOException("The replayed metadata does not match the recorded journal updates.");
                }
            }
            SaveJson(Path.Combine(backupDirectory, "replay-result.json"), new {
                Success = true, SourcePath = path, FileIdentity = identity, ImageLength = length,
                PendingLogCleared = true, RecordedUpdatesVerified = true, WasLocked = wasLocked,
                SnapshotBytes = before.Length, BeforeSha256 = Hash(before), AfterSha256 = Hash(after), CompletedUtc = DateTime.UtcNow,
                FilesystemMounted = false, FilesystemChecked = false,
                NextStep = "Attach read-only and inspect or copy important files. Keep the snapshots; do not automatically restore them."
            });
            return new(backupDirectory, layout.SnapshotBytes, wasLocked, length);
        } catch (Exception error) {
            if (backupDirectory == null) { throw; }
            string? snapshotError = null;
            if (replayStarted && layout != null && identity != null && !File.Exists(Path.Combine(backupDirectory, "metadata-after.bin"))) {
                try { SaveNew(Path.Combine(backupDirectory, "metadata-after.bin"), CaptureAfter(path, identity, length, layout.Ranges)); }
                catch (Exception diagnosticError) { snapshotError = diagnosticError.Message; }
            }
            try { SaveJson(Path.Combine(backupDirectory, "replay-failure.json"), new { Success = false, ReplayStarted = replayStarted, Error = error.Message, SnapshotError = snapshotError, RecordedUtc = DateTime.UtcNow }); }
            catch (Exception) { /* Retain every existing artifact even when the backup drive itself fails. */ }
            throw new IOException($"Metadata recovery did not finish. Keep the image and every file in '{backupDirectory}'. Do not retry automatically, restore old metadata, initialize or format the disk. {error.Message}", error);
        } finally {
            manifestGuard?.Dispose();
            snapshotGuard?.Dispose();
            backupFolder?.Dispose();
        }
    }

    private static SignatureFile OpenReadOnly(string path, bool allowPendingLog = true) =>
        SignatureFile.Open(path, allowDamagedSignature: true, allowPendingLog: allowPendingLog, readOnly: true);

    private static string ImagePath(string path) {
        var full = SignatureFile.ValidatePath(path);
        var extension = Path.GetExtension(full);
        if (!extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".vsux", StringComparison.OrdinalIgnoreCase)) {
            throw new ArgumentException("Choose an ordinary VHDX or VSUX image.", nameof(path));
        }
        return full;
    }

    private static void Match(SignatureFile image, string identity, Guid diskId, long length) {
        if (image.FileIdentity != identity || image.DiskId != diskId || image.Length != length) { throw new IOException("The image identity or length changed. Recovery stopped."); }
    }

    private static Layout InspectLayout(SignatureFile image) {
        if (!image.IsLocked && !image.HasNormalSignature) { throw new InvalidDataException("The image does not have a normal VHDX or locked VSUX signature."); }
        var map = ReadSnapshotMap(image.Read(0, MiB), image.Length);
        var active = map.LogGuid == Guid.Empty ? new List<LogEntry>() : ActiveSequence(image.Read(map.LogOffset, map.LogLength), map.LogGuid, map.Declared, image.Length);
        return new(map.LogGuid, map.Ranges, active.SelectMany(e => e.Updates).ToList(), active.Count == 0 ? 0 : active[^1].Sequence);
    }

    /// <summary>Rebuild the packed range map from a saved header section without opening the original image.</summary>
    public static void ValidateSnapshotLayout(byte[] headerSection, long imageLength, bool locked, Guid logGuid,
        IReadOnlyList<(long FileOffset, int Length, int SnapshotOffset)> ranges) {
        if (headerSection.Length != MiB || imageLength < MiB || !headerSection.AsSpan(0, 8).SequenceEqual(locked ? "vsuxlock"u8 : "vhdxfile"u8)) {
            throw new InvalidDataException("The snapshot signature or image length disagrees with the recovery records.");
        }
        var map = ReadSnapshotMap(headerSection, imageLength);
        if (map.LogGuid != logGuid || !map.Ranges.Select(r => (r.FileOffset, r.Length, r.SnapshotOffset)).SequenceEqual(ranges)) {
            throw new InvalidDataException("The snapshot range map or log identifier disagrees with the saved VHDX layout.");
        }
    }

    private static (Guid LogGuid, long LogOffset, int LogLength, List<SnapshotRange> Declared, List<SnapshotRange> Ranges)
        ReadSnapshotMap(byte[] headerSection, long imageLength) {
        byte[]? header = null;
        ulong? previousSequence = null;
        foreach (int position in new[] { 65536, 131072 }) {
            var candidate = headerSection.AsSpan(position, Sector);
            if (!candidate[..4].SequenceEqual("head"u8) || Crc(candidate) != U32(candidate, 4)) { continue; }
            if (U16(candidate, 66) != 1) { throw new NotSupportedException("An unsupported VHDX header version prevents metadata-only recovery."); }
            if (previousSequence == U64(candidate, 8)) { throw new InvalidDataException("The VHDX headers have no unique current sequence number."); }
            previousSequence = U64(candidate, 8);
            if (header == null || U64(candidate, 8) > U64(header, 8)) { header = candidate.ToArray(); }
        }
        if (header == null) { throw new InvalidDataException("No valid VHDX header was found."); }
        var logGuid = new Guid(header.AsSpan(48, 16));
        ulong logOffset = U64(header, 72);
        uint logLength = U32(header, 68);
        if (logOffset < MiB || logOffset % MiB != 0 || logLength < MiB || logLength % MiB != 0 ||
            logLength > MaximumLogBytes || logOffset > (ulong)imageLength || logLength > (ulong)imageLength - logOffset ||
            (logGuid != Guid.Empty && U16(header, 64) != 0)) {
            throw new NotSupportedException("The VHDX log layout is outside the metadata recovery limits. Use recovery on a full copy.");
        }
        byte[]? table = null;
        foreach (int position in new[] { 196608, 262144 }) {
            var candidate = headerSection.AsSpan(position, 65536);
            if (!candidate[..4].SequenceEqual("regi"u8) || Crc(candidate) != U32(candidate, 4) || U32(candidate, 8) > 2047 || U32(candidate, 12) != 0) { continue; }
            if (table != null && !candidate.SequenceEqual(table)) { throw new InvalidDataException("The valid VHDX region tables disagree."); }
            table = candidate.ToArray();
        }
        if (table == null) { throw new InvalidDataException("No valid VHDX region table was found."); }
        var declared = new List<SnapshotRange>();
        var ids = new HashSet<Guid>();
        for (int i = 0; i < U32(table, 8); i++) {
            var entry = table.AsSpan(16 + i * 32, 32);
            var id = new Guid(entry[..16]);
            ulong offset = U64(entry, 16);
            uint count = U32(entry, 24), flags = U32(entry, 28);
            if (!ids.Add(id) || offset < MiB || offset % MiB != 0 || count < MiB || count % MiB != 0 ||
                offset > (ulong)imageLength || count > (ulong)imageLength - offset || count > MaximumSnapshotBytes ||
                (flags & ~1u) != 0 || declared.Any(r => Overlap(offset, count, (ulong)r.FileOffset, (ulong)r.Length)) ||
                Overlap(offset, count, logOffset, logLength)) { throw new InvalidDataException("The VHDX metadata regions have invalid or overlapping bounds."); }
            if ((flags & 1) != 0 && id != MetadataRegion && id != BatRegion) { throw new NotSupportedException("An unknown required VHDX region prevents metadata-only recovery."); }
            declared.Add(new((long)offset, (int)count));
        }
        if (!ids.Contains(MetadataRegion) || !ids.Contains(BatRegion)) { throw new InvalidDataException("The VHDX metadata and block allocation regions are required for recovery."); }
        var ranges = MergeRanges(declared.Concat(new[] { new SnapshotRange(0, MiB), new SnapshotRange((long)logOffset, (int)logLength) }));
        if (ranges.Sum(r => (long)r.Length) > MaximumSnapshotBytes) { throw new NotSupportedException("The metadata snapshot would exceed 128 MiB. Use recovery on a full copy."); }
        int packedOffset = 0;
        ranges = ranges.Select(r => { var result = r with { SnapshotOffset = packedOffset }; packedOffset += r.Length; return result; }).ToList();
        return (logGuid, (long)logOffset, (int)logLength, declared, ranges);
    }

    private static List<LogEntry> ActiveSequence(byte[] log, Guid logGuid, List<SnapshotRange> regions, long imageLength) {
        var entries = new Dictionary<int, LogEntry>();
        long checkedBytes = 0;
        for (int offset = 0; offset < log.Length; offset += Sector) {
            if (!log.AsSpan(offset, 4).SequenceEqual("loge"u8) || new Guid(log.AsSpan(offset + 32, 16)) != logGuid) { continue; }
            uint length = U32(log.AsSpan(offset), 8);
            if (length < Sector || length % Sector != 0 || length > log.Length) { continue; }
            checkedBytes += length;
            if (checkedBytes > log.Length * 4L) { throw new InvalidDataException("Overlapping candidate log entries exceed the recovery validation limit."); }
            var bytes = new byte[length];
            for (int i = 0; i < bytes.Length; i++) { bytes[i] = log[(offset + i) % log.Length]; }
            var entry = ReadEntry(bytes, offset, log.Length, regions);
            if (entry != null) { entries.Add(offset, entry); }
        }
        if (entries.Values.GroupBy(e => e.Sequence).Any(group => group.Count() != 1)) { throw new InvalidDataException("The journal contains ambiguous duplicate sequence numbers."); }
        foreach (var head in entries.Values.OrderByDescending(e => e.Sequence)) {
            var chain = new List<LogEntry>();
            int position = head.Tail;
            ulong previous = 0;
            while (entries.TryGetValue(position, out var entry) && chain.Count < entries.Count) {
                if (chain.Count != 0 && (previous == ulong.MaxValue || entry.Sequence != previous + 1)) { break; }
                chain.Add(entry);
                if (entry.Offset == head.Offset) {
                    if (head.FlushedFileOffset > (ulong)imageLength || head.LastFileOffset > (ulong)imageLength) {
                        throw new InvalidDataException("The active log requires a larger file. Metadata-only recovery refuses truncation or growth; use a full working copy.");
                    }
                    return chain;
                }
                previous = entry.Sequence;
                position = (position + entry.Length) % log.Length;
            }
        }
        throw new InvalidDataException("The pending VHDX log has no complete valid sequence. No replay is safe to attempt.");
    }

    private static LogEntry? ReadEntry(byte[] bytes, int offset, int logLength, List<SnapshotRange> regions) {
        if (Crc(bytes) != U32(bytes, 4) || U32(bytes, 28) != 0) { return null; }
        uint tail = U32(bytes, 12), count = U32(bytes, 24);
        ulong sequence = U64(bytes, 16), flushed = U64(bytes, 48), last = U64(bytes, 56);
        if (sequence == 0 || tail >= logLength || tail % Sector != 0 || flushed % MiB != 0 || last % MiB != 0 || count > (bytes.Length - 64) / 32) { return null; }
        long descriptorBytes = ((64L + count * 32L + Sector - 1) / Sector) * Sector;
        if (descriptorBytes > bytes.Length) { return null; }
        int dataPosition = (int)descriptorBytes;
        var updates = new List<LogUpdate>();
        for (int i = 0; i < count; i++) {
            var descriptor = bytes.AsSpan(64 + i * 32, 32);
            ulong target = U64(descriptor, 16);
            if (U64(descriptor, 24) != sequence || target % Sector != 0) { return null; }
            if (descriptor[..4].SequenceEqual("zero"u8)) {
                ulong length = U64(descriptor, 8);
                if (U32(descriptor, 4) != 0 || length % Sector != 0) { return null; }
                if (length > MaximumSnapshotBytes || !Contained(regions, target, length)) { throw new NotSupportedException("A journal update is outside the captured metadata regions. Use recovery on a full copy."); }
                if (length != 0) { updates.Add(new((long)target, (int)length, null)); }
            } else if (descriptor[..4].SequenceEqual("desc"u8)) {
                if (dataPosition > bytes.Length - Sector) { return null; }
                if (!Contained(regions, target, Sector)) { throw new NotSupportedException("A journal update is outside the captured metadata regions. Use recovery on a full copy."); }
                var data = bytes.AsSpan(dataPosition, Sector);
                if (!data[..4].SequenceEqual("data"u8) || (((ulong)U32(data, 4) << 32) | U32(data, 4092)) != sequence) { return null; }
                var restored = new byte[Sector];
                descriptor.Slice(8, 8).CopyTo(restored);
                data.Slice(8, 4084).CopyTo(restored.AsSpan(8));
                descriptor.Slice(4, 4).CopyTo(restored.AsSpan(4092));
                updates.Add(new((long)target, Sector, restored));
                dataPosition += Sector;
            } else { return null; }
        }
        return dataPosition == bytes.Length ? new(offset, bytes.Length, (int)tail, sequence, flushed, last, updates) : null;
    }

    private static bool Contained(List<SnapshotRange> ranges, ulong offset, ulong length) =>
        ranges.Any(r => offset >= (ulong)r.FileOffset && offset - (ulong)r.FileOffset <= (ulong)r.Length && length <= (ulong)r.Length - (offset - (ulong)r.FileOffset));
    private static bool Overlap(ulong first, ulong firstLength, ulong second, ulong secondLength) => first < second + secondLength && second < first + firstLength;

    private static List<SnapshotRange> MergeRanges(IEnumerable<SnapshotRange> ranges) {
        var merged = new List<SnapshotRange>();
        foreach (var range in ranges.OrderBy(r => r.FileOffset)) {
            if (merged.Count != 0 && range.FileOffset <= merged[^1].FileOffset + merged[^1].Length) {
                var previous = merged[^1];
                long end = Math.Max(previous.FileOffset + previous.Length, range.FileOffset + range.Length);
                if (end - previous.FileOffset > MaximumSnapshotBytes) { throw new NotSupportedException("A metadata range exceeds the snapshot limit."); }
                merged[^1] = previous with { Length = (int)(end - previous.FileOffset) };
            } else { merged.Add(range); }
        }
        return merged;
    }

    private static byte[] ReadSnapshot(SignatureFile image, List<SnapshotRange> ranges) {
        var bytes = new byte[ranges.Sum(r => r.Length)];
        foreach (var range in ranges) { image.Read(range.FileOffset, range.Length).CopyTo(bytes, range.SnapshotOffset); }
        return bytes;
    }

    private static byte[] CaptureAfter(string path, string identity, long length, List<SnapshotRange> ranges) {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        if (SignatureFile.Identify(stream) != identity || stream.Length != length) { throw new IOException("The source identity or length changed after the replay attempt."); }
        var bytes = new byte[ranges.Sum(r => r.Length)];
        foreach (var range in ranges) {
            stream.Position = range.FileOffset;
            stream.ReadExactly(bytes.AsSpan(range.SnapshotOffset, range.Length));
        }
        return bytes;
    }

    private static int SnapshotPosition(List<SnapshotRange> ranges, long offset, int length) {
        foreach (var range in ranges) {
            if (offset >= range.FileOffset && offset - range.FileOffset <= range.Length && length <= range.Length - (offset - range.FileOffset)) {
                return checked(range.SnapshotOffset + (int)(offset - range.FileOffset));
            }
        }
        throw new InvalidDataException("A journal update is outside the captured metadata ranges.");
    }

    private static void ApplyUpdate(byte[] snapshot, List<SnapshotRange> ranges, LogUpdate update) {
        var destination = snapshot.AsSpan(SnapshotPosition(ranges, update.FileOffset, update.Length), update.Length);
        if (update.Data == null) { destination.Clear(); } else { update.Data.CopyTo(destination); }
    }

    private static byte[] SaveJson(string path, object value) {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        SaveNew(path, bytes);
        return bytes;
    }
    private static void SaveNew(string path, byte[] bytes) {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
        VerifySavedBytes(stream, bytes);
    }

    private static void VerifySavedBytes(FileStream stream, byte[] bytes) {
        stream.Position = 0;
        var readBack = new byte[bytes.Length];
        stream.ReadExactly(readBack);
        if (stream.Length != bytes.Length || !bytes.AsSpan().SequenceEqual(readBack) || Hash(bytes) != Hash(readBack)) {
            throw new IOException("The snapshot could not be verified after writing. No further recovery action is safe.");
        }
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    private static ulong U64(ReadOnlySpan<byte> bytes, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);
    private static uint Crc(ReadOnlySpan<byte> bytes) {
        uint crc = uint.MaxValue;
        for (int i = 0; i < bytes.Length; i++) {
            crc ^= i is >= 4 and < 8 ? 0u : bytes[i];
            for (int bit = 0; bit < 8; bit++) { crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0x82F63B78u : 0u); }
        }
        return ~crc;
    }

    private sealed record SnapshotRange(long FileOffset, int Length, int SnapshotOffset = 0);
    private sealed record LogUpdate(long FileOffset, int Length, byte[]? Data);
    private sealed record LogEntry(int Offset, int Length, int Tail, ulong Sequence, ulong FlushedFileOffset, ulong LastFileOffset, List<LogUpdate> Updates);
    private sealed record Layout(Guid LogGuid, List<SnapshotRange> Ranges, List<LogUpdate> Updates, ulong HeadSequence) {
        public int SnapshotBytes => Ranges.Sum(r => r.Length);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
}
