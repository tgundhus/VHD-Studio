using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal partial class MainForm {
        private void ShowWslWizard() {
            if (!Ui.IsElevated) {
                using var identity = WindowsIdentity.GetCurrent();
                try { Ui.RunElevated("/WslCleanup " + identity.User.Value, wait: false); }
                catch (Win32Exception error) { Medo.MessageBox.ShowError(this, error.Message); }
                return;
            }
            using var form = new WslCleanupForm();
            form.ShowDialog(this);
            RefreshSafetySelection();
        }
    }

    internal sealed class WslCleanupForm : Form {
        private readonly ListView Images = new() {
            AccessibleName = "Images to compact", View = View.Details, FullRowSelect = true,
            CheckBoxes = true, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        private readonly CheckBox Shutdown = new() { AutoSize = true, Text = "Run wsl --shutdown first (stops all WSL distributions)" };
        private readonly Button Browse = new() { Text = "&Add VHDX…", AutoSize = true };
        private readonly Button Run = new() { Text = "&Choose backup folder…", AutoSize = true, Enabled = false };
        private readonly Button Stop = new() { Text = "&Close", AutoSize = true };
        private readonly Label Status = new() { AutoSize = true, ForeColor = Ui.AccentDark, UseMnemonic = false };
        private readonly ProgressBar Meter = new() { AccessibleName = "Current image progress" };
        private CancellationTokenSource Active;
        private ListViewItem Current;

        // WSL registrations and Docker data are per-user. A different administrator's profile is unrelated.
        internal static bool SameAccount(string[] args, string sid) =>
            args is [_, "/WslCleanup", var requested] && !string.IsNullOrEmpty(sid) && requested == sid;

        internal static int RunHelper(string[] args) {
            using var identity = WindowsIdentity.GetCurrent();
            if (!Ui.IsElevated || !SameAccount(args, identity.User?.Value)) {
                Medo.MessageBox.ShowError(null, "Open WSL cleanup as an administrator under the same Windows account that owns the distributions.");
                return 1;
            }
            using var form = new WslCleanupForm { StartPosition = FormStartPosition.CenterScreen };
            Application.Run(form);
            return 0;
        }

        internal WslCleanupForm() {
            Text = "WSL and Docker cleanup - " + Branding.ProductName;
            StartPosition = FormStartPosition.CenterParent;
            Font = SystemFonts.MessageBoxFont;
            Icon = Ui.AppIcon;
            int unit = Font.Height;
            ClientSize = new Size(unit * 55, unit * 30);
            MinimumSize = new Size(unit * 44, unit * 26);
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(unit) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            void Add(Control control, int row) {
                page.RowStyles.Add(row == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
                control.Dock = DockStyle.Fill;
                page.Controls.Add(control, 0, row);
            }
            Add(new Label {
                AutoSize = true,
                Text = "1. Select the images to compact. For a moved Docker data disk or an unlisted distribution, use Add VHDX.",
            }, 0);
            Images.Columns.Add("Distribution or source", 12 * unit);
            Images.Columns.Add("File size", 6 * unit);
            Images.Columns.Add("Space saved", 8 * unit);
            Images.Columns.Add("Image path", 32 * unit);
            Add(Images, 1);
            Add(new Label {
                AutoSize = true,
                Text = "2. In each selected Linux distribution, run sudo fstrim -v / to mark free space if supported. Save work and quit Docker Desktop. Keep the images offline until cleanup finishes.",
            }, 2);
            Add(Shutdown, 3);
            Add(new Label {
                AutoSize = true,
                Text = "3. Choose a separate drive for the full backups. Each image is backed up and verified before compacting zeroed blocks. Backups are retained.",
            }, 4);
            Meter.Height = unit;
            Add(Meter, 5);
            Add(Status, 6);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(unit / 2) };
            footer.Controls.AddRange([Stop, Run, Browse]);
            Controls.Add(page);
            Controls.Add(footer);
            Controls.Add(new Ui.Banner("WSL and Docker cleanup", "Reclaim host storage from local, dynamically expanding VHDX files."));
            Shown += async (_, _) => await LoadImages(null);
            Browse.Click += async (_, _) => {
                using var picker = new OpenFileDialog { Filter = "WSL or Docker disk (*.vhdx)|*.vhdx", RestoreDirectory = true };
                if (picker.ShowDialog(this) == DialogResult.OK) { await LoadImages(picker.FileName); }
            };
            Images.ItemChecked += (_, _) => Run.Enabled = Active == null && Images.CheckedItems.Count > 0;
            Run.Click += async (_, _) => await Review();
            Stop.Click += (_, _) => Close();
            FormClosing += (_, e) => {
                if (Active == null) { return; }
                e.Cancel = true;
                Active.Cancel();
                Stop.Enabled = false;
                Status.Text = "Stopping safely… Keep drives connected until the operation finishes.";
            };
        }

        private void SetBusy(bool busy) {
            Browse.Enabled = Images.Enabled = Shutdown.Enabled = !busy;
            Run.Enabled = !busy && Images.CheckedItems.Count > 0;
            Stop.Enabled = true;
            Stop.Text = busy ? "&Cancel" : "&Close";
        }

        private async Task LoadImages(string path) {
            SetBusy(true);
            Status.Text = "Looking for local WSL and Docker images…";
            try {
                var found = await Task.Run(() => path == null ? WslCleanup.Discover() : [WslCleanup.InspectFile(Path.GetFileName(path), path)]);
                if (IsDisposed || Disposing) { return; }
                foreach (var image in found) {
                    if (Images.Items.Cast<ListViewItem>().Any(row => ((WslCleanup.Image)row.Tag).Identity == image.Identity)) { continue; }
                    Images.Items.Add(new ListViewItem(new[] { image.Name, Ui.FormatSize(image.Length), "", image.Path }) {
                        Tag = image, ToolTipText = image.Path, Checked = path != null,
                    });
                }
                Status.Text = Images.Items.Count == 0 ? "No accessible images found. Add a local VHDX to continue." : "Select one or more images to begin.";
            } catch (Exception error) {
                if (!IsDisposed) { Status.Text = "Could not load images. " + error.Message; }
            } finally {
                if (!IsDisposed) { SetBusy(false); }
            }
        }

        private async Task Review() {
            var rows = Images.CheckedItems.Cast<ListViewItem>().ToArray();
            if (Active != null || rows.Length == 0) { return; }
            using var folder = new FolderBrowserDialog { Description = "Choose a local folder for verified full backups", UseDescriptionForTitle = true };
            if (folder.ShowDialog(this) != DialogResult.OK) { return; }
            using var run = new CancellationTokenSource();
            Active = run;
            SetBusy(true);
            Meter.Value = 0;
            int completed = 0;
            long saved = 0;
            string Summary() => $"{completed} of {rows.Length} compacted. {Ui.FormatSize(Math.Abs(saved))} "
                + (saved >= 0 ? "reclaimed" : "added") + " excluding retained backups.";
            try {
                Status.ForeColor = Ui.AccentDark;
                Status.Text = "Checking images and backup space…";
                var selected = rows.Select(row => (WslCleanup.Image)row.Tag).ToArray();
                using var destination = PathGuard.Open(folder.SelectedPath, directory: true, rejectHardLinks: false);
                var jobs = await Task.Run(() => {
                    if (new DriveInfo(Path.GetPathRoot(destination.FinalPath)).DriveType is not (DriveType.Fixed or DriveType.Removable)
                        || (File.GetAttributes(destination.FinalPath) & FileAttributes.Encrypted) != 0) {
                        throw new IOException("Choose a local backup folder without EFS encryption.");
                    }
                    return WslCleanup.Plan(selected.Select(WslCleanup.CheckSelection), destination.FinalPath, VirtualDiskBackup.GetFreeSpace(destination.FinalPath));
                });
                run.Token.ThrowIfCancellationRequested();
                if (jobs.Any(job => !CopyPreflight.Confirm(this, job.Image.Path, job.Backup))) { Status.Text = "Cancelled before cleanup."; return; }
                var summary = (Shutdown.Checked ? "Stop all WSL distributions? Unsaved work can be lost.\n\n" : "")
                    + $"Back up and compact these {jobs.Length} images in place?\n\n" + string.Join("\n", jobs.Select(j => j.Image.Path))
                    + "\n\nVerified copies will be kept in " + destination.FinalPath + ". The batch stops at the first failure.";
                if (Medo.MessageBox.ShowQuestion(this, summary, Text, MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
                    Status.Text = "Cancelled before cleanup.";
                    return;
                }
                if (Shutdown.Checked) {
                    Status.Text = "Waiting for WSL to stop…";
                    await Task.Run(WslCleanup.ShutDown, run.Token);
                }
                foreach (var job in jobs) {
                    run.Token.ThrowIfCancellationRequested();
                    var row = Current = rows[completed];
                    row.EnsureVisible();
                    row.ToolTipText = job.Image.Path + "\nBackup: " + job.Backup;
                    var label = $"{completed + 1} of {jobs.Length} · {job.Image.Name} · ";
                    Status.Text = label + "Checking the offline image…";
                    Meter.Value = 0;
                    var progress = new Progress<VirtualDiskProgress>(p => {
                        if (Active != run || Current != row || run.IsCancellationRequested) { return; }
                        Meter.Value = Math.Clamp(p.Percentage, 0, 100);
                        Status.Text = label + (p.Phase ?? "Compacting") + $" {Meter.Value}%";
                    });
                    var result = await Task.Run(() => WslCleanup.Compact(job, progress, run.Token));
                    Current = null;
                    row.SubItems[1].Text = Ui.FormatSize(result.Length);
                    row.SubItems[2].Text = result.Saved >= 0 ? Ui.FormatSize(result.Saved) : "Grew " + Ui.FormatSize(-result.Saved);
                    row.ToolTipText += $"\nOn disk: {Ui.FormatSize(result.Before)} → {Ui.FormatSize(result.After)}";
                    row.Checked = false;
                    saved += result.Saved;
                    completed++;
                    if (result.ReceiptWarning != null) { Medo.MessageBox.ShowWarning(this, result.ReceiptWarning); }
                }
                Meter.Value = 100;
                Status.Text = Summary();
                Status.ForeColor = Ui.Teal;
            } catch (OperationCanceledException) {
                Status.Text = Summary() + " Stopped. Keep partial backups and their resume files together for Maintenance.";
            } catch (Exception error) {
                var detail = Current?.ToolTipText;
                Current = null;
                Status.ForeColor = Ui.Danger;
                Status.Text = Summary() + " Cleanup stopped. Check the image and keep any backups.";
                Medo.MessageBox.ShowError(this, Status.Text + "\n\n" + detail + "\n\n" + error.Message);
            } finally {
                Current = null;
                Active = null;
                SetBusy(false);
            }
        }
    }
}
