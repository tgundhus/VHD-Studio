using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal static partial class RecoveryCenter {
        private const int MiB = 1024 * 1024;
        private sealed record Range(long FileOffset, int Length, int SnapshotOffset, string Sha256);
        private sealed record Manifest(string Format, string SourcePath, string FileIdentity, Guid LogGuid, long ImageLength,
            bool IsLocked, int SnapshotBytes, string SnapshotSha256, Range[] Ranges, DateTimeOffset CreatedUtc);
        private sealed record ReplayResult(bool Success, bool PendingLogCleared, bool RecordedUpdatesVerified, string SourcePath,
            string FileIdentity, long ImageLength, int SnapshotBytes, string BeforeSha256, string AfterSha256, DateTimeOffset CompletedUtc);
        private sealed record Failure(bool Success, bool ReplayStarted, string Error, DateTimeOffset RecordedUtc);

        internal static string Inspect(Entry entry, IProgress<int> progress, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (!IsLocalPath(entry.Location) || new DriveInfo(Path.GetPathRoot(entry.Location)).DriveType is not (DriveType.Fixed or DriveType.Removable)) {
                throw new IOException("Choose a file or folder on a connected local drive.");
            }
            if (entry.Metadata) { return InspectSnapshot(entry.Location, token); }
            if (!IsImage(entry.Location)) { throw new IOException("Select a supported disk image."); }
            using var file = OpenRead(entry.Location);
            if (file.Length == 0) { throw new InvalidDataException("The backup file is empty."); }
            var hash = Digest(file, file.Length, token, progress);
            if (entry.Sha256 != null) { CheckHash(hash, entry.Sha256, "The image no longer matches the saved SHA-256."); }
            var status = entry.Sha256 != null ? "SHA-256 matches the saved backup record."
                : "No saved SHA-256 to compare. This checksum alone cannot verify the backup.";
            return $"{status}\r\n{Ui.FormatSize(file.Length)}   SHA-256   {hash}\r\nThis checks image bytes only. Filesystem health is unknown.";
        }

        // Each file is a fixed sibling of the manifest. Paths in JSON are display-only.
        private static string InspectSnapshot(string folder, CancellationToken token) {
            using var root = PathGuard.Open(folder, directory: true, rejectHardLinks: true);
            var result = ReadJson<ReplayResult>(root.FinalPath, "replay-result.json", optional: true);
            var failure = ReadJson<Failure>(root.FinalPath, "replay-failure.json", optional: true);
            if (failure != null && (result != null || failure.Success)) {
                throw new InvalidDataException("Conflicting repair records. Replay could not be confirmed.");
            }
            var manifest = ReadJson<Manifest>(root.FinalPath, ManifestName, optional: failure != null);
            if (manifest == null) { return FailureDetails(failure) + "\r\nNo manifest was found. The snapshot cannot be verified."; }
            if (manifest.Format != "VHD Studio metadata snapshot 1" || manifest.SnapshotBytes is < (4 * MiB) or > (128 * MiB)
                || manifest.ImageLength < manifest.SnapshotBytes || string.IsNullOrWhiteSpace(manifest.FileIdentity) || !IsImage(manifest.SourcePath)
                || manifest.LogGuid == Guid.Empty || manifest.Ranges is not { Length: > 0 and <= 128 }) {
                throw new InvalidDataException("The recovery manifest is incomplete or unsupported.");
            }

            using var before = OpenRead(Path.Combine(root.FinalPath, "metadata-before.bin"));
            if (before.Length != manifest.SnapshotBytes) { throw new InvalidDataException("The before snapshot has the wrong size."); }
            using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long lastEnd = 0;
            foreach (var range in manifest.Ranges) {
                if (range == null || range.SnapshotOffset != before.Position || range.FileOffset < lastEnd
                    || (lastEnd == 0 && range.FileOffset != 0) || range.FileOffset % MiB != 0 || range.Length < MiB || range.Length % MiB != 0
                    || range.Length > before.Length - before.Position || range.FileOffset > manifest.ImageLength - range.Length) {
                    throw new InvalidDataException("Invalid snapshot range or image offset.");
                }
                CheckHash(Digest(before, range.Length, token, whole: whole), range.Sha256, $"Snapshot range at byte {range.FileOffset} failed verification.");
                lastEnd = range.FileOffset + range.Length;
            }
            if (before.Position != before.Length) { throw new InvalidDataException("The manifest leaves part of the snapshot unverified."); }
            var hash = Convert.ToHexString(whole.GetHashAndReset());
            CheckHash(hash, manifest.SnapshotSha256, "The before snapshot checksum does not match the manifest.");
            CheckHeader(before, manifest, beforeReplay: true);

            string status;
            if (result != null) {
                if (!result.Success || !result.PendingLogCleared || !result.RecordedUpdatesVerified
                    || result.SourcePath != manifest.SourcePath || result.FileIdentity != manifest.FileIdentity
                    || result.ImageLength != manifest.ImageLength || result.SnapshotBytes != before.Length) {
                    throw new InvalidDataException("Conflicting repair records. Replay could not be confirmed.");
                }
                CheckHash(hash, result.BeforeSha256, "The repair report belongs to a different snapshot.");
                using var after = OpenRead(Path.Combine(root.FinalPath, "metadata-after.bin"));
                if (after.Length != before.Length) { throw new InvalidDataException("The after snapshot has the wrong size."); }
                CheckHash(Digest(after, after.Length, token), result.AfterSha256, "The after snapshot checksum does not match the repair report.");
                CheckHeader(after, manifest, beforeReplay: false);
                status = $"After snapshot verified. Replay reported successful on {result.CompletedUtc.LocalDateTime:g}.";
            } else if (failure != null) {
                status = FailureDetails(failure);
            } else {
                status = "No successful repair report. The original image's state is unknown.";
            }
            return $"Before snapshot and all recorded ranges match the manifest ({Ui.FormatSize(before.Length)}).\r\n"
                + $"{manifest.CreatedUtc.LocalDateTime:g}   {manifest.SourcePath}\r\n{status}\r\nMetadata only. This cannot confirm the health of the original image or recover its documents.";
        }

        private static string FailureDetails(Failure failure) => $"Repair failed on {failure.RecordedUtc.LocalDateTime:g}. "
            + (failure.ReplayStarted ? "Replay had started. " : "Replay had not started. ") + failure.Error;

        private static void CheckHeader(Stream file, Manifest manifest, bool beforeReplay) {
            var header = new byte[MiB];
            file.Position = 0;
            file.ReadExactly(header);
            VhdxLogRecovery.ValidateSnapshotLayout(header, manifest.ImageLength, beforeReplay && manifest.IsLocked,
                beforeReplay ? manifest.LogGuid : Guid.Empty,
                manifest.Ranges.Select(r => (r.FileOffset, r.Length, r.SnapshotOffset)).ToArray());
        }

        private static FileStream OpenRead(string path) {
            using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
            var file = new FileStream(guard.FinalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
            try {
                if (PathGuard.GetIdentity(file.SafeFileHandle) != PathGuard.GetIdentity(guard.FinalPath)) {
                    throw new IOException("The selected file changed. Inspect it again.");
                }
                return file;
            } catch { file.Dispose(); throw; }
        }

        private static T ReadJson<T>(string folder, string name, bool optional = false) where T : class {
            try {
                using var file = OpenRead(Path.Combine(folder, name));
                if (file.Length > 256 * 1024) { throw new InvalidDataException($"The file {name} exceeds the report size limit."); }
                return JsonSerializer.Deserialize<T>(file, Json) ?? throw new InvalidDataException($"The file {name} is empty.");
            } catch (FileNotFoundException) when (optional) { return null; }
        }

        private static string Digest(FileStream file, long bytes, CancellationToken token, IProgress<int> progress = null, IncrementalHash whole = null) {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[MiB];
            int previous = -1;
            while (bytes > 0) {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(bytes, buffer.Length);
                file.ReadExactly(buffer.AsSpan(0, count));
                hash.AppendData(buffer, 0, count);
                whole?.AppendData(buffer, 0, count);
                bytes -= count;
                if (progress != null) {
                    int percent = (int)(file.Position * 100d / file.Length);
                    if (percent != previous) { progress.Report(percent); previous = percent; }
                }
            }
            token.ThrowIfCancellationRequested();
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        private static void CheckHash(string actual, string expected, string message) {
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) { throw new InvalidDataException(message); }
        }
    }
}
