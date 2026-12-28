using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    /// <summary>A narrow elevated operation window. Passwords never leave this process.</summary>
    internal sealed class VsuxForm : Form {
        private readonly string Operation;
        private readonly string FilePath;
        private readonly bool ReadOnly;
        private readonly PathGuard.FileIdentity? ExpectedIdentity;
        private readonly Guid? ExpectedDiskId;
        private readonly string Destination;
        private readonly bool ResumeCopy;
        private readonly bool ContinueVerified;
        private readonly long SizeInBytes;
        private readonly bool FixedSize;
        private readonly bool CreateSinglePartition;
        private readonly Label StatusLabel;
        private readonly ProgressBar Progress;
        private readonly Button CancelCopyButton;
        private readonly CancellationTokenSource CopyCancellation = new CancellationTokenSource();
        private bool IsBusy;
        private bool IsReplaying;

        public VsuxForm(string operation, string path, bool readOnly = false, string destination = null, long sizeInBytes = 0, bool fixedSize = false, bool createSinglePartition = false, PathGuard.FileIdentity? expectedIdentity = null, bool resumeCopy = false, bool continueVerified = false, Guid? expectedDiskId = null) {
            if (!string.Equals(operation, "Attach", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Lock", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Protect", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Create", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "CreateDisk", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Portable", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Convert", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Recover", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "ReplayLog", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(operation, "Backup", StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Unknown VSUX operation.", nameof(operation));
            }
            this.Operation = operation.ToLowerInvariant();
            if ((resumeCopy || continueVerified) && (this.Operation != "recover" || (resumeCopy && continueVerified))) {
                throw new ArgumentException("Select just one resume mode for copy recovery.");
            }
            this.ResumeCopy = resumeCopy;
            this.ContinueVerified = continueVerified;
            this.FilePath = Path.GetFullPath(path);
            this.ReadOnly = readOnly;
            this.ExpectedIdentity = expectedIdentity;
            this.ExpectedDiskId = expectedDiskId;
            this.Destination = destination == null ? null : Path.GetFullPath(destination);
            this.SizeInBytes = sizeInBytes;
            this.FixedSize = fixedSize;
            this.CreateSinglePartition = createSinglePartition;
            this.Font = SystemFonts.MessageBoxFont;
            this.Icon = Ui.AppIcon;
            this.Text = this.ActionTitle + " - " + Branding.ProductName;
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            // Keep the modal wait alive without duplicating the helper or password window.
            // Hide() would end ShowDialog before the operation has finished.
            this.Opacity = 0;
            this.ShowInTaskbar = false;
            this.ClientSize = new Size(this.Font.Height * 35, this.Font.Height * (this.Operation == "recover" ? 12 : 9));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(this.Font.Height), ColumnCount = 1, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = Path.GetFileName(this.FilePath), AutoSize = true, MaximumSize = new Size(this.ClientSize.Width - this.Font.Height * 3, 0), UseMnemonic = false });
            this.StatusLabel = new Label { Text = this.Operation == "createdisk" ? "Preparing to create the virtual disk…" : "Waiting for the drive password…", AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AccessibleRole = AccessibleRole.StatusBar };
            layout.Controls.Add(this.StatusLabel);
            this.Progress = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Height = 8, AccessibleName = "Operation in progress" };
            layout.Controls.Add(this.Progress);
            this.CancelCopyButton = new Button { Text = "Pause copy", AutoSize = true, Visible = this.Operation == "recover", AccessibleName = "Pause recovery copy" };
            this.CancelCopyButton.Click += (s, e) => { this.CopyCancellation.Cancel(); this.CancelCopyButton.Enabled = false; };
            layout.Controls.Add(this.CancelCopyButton);
            this.Controls.Add(layout);
            this.Shown += async (s, e) => await this.ExecuteAsync();
            this.FormClosing += (s, e) => { if (this.IsBusy) { e.Cancel = true; } };
        }

        private string ActionTitle => this.Operation switch {
            "create" => "Create VSUX", "createdisk" => "Create virtual disk", "protect" => "Protect as VSUX", "lock" => "Detach & lock",
            "portable" => "Make self-contained", "convert" => "Convert back to VHDX", "backup" => "Export recovery file",
            "recover" => "Recover a VHDX copy",
            "replaylog" => "Repair original with metadata backup",
            _ => this.ReadOnly ? "Attach read-only" : "Attach"
        };

        public static DialogResult RunOperation(IWin32Window owner, string operation, string path, bool readOnly = false, string destination = null, long sizeInBytes = 0, bool fixedSize = false, bool createSinglePartition = false, PathGuard.FileIdentity? expectedIdentity = null, bool resumeCopy = false, bool continueVerified = false, Guid? expectedDiskId = null) {
            var ownerForm = owner is Form candidate && candidate is not MainForm ? candidate : null;
            var ownerOpacity = ownerForm?.Opacity ?? 1;
            var ownerTaskbar = ownerForm?.ShowInTaskbar ?? false;
            try {
                if (ownerForm != null) {
                    ownerForm.Opacity = 0;
                    ownerForm.ShowInTaskbar = false;
                }
                using (var form = new VsuxForm(operation, path, readOnly, destination, sizeInBytes, fixedSize, createSinglePartition, expectedIdentity, resumeCopy, continueVerified, expectedDiskId)) { return form.ShowDialog(owner); }
            } finally {
                if (ownerForm != null && !ownerForm.IsDisposed) {
                    ownerForm.Opacity = ownerOpacity;
                    ownerForm.ShowInTaskbar = ownerTaskbar;
                    ownerForm.Activate();
                }
            }
        }

        internal ProcessStartInfo CreateElevatedStartInfo() {
            var startInfo = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, Branding.ApplicationExe)) { UseShellExecute = true, Verb = "runas" };
            // Let .NET escape each argument so a backup drive root keeps its trailing backslash.
            var arguments = startInfo.ArgumentList;
            arguments.Add("/Vsux" + this.Operation);
            arguments.Add(this.FilePath);
            if (this.ExpectedIdentity.HasValue) { arguments.Add("/FileIdentity=" + this.ExpectedIdentity.Value.Token); }
            if (this.ExpectedDiskId.HasValue) { arguments.Add("/ExpectedDiskId=" + this.ExpectedDiskId.Value.ToString("D")); }
            if (this.Destination != null) { arguments.Add(this.Destination); }
            if (this.ReadOnly) { arguments.Add("/readonly"); }
            if (this.ResumeCopy) { arguments.Add("/ResumeCopy"); }
            if (this.ContinueVerified) { arguments.Add("/ContinueVerified"); }
            if (this.Operation == "create" || this.Operation == "createdisk") {
                arguments.Add("/size=" + this.SizeInBytes.ToString(CultureInfo.InvariantCulture));
                if (this.FixedSize) { arguments.Add("/fixed"); }
                if (this.CreateSinglePartition) { arguments.Add("/singlepartition"); }
            }
            return startInfo;
        }

        private async Task ExecuteAsync() {
            this.IsBusy = true;
            var result = DialogResult.Cancel;
            try {
                if (!Ui.IsElevated) {
                    this.StatusLabel.Text = "Waiting for administrator approval…";
                    using (var process = Process.Start(this.CreateElevatedStartInfo())) {
                        if (process == null) { throw new InvalidOperationException("The elevated operation could not start."); }
                        await process.WaitForExitAsync();
                        result = process.ExitCode == 0 ? DialogResult.OK : process.ExitCode == 2 ? DialogResult.Cancel : process.ExitCode == 3 ? DialogResult.Retry : DialogResult.Abort;
                    }
                } else if (this.Operation == "attach" && await Task.Run(() => VsuxOperations.NeedsLogReplay(this.FilePath))) {
                    // Return a specific failure to the caller, which offers recovery without another password prompt.
                    result = DialogResult.Retry;
                } else if (this.Operation == "replaylog") {
                    CheckMetadataRepair();
                    // The elevated helper confirms too, so its internal CLI cannot silently repair an original.
                    var info = await Task.Run(() => VhdxLogRecovery.Inspect(this.FilePath));
                    if (!info.NeedsLogReplay) { throw new InvalidOperationException("There is no pending log. No repair is needed."); }
                    using (var confirm = CreateMetadataRepairConfirmation(this.FilePath, this.Destination, info)) {
                        if (confirm.ShowDialog(this) == DialogResult.OK) {
                            await this.RunWorkerAsync(null, info);
                            result = DialogResult.OK;
                        }
                    }
                } else if (this.Operation == "backup" || this.Operation == "createdisk" || this.Operation == "recover"
                    || (this.Operation == "lock" && VsuxOperations.HasUnlockSession(this.FilePath))) {
                    if (this.Operation == "recover" && !CopyPreflight.Confirm(this, this.FilePath, this.Destination)) { return; }
                    await this.RunWorkerAsync(null);
                    result = DialogResult.OK;
                } else {
                    using (var password = new VsuxPasswordForm(this.Operation == "protect" ? this.Destination : this.FilePath, this.Operation == "protect" || this.Operation == "create", this.ActionTitle, acceptText: this.Operation == "convert" ? "&OK" : null) { ShowInTaskbar = true }) {
                        if (password.ShowDialog(this) == DialogResult.OK) {
                            var secret = password.Password;
                            try {
                                await this.RunWorkerAsync(secret);
                                result = DialogResult.OK;
                            } finally { secret = null; }
                        }
                    }
                }
            } catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) {
                result = DialogResult.Cancel;
            } catch (PendingVhdxLogException) when (this.Operation == "attach") {
                result = DialogResult.Retry;
            } catch (OperationCanceledException) when (this.Operation == "recover") {
                if (File.Exists(this.Destination)) {
                    Medo.MessageBox.ShowInformation(this, "Recovery stopped before replay. Keep the original, this VHDX and its .partial.resume record. Choose Continue verified copy to check both files again. The copy may still be locked or have a pending log.\n\n" + this.Destination);
                } else if (File.Exists(this.Destination + ".partial") && File.Exists(this.Destination + ".partial.resume")) {
                    Medo.MessageBox.ShowInformation(this, CopyDestination.PauseMessage(this.Destination));
                }
                result = DialogResult.Cancel;
            } catch (Exception ex) {
                this.Opacity = 1;
                this.ShowInTaskbar = true;
                this.Activate();
                var message = ex.Message;
                var statusPath = this.Destination ?? this.FilePath;
                if (VsuxOperations.IsVsuxPath(statusPath) && File.Exists(statusPath)) {
                    try { message += Environment.NewLine + Environment.NewLine + await Task.Run(() => VsuxOperations.Status(statusPath)); } catch { }
                }
                Medo.MessageBox.ShowError(this, this.ActionTitle + " failed.\n\n" + message);
                result = DialogResult.Abort;
            } finally {
                this.IsBusy = false;
                Environment.ExitCode = result == DialogResult.OK ? 0 : result == DialogResult.Cancel ? 2 : result == DialogResult.Retry ? 3 : 1;
                this.DialogResult = result;
                this.Close();
                this.CopyCancellation.Dispose();
            }
        }

        private static void CheckMetadataRepair() {
            if (StrictSafety.Enabled) {
                throw new InvalidOperationException("Recover a separate VHDX copy. To repair an ordinary VHDX in place, use Maintenance → Repair with a verified full backup.");
            }
        }

        internal static Storage.PromptForm CreateMetadataRepairConfirmation(string path, string backupParent, MetadataRecoveryInfo info) {
            var summary = "Image: " + path + "\n\n"
                + "A verified metadata snapshot of " + Ui.FormatSize(info.SnapshotBytes) + " will be saved in a new folder under:\n" + backupParent
                + "\n\nWindows will then replay the log in the ORIGINAL image without mounting its filesystem. After success, attachment is read-only."
                + "\n\nThe snapshot contains container structures, not your file contents. It is NOT a full backup or guaranteed undo. Keep a full backup for irreplaceable data."
                + (info.IsLocked ? "\n\nRecovery restores the normal VHDX signature. The VSUX image can remain unlocked if recovery or attachment fails." : "")
                + "\n\nOnce started, recovery cannot be cancelled. Do not shut down or disconnect the drive.";
            return new Storage.PromptForm("Repair original with metadata backup", summary, destructive: true) { ShowInTaskbar = true }.RequireTyping("REPLAY");
        }

        internal static void LockImage(string path, string secret, PathGuard.FileIdentity? expectedIdentity, ImageSession previous, Guid? expectedDiskId = null) {
            var didDetach = VsuxOperations.DetachAndLock(path, secret, () => {
                if (expectedIdentity.HasValue && PathGuard.GetIdentity(path) != expectedIdentity.Value) {
                    throw new IOException("The VSUX image changed. Refresh the drive list before trying again.");
                }
            }, expectedDiskId);
            // Restoring the lock alone cannot confirm a safe detach after an interruption.
            if (didDetach) { previous?.Complete(path); }
        }

        private async Task RunWorkerAsync(string secret, MetadataRecoveryInfo metadataSelection = null) {
            this.StatusLabel.Text = this.Operation switch {
                "lock" => "Safely detaching, then locking… Close files on the drive if it is busy.",
                "create" => this.CreateSinglePartition ? "Creating and formatting one NTFS partition, then locking the drive…" : "Creating the blank disk and applying its mount lock…",
                "createdisk" => "Creating the disk and formatting one NTFS partition…",
                "protect" => "Checking the detached image and storing its password information…",
                "portable" => "Checking the password and storing its information inside the detached drive…",
                "convert" => "Checking the password and converting the detached image back to VHDX…",
                "backup" => "Exporting the optional recovery file…",
                "recover" when this.ContinueVerified => "Rechecking the completed copy against the original…",
                "recover" => "Copying and verifying the image. The original stays unchanged…",
                "replaylog" => "Saving and verifying metadata, then replaying the log… Keep the drive connected.",
                _ => "Checking the password and attaching the drive…"
            };
            this.Opacity = 1;
            this.ShowInTaskbar = true;
            this.Activate();
            var copyProgress = new Progress<VirtualDiskProgress>(p => {
                if (this.IsReplaying) { return; }
                this.Progress.Style = ProgressBarStyle.Continuous;
                this.Progress.Value = p.Percentage;
                this.StatusLabel.Text = (this.ContinueVerified ? "Rechecking the completed copy… " :
                    p.Phase == "Checking saved data" ? "Checking saved data… " :
                    p.Current <= p.Total / 2 ? "Copying the recovery image… " : "Verifying the recovery copy… ")
                    + p.Percentage.ToString(CultureInfo.CurrentCulture) + "%";
            });
            string metadataBackup = null;
            await Task.Run(() => {
                var auditOperation = this.Operation == "createdisk" ? this.ActionTitle
                    : this.Operation is "recover" or "replaylog" && !VsuxOperations.IsVsuxPath(this.FilePath) ? "VHDX " + this.ActionTitle
                    : "VSUX " + this.ActionTitle;
                AuditLog.Started(auditOperation, this.FilePath, this.Destination);
                try {
                    if (this.Operation is "protect" or "portable" or "convert") {
                        MaintenanceSelection.RequireCleanSession(this.FilePath);
                    }
                    switch (this.Operation) {
                        case "create": VsuxCreation.Create(this.FilePath, this.SizeInBytes, this.FixedSize, secret, this.CreateSinglePartition); break;
                        case "createdisk": NewDiskCreation.Create(this.FilePath, this.SizeInBytes, this.FixedSize, this.CreateSinglePartition); break;
                        case "protect": VsuxOperations.Protect(this.FilePath, this.Destination, secret); break;
                        case "lock":
                            LockImage(this.FilePath, secret, this.ExpectedIdentity, ImageSession.ForDetach(this.FilePath), this.ExpectedDiskId);
                            break;
                        case "portable": VsuxOperations.MakeSelfContained(this.FilePath, secret); break;
                        case "convert": VsuxOperations.ConvertToVhdx(this.FilePath, this.Destination, secret); break;
                        case "backup": VsuxOperations.ExportRecoveryBackup(this.FilePath, this.Destination); break;
                        case "recover":
                            VsuxRecovery.CreateCopy(this.FilePath, this.Destination, copyProgress, this.CopyCancellation.Token,
                                () => this.Invoke((Action)(() => {
                                    this.IsReplaying = true;
                                    this.CancelCopyButton.Enabled = false;
                                    this.Progress.Style = ProgressBarStyle.Marquee;
                                    this.StatusLabel.Text = "Replaying the log on the verified copy… Do not shut down or disconnect the drive.";
                                })), this.ResumeCopy, (path, bytes) => CopyDestination.ConfirmTail(this, path, bytes),
                                this.ContinueVerified, () => this.Invoke(() => Medo.MessageBox.ShowQuestion(this,
                                    "Both files match the saved SHA-256 checksum. Replay the pending log on this copy?\n\n"
                                    + this.Destination + "\n\nWindows will change the copy. Replay cannot be paused."
                                    + (VsuxOperations.IsVsuxPath(this.FilePath) ? " The copy will have no mount lock." : "")
                                    + "\n\nThe original stays unchanged.\n" + this.FilePath,
                                    "Continue verified copy", MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) == DialogResult.Yes));
                            break;
                        case "replaylog":
                            CheckMetadataRepair();
                            var repairSession = ImageSession.ForImage(this.FilePath);
                            metadataBackup = VhdxLogRecovery.Repair(this.FilePath, this.Destination, metadataSelection, () => {
                                CheckMetadataRepair();
                                // Replay can leave a VSUX unlocked even if the next password prompt is cancelled.
                                repairSession?.Begin(this.FilePath, readOnly: true);
                            }).BackupDirectory;
                            break;
                        default:
                            var session = ImageSession.ForImage(this.FilePath);
                            session?.RequireReadOnly(this.ReadOnly);
                            VsuxOperations.Attach(this.FilePath, secret, this.ReadOnly, () => session?.Begin(this.FilePath, this.ReadOnly));
                            break;
                    }
                    AuditLog.Succeeded(auditOperation, this.FilePath, metadataBackup ?? this.Destination);
                } catch (Exception error) {
                    AuditLog.Failed(auditOperation, this.FilePath, error);
                    throw;
                }
            });
            if (metadataBackup != null) {
                Medo.MessageBox.ShowInformation(this, "Windows log replay succeeded. The filesystem has not been mounted or checked.\n\nVerified metadata backup and recovery records:\n"
                    + metadataBackup + "\n\nKeep these files. The snapshot is not a full backup or guaranteed undo. Do not automatically restore old metadata."
                    + (VsuxOperations.IsVsuxPath(this.FilePath) ? "\n\nThe VSUX image is now unlocked. Use Detach & lock when you finish." : ""));
            }
        }
    }
}
