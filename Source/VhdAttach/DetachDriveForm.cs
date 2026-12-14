using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VhdAttach {
    internal partial class DetachDriveForm : Form {

        private readonly IList<FileInfo> _files;
        private readonly DetachBatch Batch = new();


        public DetachDriveForm(IList<FileInfo> file) {
            InitializeComponent();
            this.Font = SystemFonts.MessageBoxFont;
            this.ControlBox = false; // Wait for the detach result before allowing the command to exit.

            this._files = file;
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
            FileSystemInfo iDirectory = null;
            try {
                for (var i = 0; i < this._files.Count; ++i) {
                    iDirectory = new DirectoryInfo(this._files[i].FullName);
                    bw.ReportProgress(-1, iDirectory.Name);

                    var container = VsuxDriveRouting.FindContainer(iDirectory.FullName);
                    if (container != null) {
                        var result = this.Invoke(() => VsuxForm.RunOperation(this, "Lock", container));
                        this.Batch.RecordLock(container, result);
                        if (result != DialogResult.OK) { break; }
                        continue;
                    }

                    Utility.FixServiceErrorsIfNeeded();
                    this.Batch.Detach(iDirectory.FullName, force => PipeClient.DetachDrive(iDirectory.FullName, force),
                        message => this.Invoke(() => InUsePrompt.Ask(this, iDirectory.Name, message)));
                }
            } catch (TimeoutException) {
                this.Batch.Fail(iDirectory.FullName, Messages.ServiceIOException);
            } catch (Exception ex) {
                this.Batch.Fail(iDirectory.FullName, ex.Message);
            }
        }

        private void bw_ProgressChanged(object sender, ProgressChangedEventArgs e) {
            if (e.UserState != null) {
                this.StatusLabel.Text = "Detaching drive" + Environment.NewLine + e.UserState.ToString();
            }
        }

        private void bw_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e) {
            if (this.IsDisposed) { return; }
            this.Batch.Complete(this, e.Error);
        }

    }
}
