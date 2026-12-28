using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal partial class MainForm {
        private async void ShowAttachedDashboard() {
            using var dashboard = new AttachedImagesForm(VhdFileName);
            dashboard.ShowDialog(this);
            if (dashboard.ImageToOpen != null) {
                // Opening an attached image here is inspection only. Skip any file conversion prompts.
                try {
                    if (await SelectImage(new FileInfo(dashboard.ImageToOpen)) && dashboard.ReviewTemporary) { ShowTemporaryAttach(); }
                } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                    Medo.MessageBox.ShowError(this, "Could not select the attached image.\n\n" + ex.Message);
                }
            } else {
                if (dashboard.DetachAttempted) { RefreshSafetySelection(); }
                if (dashboard.StartupSelection != null) { ShowOptions(dashboard.StartupSelection); }
            }
        }
    }

    internal sealed class AttachedImagesForm : Form {
        private readonly ListView Images = new() {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, ShowItemToolTips = true, AccessibleName = "Attached disk images",
        };
        private readonly TextBox Selection = new() {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, BackColor = SystemColors.Window,
            ScrollBars = ScrollBars.Vertical, AccessibleName = "Selected image details",
        };
        private readonly Label Status = new() { AutoSize = true, UseMnemonic = false, AccessibleRole = AccessibleRole.StatusBar };
        private readonly Button RefreshList = new() { AutoSize = true, Text = "&Refresh" };
        private readonly Button OpenImage = new() { AutoSize = true, Text = "&Open in VHD Studio" };
        private readonly Button ManageTemporary = new() { AutoSize = true, Text = "Review &temporary disk…" };
        private readonly Button StartupSettings = new() { AutoSize = true, Text = "&Startup settings…" };
        private readonly Button Detach = new() { AutoSize = true };
        private readonly Button CloseForm = new() { AutoSize = true, Text = "Close", DialogResult = DialogResult.Cancel };
        private bool Scanning;
        private bool Detaching;
        private AttachedImage Selected => Images.SelectedItems.Count == 1 ? (AttachedImage)Images.SelectedItems[0].Tag : null;
        internal string ImageToOpen { get; private set; }
        internal bool ReviewTemporary { get; private set; }
        internal string StartupSelection { get; private set; }
        internal bool DetachAttempted { get; private set; }

        internal AttachedImagesForm(string initialPath) {
            Font = SystemFonts.MessageBoxFont;
            Icon = Ui.AppIcon;
            Text = "Attached images - " + Branding.ProductName;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            var em = Font.Height;
            MinimumSize = new Size(42 * em, 22 * em);
            ClientSize = new Size(60 * em, 28 * em);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(em / 2) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, em * 5));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Images.Columns.Add("Image", em * 13);
            Images.Columns.Add("Volumes", em * 10);
            Images.Columns.Add("Access", em * 7);
            Images.Columns.Add("Capacity", em * 6);
            Images.Columns.Add("Startup setting", em * 8);
            Images.Columns.Add("Image location", em * 22);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange([CloseForm, Detach, ManageTemporary, OpenImage, StartupSettings, RefreshList]);
            layout.Controls.Add(Images);
            layout.Controls.Add(Selection);
            layout.Controls.Add(Status);
            layout.Controls.Add(buttons);
            Controls.Add(layout);
            Controls.Add(new Ui.Banner("Attached images", "Select an image to review its location and mount points.") { Font = Font });
            CancelButton = CloseForm;
            KeyPreview = true;
            KeyDown += async (_, e) => { if (e.KeyCode == Keys.F5) { e.Handled = true; await LoadImages(Selected?.FileName); } };
            RefreshList.Click += async (_, _) => await LoadImages(Selected?.FileName);
            Shown += async (_, _) => await LoadImages(initialPath);
            Images.SelectedIndexChanged += (_, _) => UpdateSelection();
            Images.ItemActivate += (_, _) => OpenImage.PerformClick();
            OpenImage.Click += (_, _) => { ImageToOpen = Selected.FileName; Close(); };
            StartupSettings.Click += (_, _) => { StartupSelection = Selected.FileName; Close(); };
            ManageTemporary.Click += (_, _) => { ReviewTemporary = true; OpenImage.PerformClick(); };
            Detach.Click += async (_, _) => await DetachSelected();
            FormClosing += (_, e) => { if (Detaching) { e.Cancel = true; } };
            UpdateSelection();
        }

        private void UpdateSelection() {
            bool ready = !Scanning && !Detaching;
            var image = ready ? Selected : null;
            Images.Enabled = RefreshList.Enabled = ready;
            CloseForm.Enabled = !Detaching;
            OpenImage.Enabled = image?.CanOpen == true;
            StartupSettings.Enabled = OpenImage.Enabled && !image.IsVsux && !image.Temporary && image.Startup != "Off";
            ManageTemporary.Visible = image?.Temporary == true;
            Detach.Enabled = image?.CanDetach == true;
            Detach.Text = image?.IsVsux == true ? "&Detach && lock…" : "Safely &detach…";
            Selection.Text = image == null ? "" : (image.FileName ?? "Image path unavailable")
                + "\r\n" + image.Device + "    " + image.Volumes
                + (image.CanDetach ? "" : "\r\nDirect detach requires a verified local image identity and access mode.");
        }

        private async Task LoadImages(string selectPath, string result = null) {
            if (Scanning || Detaching) { return; }
            Scanning = true;
            Images.Items.Clear();
            UpdateSelection();
            Status.ForeColor = Ui.Muted;
            Status.Text = "Checking attached images…";
            try {
                var (images, partial) = await Task.Run(AttachedImage.Scan);
                if (IsDisposed || !Visible) { return; }
                foreach (var image in images) {
                    var name = (image.Temporary ? "Temporary · " : "") + (Path.GetFileName(image.FileName) ?? image.Device);
                    var item = new ListViewItem(new[] { name, image.Volumes, image.Access, image.Capacity.HasValue ? Ui.FormatSize(image.Capacity) : "Unknown",
                        image.Startup, image.FileName ?? "Unavailable" }) { Tag = image, ToolTipText = image.FileName ?? image.Device };
                    Images.Items.Add(item);
                    if (selectPath != null && string.Equals(image.FileName, selectPath, StringComparison.OrdinalIgnoreCase)) {
                        item.Selected = true;
                        item.EnsureVisible();
                    }
                }
                Status.Text = (result == null ? "" : result + "  ") + (partial
                    ? "Windows could not check every device. Some images may be missing. Press F5 to retry." : images.Length == 0
                    ? "No attached images found." : $"Attached images ({images.Length})    F5 to refresh");
                Status.ForeColor = partial ? Ui.Danger : result == null ? Ui.Muted : Ui.AccentDark;
            } catch (Exception ex) {
                if (IsDisposed || !Visible) { return; }
                Status.Text = "Could not check attached images. " + ex.Message;
                Status.ForeColor = Ui.Danger;
            } finally {
                Scanning = false;
                if (!IsDisposed && Visible) { UpdateSelection(); }
            }
        }

        private async Task DetachSelected() {
            var image = Selected;
            if (Scanning || Detaching || image?.CanDetach != true) { return; }
            var question = image.IsVsux ? "Safely detach and lock this image?" : "Safely detach this image?";
            if (Medo.MessageBox.ShowQuestion(this, question + "\n\n" + image.FileName + "\n" + image.Volumes +
                    "\n\nSave your work and close open files first.", "Confirm detach",
                    MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }

            Detaching = DetachAttempted = true;
            UpdateSelection();
            Status.Text = "Checking and detaching " + Path.GetFileName(image.FileName) + "…";
            string result = null;
            try {
                await Task.Run(image.Recheck);
                if (image.IsVsux) {
                    if (VsuxForm.RunOperation(this, "Lock", image.FileName, expectedIdentity: image.Identity, expectedDiskId: image.DiskId) == DialogResult.OK) {
                        result = "Detached and locked.";
                    }
                } else {
                    var response = await Task.Run(() => PipeClient.SafeDetach(image.FileName, image.Identity.Value, image.DiskId));
                    if (response.IsError) { throw new IOException(response.Message); }
                    result = image.Temporary ? "Detached. Use Tools → Temporary writable disk to review changes." : "Detached.";
                }
            } catch (Exception ex) {
                Medo.MessageBox.ShowWarning(this, "Detach was not confirmed. Check the refreshed list before retrying.\n\n" + ex.Message);
            } finally { Detaching = false; }
            await LoadImages(image.FileName, result);
        }
    }
}
