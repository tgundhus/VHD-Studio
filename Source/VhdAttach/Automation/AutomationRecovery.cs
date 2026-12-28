using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using VhdAttachCommon;

namespace VhdAttach.Automation {
    public sealed partial class AutomationOperations {
        private AutomationResult Pending(string input) {
            // A relative name can be both an image and a backup. Search both scopes
            // in one pass so one match cannot hide another or duplicate a request.
            var source = ResolveInRoot(input, Root, allowVhd: true);
            var backup = BackupRootGuard != null && input.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)
                ? ResolveInRoot(input, BackupRootGuard.FinalPath) : null;
            var path = source ?? backup ?? throw OutsideRoot();
            string[] searchedPaths = backup != null && !string.Equals(path, backup, StringComparison.OrdinalIgnoreCase)
                ? [path, backup] : [path];
            using var guard = OpenOptionalJournal();
            var requests = (guard == null ? [] : Unresolved(searchedPaths)).Select(record => new {
                record.RequestId, record.Operation, record.Path, record.Destination, record.StartedUtc, record.ExpectedImageId,
            }).ToArray();
            return Ok("operation_pending", null, new { path, searchedPaths, requests });
        }

        // Only a CLI operator can grant recovery for one specific request at startup. Never
        // turn an unknown outcome into a success or delete the original result/fingerprint.
        private AutomationResult Reconcile(string path, string id, string expectedImageId, JsonElement arguments) {
            if (RecoveryConfirmation != id) {
                throw new AutomationException("approval_required", "Verify recovery in the desktop app, then use --confirm-recovery with this request ID in the CLI.");
            }
            using var journal = OpenJournalDirectory(create: false);
            var record = ReadJournal(id) ?? throw new AutomationException("not_found", "The request is not recorded in this root.");
            if (!record.Unresolved || !string.Equals(ResolvePath(record.Path), path, StringComparison.OrdinalIgnoreCase)) {
                throw new AutomationException("request_conflict", "The request is not unresolved for this image.");
            }
            var missing = OptionalBool(arguments, "confirmMissing", false);
            var destinationId = OptionalString(arguments, "expectedDestinationImageId");
            var destinationMissing = OptionalBool(arguments, "confirmDestinationMissing", false);
            if (record.Destination == null && (destinationId != null || destinationMissing)) {
                throw new ArgumentException("This request has no destination to reconcile.");
            }
            if (!missing && record.ExpectedImageId != null && !string.Equals(expectedImageId, record.ExpectedImageId, StringComparison.OrdinalIgnoreCase)) {
                throw new AutomationException("image_changed", "The current image must match the original selection.");
            }
            ConfirmRecoveryState(expectedImageId, missing);
            var destination = record.Destination == null ? null : ResolveOutput(record.Operation, record.Destination);
            if (destination != null) {
                ConfirmRecoveryState(destinationId, destinationMissing);
                if (!destinationMissing && record.Operation != "image_convert"
                    && !string.Equals(record.ExpectedImageId, destinationId, StringComparison.OrdinalIgnoreCase)) {
                    throw new AutomationException("image_changed", "The recovered backup must match the original image ID.");
                }
            }
            // The workspace reservation excludes active automation. A fresh request on the serialized
            // service pipe must also finish behind any timed-out service operation.
            if (!IsMaintenance(record.Operation)) { RequireCurrentService(); }
            using var parent = PathGuard.Open(Path.GetDirectoryName(path), directory: true, rejectHardLinks: false);
            using var outputParent = destination == null ? null : PathGuard.Open(Path.GetDirectoryName(destination), directory: true, rejectHardLinks: false);
            using var source = CheckRecoveredFile(path, expectedImageId, missing);
            using var output = destination == null ? null : CheckRecoveredFile(destination, destinationId, destinationMissing);
            record.ReconciledUtc = DateTimeOffset.UtcNow;
            WriteJournal(record);
            AuditLog.Succeeded("Reconcile automation request", path, id);
            return Ok("operation_reconcile", id, new { path, destination, state = record.ReportedState, record.ReconciledUtc });
        }

        private static void ConfirmRecoveryState(string expected, bool missing) {
            if (missing ? expected != null : !Guid.TryParseExact(expected, "D", out var parsed) || parsed == Guid.Empty) {
                throw new ArgumentException("Confirm each recovered file with its image ID or explicitly confirm its absence.");
            }
        }

        private static SafeFileHandle CheckRecoveredFile(string path, string expected, bool missing) {
            if (missing) {
                // File.Exists also returns false on access errors. Accept only a positive
                // file-not-found result in a directory already verified and held open.
                try { File.GetAttributes(path); }
                catch (FileNotFoundException) {
                    if (!VirtualDiskImage.IsAttached(path)) { return null; }
                }
                throw new AutomationException("image_changed", "The missing file could not be confirmed as absent and detached.");
            }
            using var guard = GuardImage(path);
            var pin = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try {
                var details = DetachedDetails(path);
                var current = details.Format == "VHD" ? details.Identifier : details.VirtualDiskId;
                if (current != Guid.Parse(expected)) { throw new AutomationException("image_changed", "The recovered image identifier changed."); }
                MaintenanceSelection.RequireCleanSession(path);
                return pin;
            } catch { pin.Dispose(); throw; }
        }
    }
}
