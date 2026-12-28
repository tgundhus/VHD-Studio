using System;
using System.IO;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal readonly record struct RecoveryResult(DialogResult Status, string FileName = null) {
        public static RecoveryResult FromOperation(DialogResult status, string fileName) =>
            status == DialogResult.OK ? new(status, fileName) : new(status);
    }

    /// <summary>Explicit recovery after a pending-log failure, never a writable attach fallback.</summary>
    internal static class LogRecoveryPrompt {
        private const string MetadataMethod = "Repair original with metadata backup";
        private const string CopyMethod = "Recover a VHDX copy…";
        private const string MaintenanceMethod = "Open Maintenance → Repair…";

        internal static VsuxInfo InspectVsux(string path) {
            // GetInfo alone permits active writers and can report a masked pending image as simply locked.
            try {
                if (VsuxOperations.NeedsLogReplay(path)) { throw new PendingVhdxLogException(); }
            } catch (VsuxImageInUseException) {
                // A mounted image is expected to be busy. Preserve access to Drive and Detach & lock
                // only if the provider can positively identify the attachment.
                VsuxInfo active = null;
                try { active = VsuxOperations.GetInfo(path); } catch { }
                if (active?.IsAttached == true) { return active; }
                throw;
            }
            return VsuxOperations.GetInfo(path);
        }

        internal static (string State, bool CanLock) AfterInterruptedAttach(VsuxInfo info, bool companionPresent) {
            if (info.IsLocked) { return ("The image is locked.", false); }
            var state = info.IsAttached ? "The image is still unlocked and attached. Close open files before detaching."
                                        : "The image is still unlocked and detached.";
            if (!info.HasEmbeddedPassword && !companionPresent) {
                return (state + " Restore the original recovery file before using Detach & lock.", false);
            }
            return (state, true);
        }

        internal static (string State, bool CanLock) InspectAfterInterruptedAttach(string path) {
            try {
                return AfterInterruptedAttach(InspectVsux(path), File.Exists(path + ".json"));
            } catch (Exception error) {
                return ("The image may still be unlocked. Check its status in VHD Studio before disconnecting the drive.\n\n" + error.Message, false);
            }
        }

        internal static void ReportInterruptedAttach(IWin32Window owner, string path, (string State, bool CanLock) notice) {
            var message = "Windows completed log replay, but read-only attachment did not finish.\n\n" + path + "\n\n" + notice.State;
            if (!notice.CanLock) {
                Medo.MessageBox.ShowWarning(owner, message);
                return;
            }
            if (Medo.MessageBox.ShowWarning(owner, message + "\n\nUse Detach & lock now? You may need the password.",
                "VSUX still unlocked", MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }
            if (VsuxForm.RunOperation(owner, "Lock", path) != DialogResult.OK) {
                Medo.MessageBox.ShowWarning(owner, "Locking was not confirmed. The image may still be unlocked. Check its status and use Detach & lock before disconnecting the drive.");
            }
        }

        internal static Storage.PromptForm CreateRecoveryChoice(bool strict) {
            var alternative = strict
                ? "To repair the original, use Maintenance → Repair. Strict data safety requires a verified full backup first. After repair, choose Attach read-only to inspect the image."
                : "Repair original changes the original after verifying a small metadata snapshot. The snapshot cannot restore your files or guarantee an undo.";
            return new Storage.PromptForm("Pending VHDX log",
                "Attach stopped because this image has unfinished VHDX metadata updates.\n\n"
                + "Recover a VHDX copy preserves the original. Only the verified copy will be repaired and attached read-only.\n\n"
                + alternative)
                .AddChoice("method", "Recovery method", [CopyMethod, strict ? MaintenanceMethod : MetadataMethod], CopyMethod);
        }

        public static RecoveryResult Offer(IWin32Window owner, string imagePath, bool offerCopy = true) {
            try {
                var strict = StrictSafety.Enabled;
                var network = imagePath.StartsWith(@"\\", StringComparison.Ordinal);
                if (VsuxOperations.IsVsuxPath(imagePath)) {
                    if (network) { throw new NotSupportedException("Choose a local VSUX image for recovery."); }
                    if (strict) { return VsuxRecovery.Offer(owner, imagePath); }
                }
                if (network) {
                    if (Medo.MessageBox.ShowQuestion(owner,
                        "Copy recovery requires a local image. Open Maintenance → Repair to review Replay log for the original?",
                        MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return new(DialogResult.Cancel); }
                } else if (offerCopy) {
                    using var choice = CreateRecoveryChoice(strict);
                    if (choice.ShowDialog(owner) != DialogResult.OK) { return new(DialogResult.Cancel); }
                    if (choice.GetText("method") == CopyMethod) { return VsuxRecovery.Offer(owner, imagePath); }
                }
                if (strict || network) {
                    using var maintenance = new MaintenanceForm(imagePath, "Repair");
                    maintenance.ShowDialog(owner);
                    // Maintenance can launch a separate elevated process and returns no proof of repair.
                    return new(DialogResult.Cancel);
                }

                var info = InspectMetadata(owner, () => VhdxLogRecovery.Inspect(imagePath));
                if (info == null) { return new(DialogResult.Abort); }
                if (!info.NeedsLogReplay) {
                    Medo.MessageBox.ShowInformation(owner, "This image no longer has a pending log. No repair was performed. Refresh its status before attaching read-only.");
                    return new(DialogResult.Abort);
                }
                var defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VHD Studio", "Recovery");
                Directory.CreateDirectory(defaultFolder);
                using var folder = new FolderBrowserDialog {
                    Description = "Choose a folder for the verified metadata backup (" + Ui.FormatSize(info.SnapshotBytes) + ")",
                    UseDescriptionForTitle = true, ShowNewFolderButton = true, SelectedPath = defaultFolder,
                };
                if (folder.ShowDialog(owner) != DialogResult.OK) { return new(DialogResult.Cancel); }
                if (StrictSafety.Enabled) {
                    Medo.MessageBox.ShowInformation(owner, "Strict data safety is now on. Reopen recovery to use a full backup.");
                    return new(DialogResult.Cancel);
                }
                var status = VsuxForm.RunOperation(owner, "ReplayLog", imagePath, destination: folder.SelectedPath);
                return RecoveryResult.FromOperation(status, imagePath);
            } catch (Exception error) {
                Medo.MessageBox.ShowError(owner, "Log recovery could not finish. Keep any recovery snapshots and check the image's status before taking another action.\n\n" + error.Message);
                return new(DialogResult.Abort);
            }
        }

        internal static MetadataRecoveryInfo InspectMetadata(IWin32Window owner, Func<MetadataRecoveryInfo> inspect) {
            MetadataRecoveryInfo info = null;
            using var wait = new ServiceWaitForm("Checking VHDX metadata and log…", () => info = inspect(),
                "Could not inspect the image for recovery. No repair was started.");
            return wait.ShowDialog(owner) == DialogResult.OK ? info : null;
        }
    }
}
