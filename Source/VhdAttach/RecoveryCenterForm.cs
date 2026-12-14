using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VhdAttach {
    internal sealed class RecoveryCenterForm : Form {
        private readonly ListView History = new() {
            Dock = DockStyle.Fill, View = View.Details, MultiSelect = false, HideSelection = false,
            FullRowSelect = true, ShowItemToolTips = true, AccessibleName = "Recent backups and repairs",
        };
        private readonly TextBox Details = new() {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window, AccessibleName = "Recovery details",
        };
        private readonly Button Inspect = new() { AutoSize = true, Text = "&Inspect recovery backup" };
        private readonly Button Browse = new() { AutoSize = true, Text = "&Browse…" };
        private readonly Button RefreshList = new() { AutoSize = true, Text = "&Refresh" };
        private readonly Button Copy = new() { AutoSize = true, Text = "Copy &path" };
        private readonly Button CloseForm = new() { AutoSize = true, Text = "Close" };
        private CancellationTokenSource Work;

        public RecoveryCenterForm() {
            this.Font = SystemFonts.MessageBoxFont;
            this.Icon = Ui.AppIcon;
            this.Text = "Recovery Center - VHD Studio";
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.StartPosition = FormStartPosition.CenterParent;
            int em = this.Font.Height;
            this.ClientSize = new Size(54 * em, 31 * em);
            this.MinimumSize = new Size(40 * em, 24 * em);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(em / 2) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8 * em));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            this.History.Columns.Add("Recorded", 8 * em);
            this.History.Columns.Add("Backup", 6 * em);
            this.History.Columns.Add("Last record", 13 * em);
            this.History.Columns.Add("Location", 23 * em);
            layout.Controls.Add(this.History);
            layout.Controls.Add(this.Details);
            layout.Controls.Add(new Label { Text = "Inspection reads the entire selected backup. A metadata snapshot cannot replace a full image.",
                AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(4, em / 3, 4, em / 3) });
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange([this.CloseForm, this.Inspect, this.Copy, this.Browse, this.RefreshList]);
            layout.Controls.Add(buttons);
            this.Controls.Add(layout);
            this.Controls.Add(new Ui.Banner("Recovery Center", "Read-only checks. No image is mounted, changed or restored.") { Font = this.Font });
            this.CancelButton = this.CloseForm;
            this.CloseForm.DialogResult = DialogResult.None; // Escape cancels active work before the dialog may close.
            this.CloseForm.Click += (_, _) => { if (this.Work == null) { Close(); } else { this.Work.Cancel(); } };
            this.FormClosing += (_, e) => {
                if (this.Work != null && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; this.Work.Cancel(); }
            };
            this.History.SelectedIndexChanged += (_, _) => { if (this.Work == null) { ShowSelection(); } };
            this.Inspect.Click += async (_, _) => await RunAsync(Selected);
            this.RefreshList.Click += async (_, _) => await RunAsync(null);
            this.Browse.Click += async (_, _) => await ChooseFileAsync();
            this.Copy.Click += (_, _) => {
                if (Selected == null) { return; }
                try { Clipboard.SetText(Selected.Location); }
                catch (System.Runtime.InteropServices.ExternalException ex) { Medo.MessageBox.ShowError(this, ex.Message); }
            };
            this.Shown += async (_, _) => await RunAsync(null);
            UpdateButtons();
        }

        private RecoveryCenter.Entry Selected => this.History.SelectedItems.Count == 1
            ? (RecoveryCenter.Entry)this.History.SelectedItems[0].Tag : null;

        private void UpdateButtons() {
            this.History.Enabled = this.Browse.Enabled = this.RefreshList.Enabled = this.Work == null;
            this.Copy.Enabled = this.Inspect.Enabled = this.Work == null && Selected != null;
            this.CloseForm.Text = this.Work == null ? "Close" : "Cancel";
        }

        private void ShowSelection() {
            UpdateButtons();
            var entry = Selected;
            this.Details.ForeColor = SystemColors.WindowText;
            this.Details.Text = entry == null ? "Choose a recent backup or browse for a snapshot manifest, report or disk image."
                : $"{entry.Location}\r\n{entry.Status}. Use Inspect to check the files now."
                    + (entry.Source == null ? "" : "\r\nOriginal image   " + entry.Source)
                    + (entry.Sha256 == null ? "" : "\r\nSaved SHA-256   " + entry.Sha256);
        }

        private static ListViewItem Row(RecoveryCenter.Entry entry) {
            var date = entry.Time == default ? "Selected" : entry.Time.LocalDateTime.ToString("g");
            return new ListViewItem(new[] { date, entry.Metadata ? "Metadata" : "Image", entry.Status, entry.Location }) {
                Tag = entry, ToolTipText = entry.Location,
            };
        }

        private async Task ChooseFileAsync() {
            using var dialog = new OpenFileDialog {
                Title = "Select a recovery file or image backup", RestoreDirectory = true, DereferenceLinks = false,
                Filter = "Recovery files|manifest-before.json;replay-*.json;metadata-*.bin;*.vhd;*.vhdx;*.avhd;*.avhdx;*.vsux|All files|*.*",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) { return; }
            try {
                await RunAsync(RecoveryCenter.FromSelection(dialog.FileName), browse: true);
            } catch (ArgumentException ex) { Medo.MessageBox.ShowError(this, ex.Message); }
        }

        private async Task RunAsync(RecoveryCenter.Entry entry, bool browse = false) {
            if (this.Work != null) { return; }
            using var cancellation = new CancellationTokenSource();
            this.Work = cancellation;
            UpdateButtons();
            this.Details.ForeColor = Ui.AccentDark;
            this.Details.Text = entry == null || browse ? "Reading recent local records…" : "Inspecting " + entry.Location;
            try {
                if (browse) {
                    var match = await Task.Run(() => RecoveryCenter.FindReceipt(entry, cancellation.Token));
                    if (IsDisposed) { return; }
                    cancellation.Token.ThrowIfCancellationRequested();
                    var row = this.History.Items.Cast<ListViewItem>().FirstOrDefault(r =>
                        string.Equals(((RecoveryCenter.Entry)r.Tag).Location, entry.Location, StringComparison.OrdinalIgnoreCase));
                    if (row != null && match.Sha256 != null) { row.Remove(); row = null; }
                    row ??= this.History.Items.Insert(0, Row(match));
                    row.Selected = true;
                    row.EnsureVisible();
                    ShowSelection();
                } else if (entry == null) {
                    var records = await Task.Run(() => RecoveryCenter.Recent(cancellation.Token));
                    if (IsDisposed) { return; }
                    this.History.BeginUpdate();
                    try {
                        this.History.Items.Clear();
                        this.History.Items.AddRange(records.Select(Row).ToArray());
                    } finally { this.History.EndUpdate(); }
                    if (records.Length > 0) { this.History.Items[0].Selected = true; }
                    ShowSelection();
                } else {
                    var progress = new Progress<int>(percent => {
                        if (this.Work == cancellation && !IsDisposed) { this.Details.Text = $"Reading backup   {percent}%\r\n{entry.Location}"; }
                    });
                    var report = await Task.Run(() => RecoveryCenter.Inspect(entry, progress, cancellation.Token));
                    if (IsDisposed) { return; }
                    this.Details.ForeColor = SystemColors.WindowText;
                    this.Details.Text = entry.Location + "\r\n" + report;
                }
            } catch (OperationCanceledException) {
                if (!IsDisposed) { this.Details.Text = "Cancelled. No files changed."; }
            } catch (Exception ex) {
                if (!IsDisposed) {
                    this.Details.ForeColor = Ui.Danger;
                    this.Details.Text = (entry == null ? "Could not load history." : "Verification did not finish.\r\n" + entry.Location)
                        + "\r\n" + ex.Message;
                }
            } finally {
                this.Work = null;
                if (!IsDisposed) { UpdateButtons(); }
            }
        }
    }
}
