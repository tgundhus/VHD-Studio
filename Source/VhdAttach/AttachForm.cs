using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal partial class AttachForm : Form {

        private readonly IList<FileInfo> Files;
        private readonly bool MountReadOnly;
        private readonly bool InitializeDisk;
        private readonly bool IsRecoveryRetry;
        private List<Exception> _exceptions;
        private DialogResult VsuxResult = DialogResult.OK;
        private List<string> _notices;
        public string RecoveredFileName { get; private set; }

        private AttachForm() {
            InitializeComponent();
            this.Font = SystemFonts.MessageBoxFont;
        }

        public AttachForm(IList<FileInfo> files, bool mountReadOnly, bool initializeDisk)
            : this() {
            this.Files = files;
            this.MountReadOnly = mountReadOnly;
            this.InitializeDisk = initializeDisk;
        }

        public AttachForm(FileInfo file, bool mountReadOnly, bool initializeDisk)
            : this(new FileInfo[] { file }, mountReadOnly, initializeDisk) {
        }

        internal AttachForm(FileInfo recoveredFile) : this(recoveredFile, true, false) {
            this.IsRecoveryRetry = true;
        }

        private void Form_Load(object sender, EventArgs e) {
            bw.RunWorkerAsync();
        }

        private void Form_Shown(object sender, EventArgs e) {
            Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Indeterminate);
        }

        private void Form_FormClosed(object sender, FormClosedEventArgs e) {
            Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.NoProgress);
        }


        private void bw_DoWork(object sender, DoWorkEventArgs e) {
            this._exceptions = new List<Exception>();
            this._notices = new List<string>();
            var avoidLetters = GetSessionLetters();
            FileInfo iFile = null;
            try {
                for (var i = 0; i < this.Files.Count; ++i) {
                    iFile = this.Files[i];
                    var recovered = this.IsRecoveryRetry;
                    bw.ReportProgress(-1, iFile.Name);
                    var inspectOnly = recovered || this.MountReadOnly;
                    if (!inspectOnly && ImageSession.ForImage(iFile.FullName)?.Unconfirmed == true) {
                        if (this.InitializeDisk) { throw new InterruptedSessionException(); }
                        var accept = this.Invoke(() => Medo.MessageBox.ShowQuestion(this,
                            "VHD Studio did not record a safe detach for this image.\n\n" + iFile.FullName
                            + "\n\nAttach read-only to check your files? A pending log requires separate recovery first."
                            + (VsuxOperations.IsVsuxPath(iFile.FullName) ? " VSUX must unlock the image to attach it." : "")
                            + "\n\nDetach safely in VHD Studio before requesting write access.",
                            MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2));
                        if (accept != DialogResult.Yes) { this.VsuxResult = DialogResult.Cancel; break; }
                        inspectOnly = true;
                    }

                    if (VsuxOperations.IsVsuxPath(iFile.FullName)) {
                        this.VsuxResult = this.AttachVsux(iFile.FullName, recovered, inspectOnly);
                        if (this.VsuxResult == DialogResult.Retry) {
                            if (recovered) { throw PendingAgain(); }
                            var recoveryPath = this.OfferRecovery(iFile.FullName);
                            if (recoveryPath == null) { break; }
                            iFile = new FileInfo(recoveryPath);
                            recovered = true;
                            if (VsuxOperations.IsVsuxPath(recoveryPath)) {
                                // Repair never authorizes a writable mount. Retain the normal VSUX password prompt.
                                this.VsuxResult = this.AttachVsux(recoveryPath, afterRepair: true);
                                if (this.VsuxResult == DialogResult.Retry) { throw PendingAgain(); }
                                if (this.VsuxResult != DialogResult.OK) { break; }
                                continue;
                            }
                        } else {
                            if (this.VsuxResult != DialogResult.OK) { break; }
                            continue;
                        }
                    }

                    PipeResponse res;
                    if (recovered) {
                        // A VSUX copy can reach this path from an initially writable request.
                        res = AttachRecovered(iFile.FullName, avoidLetters, this.AttachOrdinary);
                    } else {
                        // Fail before IPC for a known pending log, including with an older installed service.
                        // The service flag also protects against a log appearing after this preflight.
                        res = VhdxHeader.NeedsLogReplay(iFile.FullName)
                            ? new PipeResponse(true, "The VHDX has a pending log. Use Maintenance → Repair → Replay log for a full backup.", "LogReplayRequired")
                            : this.AttachOrdinary(iFile.FullName, inspectOnly, this.InitializeDisk, avoidLetters);
                        if (ShouldOfferLogRecovery(iFile.FullName, res)) {
                            var recoveryPath = this.OfferRecovery(iFile.FullName);
                            if (recoveryPath == null) { break; }
                            iFile = new FileInfo(recoveryPath);
                            res = AttachRecovered(iFile.FullName, avoidLetters, this.AttachOrdinary);
                        }
                    }
                    if (res.IsError) {
                        this._exceptions.Add(new InvalidOperationException(iFile.Name, new Exception(res.Message)));
                    } else {
                        this._notices.AddRange(DriveLetters.FormatNotices(res.DriveLetters));
                    }
                }
            } catch (Exception ex) {
                this._exceptions.Add(new InvalidOperationException(iFile.Name, ex));
            }
            if (this._exceptions.Count > 0) { throw new InvalidOperationException(); }
        }

        private string OfferRecovery(string imagePath) {
            var recovery = this.Invoke(() => LogRecoveryPrompt.Offer(this, imagePath));
            this.VsuxResult = recovery.Status;
            this.RecoveredFileName = recovery.FileName;
            if (recovery.FileName != null && !string.Equals(recovery.FileName, imagePath, StringComparison.OrdinalIgnoreCase)) {
                this._notices.Add("Recovered copy: " + recovery.FileName + "\nCheck your files and keep the unchanged original.");
            }
            return recovery.FileName;
        }

        // A successful replay only permits one read-only attempt on the selected result.
        internal static PipeResponse AttachRecovered(string path, string avoidLetters, Func<string, bool, bool, string, PipeResponse> attach) {
            var header = VhdxHeader.Read(path, denyWriters: true)
                ?? throw new IOException("A valid VHDX header could not be confirmed after recovery. No attachment was attempted.");
            if (header.HasPendingLog) { throw PendingAgain(); }
            var response = attach(path, true, false, avoidLetters);
            if (ShouldOfferLogRecovery(path, response)) { throw PendingAgain(); }
            return response;
        }

        private DialogResult AttachVsux(string path, bool afterRepair, bool inspectOnly = false) {
            var status = this.Invoke(() => VsuxForm.RunOperation(this, "Attach", path, readOnly: afterRepair || inspectOnly || this.MountReadOnly));
            if (afterRepair && status != DialogResult.OK && status != DialogResult.Retry) {
                var notice = LogRecoveryPrompt.InspectAfterInterruptedAttach(path);
                this.Invoke((Action)(() => LogRecoveryPrompt.ReportInterruptedAttach(this, path, notice)));
            }
            return status;
        }

        private static InvalidOperationException PendingAgain() => new(
            "The log became pending again after recovery. Keep the image and backups. No second repair was attempted.");

        private PipeResponse AttachOrdinary(string path, bool readOnly, bool initialize, string avoidLetters) {
            try {
                Utility.FixServiceErrorsIfNeeded();
                return PipeClient.Attach(path, readOnly, initialize, avoidLetters: avoidLetters, refuseLogReplay: true);
            } catch (IOException error) {
                throw new InvalidOperationException(Messages.ServiceIOException, error);
            }
        }

        internal static bool ShouldOfferLogRecovery(string path, PipeResponse response) {
            if (!response.IsError || !string.Equals(Path.GetExtension(path), ".vhdx", StringComparison.OrdinalIgnoreCase)) { return false; }
            return response.ErrorCode == "LogReplayRequired" || VhdxHeader.NeedsLogReplay(path);
        }

        /// <summary>
        /// Letters this user uses for network or subst drives; the service keeps attached disks off them.
        /// Never fails the attach.
        /// </summary>
        private static string GetSessionLetters() {
            try {
                return DriveLetters.GetSessionLetters();
            } catch (Exception ex) {
                Debug.WriteLine("VhdAttach: Drive letter check failed: " + ex.Message);
                return "";
            }
        }

        private void bw_ProgressChanged(object sender, ProgressChangedEventArgs e) {
            this.StatusLabel.Text = "Attaching" + Environment.NewLine + e.UserState.ToString();
        }

        private void bw_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e) {
            if (this.IsDisposed) { return; }

            this.progress.Value = 100;
            Medo.Windows.Forms.TaskbarProgress.SetPercentage(100);
            if (e.Error == null && this.VsuxResult == DialogResult.OK) {
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Normal);
                this.DialogResult = DialogResult.OK;
            } else if (e.Error != null) {
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Error);
                System.Environment.ExitCode = 1;
                foreach (var iException in this._exceptions) {
                    Medo.MessageBox.ShowError(this, string.Format("Virtual disk file \"{0}\" cannot be attached.\n\n{1}", iException.Message, iException.InnerException.Message));
                }
                this.DialogResult = DialogResult.Abort;
            } else {
                System.Environment.ExitCode = this.VsuxResult == DialogResult.Cancel ? 2 : 1;
                this.DialogResult = this.VsuxResult;
            }
            if ((this._notices != null) && (this._notices.Count > 0)) {
                Medo.MessageBox.ShowInformation(this, string.Join("\n\n", this._notices));
            }
            this.Close();
        }

    }
}
