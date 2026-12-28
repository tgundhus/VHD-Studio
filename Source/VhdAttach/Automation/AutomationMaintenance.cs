using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach.Automation {
    public sealed record AutomationProgress(string RequestId, string Operation, string Phase, int Percent);

    public sealed partial class AutomationOperations {
        private static bool IsMaintenance(string operation) =>
            operation is "image_backup" or "image_compact" or "image_resize" or "image_convert";

        private string ResolveOutput(string operation, string path) => operation == "image_convert"
            ? ResolvePath(path, allowVhd: true) : ResolvePath(path, BackupRootGuard?.FinalPath);

        internal IEnumerable<string> KnownImages(bool hasJournal, string backupPath) {
            // The scanner accepts a folder with a trailing separator, including the root.
            var prefix = Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar;
            yield return prefix;
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Root };
            if (InWorkspace(backupPath, required: false) is { } backup) { yield return backup; }
            if (!hasJournal) { yield break; }
            foreach (var record in Records()) {
                if (InWorkspace(record.Path, record.Unresolved) is { } source) { yield return source; }
                var conversion = record.Operation == "image_convert";
                if (record.Destination != null && InWorkspace(record.Destination, conversion && record.Unresolved, conversion) is { } output) {
                    yield return output;
                }
            }

            string InWorkspace(string path, bool required, bool allowVhd = false) {
                // Journal entries contain absolute paths. Skip external backups and old
                // locations before probing them, but never lose a pending workspace change.
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    if (required) { throw new AutomationException("outcome_unknown", "Resolve the interrupted request in its original workspace before maintenance."); }
                    return null;
                }
                path = ResolvePath(path, allowVhd: allowVhd);
                var folder = Path.GetDirectoryName(path);
                if (!folders.Add(folder)) { return null; }
                PathGuard.EnsureNoReparsePoints(folder, includeLast: true);
                try { File.GetAttributes(folder); return path; }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
            }
        }

        internal sealed record MaintenanceTask(string Operation, string Path, string Destination, string ExpectedImageId,
            long SizeBytes, bool FixedSize, bool ZeroOnly, string ExpectedSelection = null) {
            internal bool InPlace => Operation is "image_compact" or "image_resize";

            internal long PlannedCopyBytes(long fileLength, long capacity, string fileSystem) {
                // A dynamic conversion can shrink. Its source length is only a space estimate.
                if (Operation == "image_convert" && !FixedSize) { return fileLength; }
                var bytes = Operation == "image_convert" ? capacity : fileLength;
                ResumableBackup.RequireFileSize(bytes, fileSystem);
                return bytes;
            }

            internal void Validate(VirtualDiskDetails image, long limit) {
                VirtualDiskImage.RequireDetached(image);
                if (image.NeedsLogReplay || image.Format != "VHDX" || image.Kind is not (VirtualDiskKind.Dynamic or VirtualDiskKind.Fixed)) {
                    throw new AutomationException("unsupported_format", "Maintenance requires a clean standalone VHDX.");
                }
                if (image.VirtualDiskId == null || image.VirtualDiskId == Guid.Empty
                    || (ExpectedImageId != null && image.VirtualDiskId.Value.ToString("D") != ExpectedImageId)) {
                    throw new AutomationException("image_changed", "The selected image ID could not be verified.");
                }
                if (image.VirtualSize is null or <= 0 || image.VirtualSize > limit) {
                    throw new AutomationException("size_limit", "Source capacity must be known and within --max-size-bytes.");
                }
                if (Operation == "image_compact" && image.Kind != VirtualDiskKind.Dynamic) {
                    throw new ArgumentException("Only dynamically expanding images can be compacted.");
                }
                if (Operation == "image_resize") {
                    if (SizeBytes == image.VirtualSize) { throw new ArgumentException("The image already has this capacity."); }
                    if (SizeBytes < image.VirtualSize && (image.SmallestSafeVirtualSize is null or <= 0 || SizeBytes < image.SmallestSafeVirtualSize)) {
                        throw new ArgumentException("Cannot verify a safe shrink to this size. Check the partition layout first.");
                    }
                }
                if (Operation == "image_convert" && !VirtualDiskImage.IsVhdx(Destination) && image.LogicalSectorSize != 512) {
                    throw new ArgumentException("Conversion to VHD requires a verified 512-byte logical sector size.");
                }
            }
        }

        // A byte-for-byte copy can have the same virtual disk ID. Bind a recurring
        // job to actual file and directory IDs, while allowing a fresh output name.
        internal string SelectionToken(PathGuard sourceFolder, PathGuard source, PathGuard destinationFolder) {
            var identities = RootGuard.Identity.Token + sourceFolder.Identity.Token + source.Identity.Token + destinationFolder.Identity.Token;
            return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(identities)));
        }

        private static VirtualDiskDetails DetachedDetails(string path) {
            if (VirtualDiskImage.IsVhdx(path) && VhdxHeader.Read(path, denyWriters: true)?.HasPendingLog != false) {
                throw new AutomationException("log_replay_required", "A clean VHDX header could not be confirmed. Inspect the image using the desktop app.");
            }
            var details = VirtualDiskImage.GetDetails(path);
            VirtualDiskImage.RequireDetached(details);
            return details;
        }

        // Called with the workspace reserved. Hold source selection and both
        // directory guards from preflight through verification. Dry runs write nothing.
        private AutomationResult Maintain(MaintenanceTask task, bool dryRun, string id, Action<AutomationProgress> progress, CancellationToken cancellation) {
            cancellation.ThrowIfCancellationRequested();
            if (!dryRun && task.ExpectedImageId == null) { throw new ArgumentException("Execution requires expectedImageId from a dry run or image_inspect."); }
            using var journal = OpenOptionalJournal();
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(task, JsonOptions)));
            AutomationResult CheckJournal() {
                if (!dryRun && ReadJournal(id) is { } prior) { return Replay(prior, fingerprint); }
                RefuseUnresolved(task.Path, task.Destination);
                return null;
            }
            if (journal != null && CheckJournal() is { } replay) { return replay; }
            using var sourceFolder = PathGuard.Open(Path.GetDirectoryName(task.Path), directory: true, rejectHardLinks: false);
            using var folder = PathGuard.Open(Path.GetDirectoryName(task.Destination), directory: true, rejectHardLinks: false);
            if (Path.Exists(task.Destination) || (task.Operation != "image_convert" &&
                (Path.Exists(task.Destination + ".partial") || Path.Exists(task.Destination + ".partial.resume")))) {
                throw new AutomationException("already_exists", "Choose an unused destination without an existing image or partial backup.");
            }
            if ((File.GetAttributes(folder.FinalPath) & FileAttributes.Encrypted) != 0) {
                throw new IOException("Choose an unencrypted output folder.");
            }
            using var source = GuardImage(task.Path);
            var token = SelectionToken(sourceFolder, source, folder);
            if (task.ExpectedSelection != null && task.ExpectedSelection != token) {
                throw new AutomationException("image_changed", "The source file, workspace or destination folder changed. Review the selection before continuing.");
            }
            using var selection = new MaintenanceSelection(task.Path);
            if (source.Identity != PathGuard.GetIdentity(task.Path)) {
                throw new AutomationException("image_changed", "The selected source file changed during preflight.");
            }
            var before = DetachedDetails(task.Path);
            task.Validate(before, MaxSizeBytes);
            if (task.InPlace) {
                if ((File.GetAttributes(task.Path) & FileAttributes.ReadOnly) != 0) {
                    throw new UnauthorizedAccessException("The source is read-only. Protected parents must not be changed.");
                }
                VirtualDiskImage.ScanDependents(task.Path, KnownImages(journal != null, task.Destination)).RequireNoDependents();
            }
            var warning = task.Operation == "image_convert" ? null : CopyPreflight.Warning(task.Path, task.Destination, VsuxOperations.CheckBackingVolume);
            var copyBytes = task.PlannedCopyBytes(new FileInfo(task.Path).Length, before.VirtualSize.Value,
                new DriveInfo(Path.GetPathRoot(task.Destination)).DriveFormat);
            var growth = task.Operation == "image_resize" && before.Kind == VirtualDiskKind.Fixed ? Math.Max(0L, task.SizeBytes - before.VirtualSize.Value) : 0L;
            if (growth > 0 && string.Equals(Path.GetPathRoot(task.Path), Path.GetPathRoot(task.Destination), StringComparison.OrdinalIgnoreCase)) {
                copyBytes = checked(copyBytes + growth);
            } else if (growth > 0) { RequireSpace(task.Path, growth); }
            RequireSpace(task.Destination, copyBytes);
            if (dryRun) {
                return Ok(task.Operation, id, new {
                    dryRun, task.Path, task.Destination, imageId = before.VirtualDiskId, selection = token, virtualSizeBytes = before.VirtualSize,
                    task.InPlace, task.FixedSize, task.ZeroOnly, task.SizeBytes, copyBytes, warning,
                    requiresSameDiskApproval = warning != null && !AllowSameDiskBackup,
                    dependencyScope = task.InPlace ? "Source folder, workspace root and known workspace image folders only." : null,
                });
            }
            if (!Ui.IsElevated) { throw new AutomationException("access_denied", "Run maintenance as an elevated Windows user."); }
            if (warning != null && !AllowSameDiskBackup) {
                throw new AutomationException("approval_required", warning + " Choose a separate --backup-root or explicitly grant --allow-same-disk-backup.");
            }
            var record = new OperationRecord {
                RequestId = id, Operation = task.Operation, Path = task.Path, Destination = task.Destination,
                ExpectedImageId = task.ExpectedImageId, Fingerprint = fingerprint, StartedUtc = DateTimeOffset.UtcNow, State = "running",
            };
            cancellation.ThrowIfCancellationRequested();
            using var setup = App.ProtectSetup();
            using var newJournal = journal == null ? OpenJournalDirectory(create: true) : null;
            if (newJournal != null && CheckJournal() is { } concurrent) { return concurrent; }
            WriteJournal(record);
            var reporter = new ProgressReporter(id, task, progress);
            var report = new MaintenanceReport(task, id, hash => RecoveryCenter.RecordMaintenance(task.Path, task.Destination, hash));
            AutomationResult result;
            var action = "Automation " + task.Operation;
            try {
                AuditLog.Started(action, task.Path, id + " " + task.Destination);
                var data = ExecuteMaintenance(task, selection, reporter, cancellation, report);
                AuditLog.Succeeded(action, task.Path, id + " " + task.Destination);
                result = Ok(task.Operation, id, data);
            } catch (Exception error) {
                AuditLog.Failed(action, task.Path, error);
                // A provider failure can follow a partial write. Preserve all files,
                // block both paths, and require recovery before any new request.
                result = report.Incomplete(error.Message);
            }
            return Finish(record, result, report);
        }

        private static void RequireSpace(string path, long bytes) {
            if (VirtualDiskBackup.GetFreeSpace(path) < checked(bytes + 256L * 1024 * 1024)) {
                throw new IOException("Not enough free space for the operation and its 256 MiB reserve.");
            }
        }

        // A matching checksum remains useful if usability checks or a later disk change fail.
        internal sealed class MaintenanceReport(MaintenanceTask task, string id, Func<string, bool> saveReceipt) {
            internal string Sha256 { get; private set; }
            internal bool? ReceiptSaved { get; private set; }

            internal void RecordBackup(string hash) {
                Sha256 = hash;
                ReceiptSaved = saveReceipt(hash);
            }

            internal AutomationResult Incomplete(string message) {
                var result = Fail(task.Operation, id, "outcome_unknown", message + " Inspect the original and output before proceeding. Output: " + task.Destination);
                if (Sha256 != null) { result.Data = new { task.Path, task.Destination, Sha256, ReceiptSaved }; }
                return result;
            }
        }

        private object ExecuteMaintenance(MaintenanceTask task, MaintenanceSelection selection, ProgressReporter progress, CancellationToken cancellation, MaintenanceReport report) {
            if (task.Operation != "image_convert") {
                progress.SetPhase("Backup");
                selection.CreateBackup(task.Path, task.Destination, progress, cancellation, recordHash: report.RecordBackup);
                if (!selection.HasVerifiedBackup) { throw new IOException("Could not confirm the verified backup."); }
            }
            if (task.InPlace) {
                cancellation.ThrowIfCancellationRequested();
                // Copying may take hours. Check the same guarded image again and
                // refuse newly created children before handing off to VirtDisk.
                task.Validate(DetachedDetails(task.Path), MaxSizeBytes);
                VirtualDiskImage.ScanDependents(task.Path, KnownImages(hasJournal: true, task.Destination)).RequireNoDependents();
            }
            switch (task.Operation) {
                case "image_compact":
                    progress.SetPhase("Compact");
                    VirtualDiskImage.Compact(task.Path, !task.ZeroOnly, progress, cancellation, selection);
                    break;
                case "image_resize":
                    progress.SetPhase("Resize");
                    cancellation.ThrowIfCancellationRequested(); // Once started, native resize must finish.
                    VirtualDiskImage.Resize(task.Path, task.SizeBytes, progress, selection);
                    break;
                case "image_convert":
                    progress.SetPhase("Convert");
                    VirtualDiskImage.Convert(task.Path, task.Destination, task.FixedSize, 0, progress, cancellation);
                    break;
            }
            using var destination = GuardImage(task.Destination);
            var output = DetachedDetails(task.Destination);
            var after = DetachedDetails(task.Path);
            if (after.VirtualDiskId?.ToString("D") != task.ExpectedImageId
                || (task.Operation != "image_convert" && output.VirtualDiskId != after.VirtualDiskId)
                || (task.Operation == "image_resize" && after.VirtualSize != task.SizeBytes)) {
                throw new IOException("The final source identity or requested capacity could not be verified.");
            }
            progress.SetPhase("Complete");
            return new {
                task.Path, imageId = after.VirtualDiskId, virtualSizeBytes = after.VirtualSize, physicalSizeBytes = after.PhysicalSize,
                task.Destination, destinationImageId = output.Format == "VHD" ? output.Identifier : output.VirtualDiskId,
                report.Sha256, report.ReceiptSaved,
            };
        }

        internal sealed class ProgressReporter(string id, MaintenanceTask task, Action<AutomationProgress> callback) : IProgress<VirtualDiskProgress> {
            private string Phase;
            private int Last = -1;
            internal void SetPhase(string phase) {
                Phase = phase;
                Report(default);
            }
            public void Report(VirtualDiskProgress value) {
                if (callback == null) { return; }
                var percent = Phase == "Complete" ? 100 : task.InPlace
                    ? (Phase == "Backup" ? 0 : 50) + value.Percentage / 2
                    : value.Percentage;
                percent = Phase == "Complete" ? 100 : Math.Min(99, percent);
                if (percent <= Last) { return; }
                Last = percent;
                try { callback(new AutomationProgress(id, task.Operation, value.Phase ?? Phase, percent)); }
                catch (Exception) { } // A disconnected progress listener must never interrupt a disk change.
            }
        }
    }
}
