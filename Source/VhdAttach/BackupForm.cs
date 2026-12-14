using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal sealed class BackupForm : Form {
        private const string Operation = "Resumable backup";
        private const string PartialSuffix = ".partial";
        private readonly TextBox ImagePath = PathBox("Original image");
        private readonly TextBox Destination = PathBox("Final backup");
        private readonly TextBox Digest = PathBox("Verified SHA-256");
        private readonly Button Browse = Command("&Browse…");
        private readonly Button NewCopy = Command("&Save as…");
        private readonly Button OpenPartial = Command("&Open partial…");
        private readonly Button Start = Command("S&tart backup");
        private readonly Button Pause = Command("&Pause");
        private readonly Label Scope = new() { Name = "BackupScope", AutoSize = true, ForeColor = Ui.Muted, UseMnemonic = false };
        private readonly Label Status = new() { AutoSize = true, ForeColor = Ui.AccentDark, UseMnemonic = false };
        private readonly ProgressBar Meter = new() { Dock = DockStyle.Fill, AccessibleName = "Current phase" };
        private CancellationTokenSource Active;
        private bool Resume;

        internal BackupForm(string initialPath = null) {
            this.Font = SystemFonts.MessageBoxFont;
            this.Icon = Ui.AppIcon;
            this.Text = "Back up an image - " + Branding.ProductName;
            this.StartPosition = FormStartPosition.CenterParent;
            int unit = this.Font.Height;
            this.ClientSize = new Size(unit * 48, unit * 26);
            this.MinimumSize = new Size(unit * 40, unit * 24);

            var page = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(unit), ColumnCount = 3 };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            void Line(Control control, int row) {
                control.Dock = DockStyle.Fill;
                page.Controls.Add(control, 0, row);
                page.SetColumnSpan(control, 3);
            }
            Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, unit / 2, 3, 2) };
            Line(Caption("Original image"), 0);
            page.Controls.Add(ImagePath, 0, 1);
            page.SetColumnSpan(ImagePath, 2);
            page.Controls.Add(Browse, 2, 1);
            Line(Caption("Final backup  ·  Choose a different physical drive if possible."), 2);
            page.Controls.Add(Destination, 0, 3);
            page.Controls.Add(NewCopy, 1, 3);
            OpenPartial.Name = "OpenPartial";
            page.Controls.Add(OpenPartial, 2, 3);
            Scope.Margin = new Padding(3, unit / 2, 3, unit);
            Line(Scope, 4);
            Meter.Height = unit;
            Line(Meter, 5);
            Line(Status, 6);
            Line(Caption("Verified SHA-256"), 7);
            Line(Digest, 8);

            var close = Command("Close");
            close.Click += (s, e) => this.Close();
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(unit / 2) };
            footer.Controls.AddRange([close, Pause, Start]);
            var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
            scroll.ClientSizeChanged += (s, e) => {
                var width = Math.Max(1, scroll.ClientSize.Width - page.Padding.Horizontal - Scope.Margin.Horizontal);
                Scope.MaximumSize = Status.MaximumSize = new Size(width, 0);
            };
            scroll.Controls.Add(page);
            this.Controls.Add(scroll);
            this.Controls.Add(footer);
            this.Controls.Add(new Ui.Banner("Back up an image", "Copy a detached image and verify it without mounting or repairing it."));
            this.CancelButton = close;
            this.AcceptButton = Start;
            this.FormClosing += (s, e) => {
                if (Active == null) { return; }
                e.Cancel = true;
                RequestPause();
            };
            Browse.Click += (s, e) => ChooseImage();
            NewCopy.Click += (s, e) => ChooseDestination(resume: false);
            OpenPartial.Click += (s, e) => ChooseDestination(resume: true);
            Start.Click += async (s, e) => await RunBackup();
            Pause.Click += (s, e) => RequestPause();
            SelectImage(initialPath);
        }

        private static TextBox PathBox(string name) => new() {
            Name = name, AccessibleName = name, ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };

        private static Button Command(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(92, 28) };

        private void ChooseImage() {
            using var open = new OpenFileDialog {
                Title = "Choose the original detached image", RestoreDirectory = true,
                Filter = "Virtual disks (*.vhd, *.vhdx, *.avhd, *.avhdx, *.vsux)|*.vhd;*.vhdx;*.avhd;*.avhdx;*.vsux",
            };
            if (open.ShowDialog(this) == DialogResult.OK) { SelectImage(open.FileName); }
        }

        private void SelectImage(string source) {
            ImagePath.Text = !string.IsNullOrEmpty(source) && ResumableBackup.IsSupported(source) ? source : "";
            Scope.Text = "Only this image is copied. Back up any parent images separately."
                + (Path.GetExtension(ImagePath.Text).Equals(".vsux", StringComparison.OrdinalIgnoreCase)
                    ? " For older VSUX images, keep a separate copy of the original .vsux.json recovery file." : "");
            SetDestination("", false);
        }

        private void ChooseDestination(bool resume) {
            string source = ImagePath.Text;
            var ext = Path.GetExtension(source);
            using FileDialog dialog = resume
                ? new OpenFileDialog { Title = "Open the partial backup", Filter = "Partial backups (*" + ext + ".partial)|*" + ext + ".partial" }
                : new SaveFileDialog {
                    Title = "Choose a new backup file", Filter = "Disk image (*" + ext + ")|*" + ext,
                    DefaultExt = ext.TrimStart('.'), FileName = Path.GetFileNameWithoutExtension(source) + ".backup" + ext,
                    CheckWriteAccess = false, OverwritePrompt = false,
                };
            dialog.RestoreDirectory = true;
            if (dialog.ShowDialog(this) != DialogResult.OK) { return; }
            try {
                SetDestination(FinalPath(source, dialog.FileName, resume), resume);
            } catch (ArgumentException error) {
                Medo.MessageBox.ShowError(this, error.Message);
            }
        }

        internal static string FinalPath(string source, string selected, bool resume) {
            var suffix = Path.GetExtension(source) + (resume ? PartialSuffix : "");
            if (!ResumableBackup.IsSupported(source) || !selected.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Choose a file ending in " + suffix + ".");
            }
            var destination = resume ? selected[..^PartialSuffix.Length] : selected;
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Choose a backup name different from the original image.");
            }
            return destination;
        }

        private void SetDestination(string destination, bool resume) {
            Destination.Text = destination;
            Resume = resume;
            Digest.Clear();
            Meter.Value = 0;
            Status.ForeColor = Ui.AccentDark;
            Status.Text = resume ? "Saved data will be checked against the original before copying continues."
                : "To resume after a restart, use the same Windows account. Select the original image and choose Open partial.";
            UpdateCommands();
        }

        private void UpdateCommands() {
            Browse.Enabled = Active == null;
            NewCopy.Enabled = OpenPartial.Enabled = Active == null && ImagePath.TextLength != 0;
            Start.Enabled = Active == null && Destination.TextLength != 0 && Digest.TextLength == 0;
            Start.Text = Resume ? "&Resume" : "S&tart backup";
            Pause.Enabled = Active != null && !Active.IsCancellationRequested;
        }

        private void RequestPause() {
            if (Active == null || Active.IsCancellationRequested) { return; }
            Active.Cancel();
            Pause.Enabled = false;
            Status.Text = "Pausing… Keep both drives connected until the operation stops.";
        }

        private async Task RunBackup() {
            if (!Start.Enabled) { return; }
            string source = ImagePath.Text, destination = Destination.Text;
            bool resume = Resume;
            if (!CopyPreflight.Confirm(this, source, destination)) { return; }
            using var cancellation = new CancellationTokenSource();
            Active = cancellation;
            UpdateCommands();
            Meter.Value = 0;
            Status.ForeColor = Ui.AccentDark;
            Status.Text = "Checking the original and backup location…";
            var progress = new Progress<ResumableBackup.Progress>(p => {
                if (Active != cancellation || cancellation.IsCancellationRequested) { return; }
                Meter.Value = Percentage(p);
                Status.Text = DescribeProgress(p);
            });
            try {
                var (hash, receiptSaved) = await Task.Run(() => {
                    AuditLog.Started(Operation, source, destination);
                    try {
                        bool saved = false;
                        var digest = ResumableBackup.Run(source, destination, resume, progress, cancellation.Token,
                            (path, bytes) => CopyDestination.ConfirmTail(this, path, bytes),
                            verified: sha256 => saved = RecoveryCenter.RecordBackup(source, destination, sha256));
                        return (digest, saved);
                    } catch (Exception error) {
                        AuditLog.Failed(Operation, source, error);
                        throw;
                    }
                });
                Digest.Text = hash;
                Meter.Value = 100;
                Status.Text = "Verified the file contents. The copy retains any pending log and may still need repair before it can open.";
                if (!receiptSaved) { Status.Text += " Could not save the verification receipt. Keep the SHA-256 shown above."; }
                Status.ForeColor = receiptSaved ? Ui.Teal : Ui.Danger;
            } catch (OperationCanceledException) {
                Resume = await Task.Run(() => File.Exists(destination + PartialSuffix) && File.Exists(destination + PartialSuffix + ".resume"));
                Status.Text = Resume
                    ? "Paused. Keep the .partial and .partial.resume files together. Use Resume or reopen the .partial file later. Never mount a partial file."
                    : "Stopped. Could not find both partial files. Check the destination and choose a new file if needed.";
            } catch (Exception error) {
                Active = null; // Ignore late progress reports while showing the error.
                Status.ForeColor = Ui.Danger;
                Status.Text = "Backup stopped. Keep any partial files and check the error before retrying.";
                Medo.MessageBox.ShowError(this, Status.Text + "\n\n" + error.Message);
            } finally {
                Active = null;
                UpdateCommands();
            }
        }

        private static int Percentage(ResumableBackup.Progress p) =>
            p.Total > 0 ? (int)Math.Clamp(p.Current * 100.0 / p.Total, 0, 100) : 0;

        internal static string DescribeProgress(ResumableBackup.Progress p) {
            var text = $"{p.Phase}   {Percentage(p)}%   ·   {Ui.FormatSize(p.Current)} of {Ui.FormatSize(p.Total)}";
            if (p.BytesPerSecond > 0) { text += "   ·   " + Ui.FormatSize((long)p.BytesPerSecond) + "/s"; }
            if (p.Remaining is TimeSpan left && left > TimeSpan.Zero) {
                text += $"   ·   {(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00} left in this step";
            }
            return text;
        }
    }
}
