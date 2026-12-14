using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using VirtualHardDiskImage;

namespace VhdAttach {
    internal partial class CreateFixedDiskForm : Form {

        public CreateFixedDiskForm(string fileName, long sizeInBytes, bool isVhdX) {
            InitializeComponent();
            // Let the worker finish cleanup and report any retained file before the dialog closes.
            btnCancel.DialogResult = DialogResult.None;
            this.Font = SystemFonts.MessageBoxFont;

            this.FileName = fileName;
            this.SizeInBytes = sizeInBytes;
            this.IsVhdX = isVhdX;
        }


        private readonly string FileName;
        private readonly long SizeInBytes;
        private readonly bool IsVhdX;


        private void Form_Load(object sender, System.EventArgs e) {
            bgw.RunWorkerAsync();
        }

        private void Form_FormClosing(object sender, FormClosingEventArgs e) {
            if (e.CloseReason == CloseReason.UserClosing && bgw.IsBusy) {
                btnCancel.PerformClick();
                e.Cancel = true;
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Error);
            }
        }

        private void Form_FormClosed(object sender, FormClosedEventArgs e) {
            Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.NoProgress);
        }


        private void bgw_DoWork(object sender, System.ComponentModel.DoWorkEventArgs e) {
            if (this.IsVhdX) {
                bgw.ReportProgress(-1);
                if (CreateVhdX() == false) {
                    e.Cancel = true;
                    return;
                }
            } else {
                if (!CreateVhd(this.FileName, this.SizeInBytes, () => bgw.CancellationPending, bgw.ReportProgress)) {
                    e.Cancel = true;
                    return;
                }
            }

            bgw.ReportProgress(100);
        }

        private void bgw_ProgressChanged(object sender, System.ComponentModel.ProgressChangedEventArgs e) {
            if (e.ProgressPercentage >= 0) {
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Normal);
                Medo.Windows.Forms.TaskbarProgress.SetPercentage(e.ProgressPercentage);
                prg.Style = ProgressBarStyle.Continuous;
                prg.Value = e.ProgressPercentage;
            } else {
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Indeterminate);
                prg.Style = ProgressBarStyle.Marquee;
            }
        }

        private void bgw_RunWorkerCompleted(object sender, System.ComponentModel.RunWorkerCompletedEventArgs e) {
            if (e.Error != null) {
                Medo.MessageBox.ShowError(this, "Virtual disk cannot be created.\n\n" + e.Error.Message);
                this.DialogResult = DialogResult.Cancel;
            } else if (e.Cancelled) {
                this.DialogResult = DialogResult.Cancel;
            } else {
                this.DialogResult = DialogResult.OK;
            }
        }


        private void btnCancel_Click(object sender, System.EventArgs e) {
            bgw.CancelAsync();
            btnCancel.Enabled = false;
        }


        internal static bool CreateVhd(string path, long size, Func<bool> cancelled, Action<int> reportProgress) {
            // Request DELETE at creation. Only this exact handle may discard an incomplete VHD.
            const uint readWriteDelete = 0xC0010000, writeThrough = 0x80000000, openReparsePoint = 0x00200000;
            using var output = Native.CreateFile(Path.GetFullPath(path), readWriteDelete, FileShare.None, IntPtr.Zero,
                FileMode.CreateNew, writeThrough | openReparsePoint, IntPtr.Zero);
            if (output.IsInvalid) {
                var error = new Win32Exception();
                throw new IOException($"Could not create '{path}'. {error.Message}", error);
            }
            try {
                ReFS.RemoveIntegrityStream(output);

                var footer = new HardDiskFooter();
                footer.BeginUpdate();
                footer.CreatorApplication = VhdCreatorApplication.JosipMedvedVhdAttach;
                footer.CreatorVersion = Medo.Reflection.EntryAssembly.Version;
                footer.SetSize((UInt64)size);
                footer.OriginalSize = footer.CurrentSize;
                footer.DiskType = VhdDiskType.FixedHardDisk;

                footer.EndUpdate();

                var lastReport = DateTime.UtcNow;
                byte[] buffer = new byte[Settings.WriteBufferSize];
                long offset = 0, length = (long)footer.CurrentSize;
                while (offset < length) {
                    if (cancelled()) { throw new OperationCanceledException(); }
                    int count = (int)Math.Min(buffer.Length, length - offset);
                    RandomAccess.Write(output, buffer.AsSpan(0, count), offset);
                    offset += count;
                    if (lastReport.AddSeconds(1) < DateTime.UtcNow) {
                        reportProgress((int)(offset * 100 / length));
                        lastReport = DateTime.UtcNow;
                    }
                }
                if (cancelled()) { throw new OperationCanceledException(); }
                RandomAccess.Write(output, footer.Bytes, offset);
                return true;
            } catch (Exception error) {
                const int fileDispositionInfo = 4;
                byte delete = 1;
                if (!Native.SetFileInformationByHandle(output, fileDispositionInfo, ref delete, 1)) {
                    var cleanup = new Win32Exception();
                    throw new IOException($"{error.Message}\n\nAn incomplete disk may remain at '{path}'. Do not mount it. {cleanup.Message}", error);
                }
                if (error is OperationCanceledException) { return false; }
                throw;
            }
        }

        private bool CreateVhdX() {
            using (var cancellation = new System.Threading.CancellationTokenSource()) {
                var progress = new SyncProgress(p => {
                    if (bgw.CancellationPending) { cancellation.Cancel(); }
                    bgw.ReportProgress((p.Total > 0) ? p.Percentage : -1);
                });
                try {
                    VhdAttachCommon.VirtualDiskImage.Create(this.FileName, this.SizeInBytes, true, progress, cancellation.Token);
                } catch (System.OperationCanceledException) {
                    return false;
                }
            }
            return true;
        }

        private sealed class SyncProgress : System.IProgress<VhdAttachCommon.VirtualDiskProgress> {
            private readonly System.Action<VhdAttachCommon.VirtualDiskProgress> Handler;
            public SyncProgress(System.Action<VhdAttachCommon.VirtualDiskProgress> handler) { this.Handler = handler; }
            public void Report(VhdAttachCommon.VirtualDiskProgress value) => this.Handler(value);
        }

        private static class Native {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
                FileMode disposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref byte info, uint size);
        }
    }
}
