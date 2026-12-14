using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal partial class DetachForm : Form {

        private readonly IList<FileInfo> _files;
        private readonly DetachBatch Batch = new();


        public DetachForm(IList<FileInfo> file) {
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
            FileInfo iFile = null;
            try {
                for (var i = 0; i < this._files.Count; ++i) {
                    iFile = this._files[i];
                    bw.ReportProgress(-1, iFile.Name);

                    if (VsuxOperations.IsVsuxPath(iFile.FullName)) {
                        var result = this.Invoke(() => VsuxForm.RunOperation(this, "Lock", iFile.FullName));
                        this.Batch.RecordLock(iFile.FullName, result);
                        if (result != DialogResult.OK) { break; }
                        continue;
                    }

                    Utility.FixServiceErrorsIfNeeded();
                    this.Batch.Detach(iFile.FullName, force => PipeClient.Detach(iFile.FullName, force),
                        message => this.Invoke(() => InUsePrompt.Ask(this, iFile.Name, message)));
                }
            } catch (IOException) {
                this.Batch.Fail(iFile.FullName, Messages.ServiceIOException);
            } catch (Exception ex) {
                this.Batch.Fail(iFile.FullName, ex.Message);
            }
        }

        private void bw_ProgressChanged(object sender, ProgressChangedEventArgs e) {
            this.StatusLabel.Text = (VsuxOperations.IsVsuxPath(e.UserState.ToString()) ? "Detaching & locking" : "Detaching") + Environment.NewLine + e.UserState.ToString();
        }

        private void bw_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e) {
            if (this.IsDisposed) { return; }

            this.Batch.Complete(this, e.Error);
        }

    }
}
