using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal sealed class SafeRemovalForm : Form {
        private readonly ComboBox Drives = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "USB drive" };
        private readonly Button RefreshButton = new() { Text = "&Refresh", AutoSize = true };
        private readonly Button RemoveButton = new() { Text = "&Safely remove…", AutoSize = true, Enabled = false };
        private readonly Button CloseButton = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        private readonly TextBox Details = new() {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BackColor = SystemColors.Window,
            ScrollBars = ScrollBars.Vertical, AccessibleName = "Selected drive, volumes and attached images",
        };
        private readonly Label Status = new() { Dock = DockStyle.Fill, AutoSize = true, UseMnemonic = false, AccessibleRole = AccessibleRole.StatusBar };
        private readonly ProgressBar Progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Height = 7, Visible = false };
        private readonly HashSet<string> KnownImages = new(StringComparer.OrdinalIgnoreCase);
        private bool Busy;
        private ExternalDrive[] Choices = Array.Empty<ExternalDrive>();
        private ExternalDrive Selected => Choices.ElementAtOrDefault(Drives.SelectedIndex);

        internal SafeRemovalForm(string initialPath = null) {
            Text = "Safely remove a USB drive - " + Branding.ProductName;
            Icon = Ui.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Font = SystemFonts.MessageBoxFont;
            var unit = Font.Height;
            MinimumSize = new Size(unit * 34, unit * 23);
            ClientSize = new Size(unit * 42, unit * 27);
            CancelButton = CloseButton;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(unit), ColumnCount = 2, RowCount = 6 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (var i = 0; i < layout.RowCount; i++) {
                layout.RowStyles.Add(i == 2 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            }
            AddWide(new Label { Text = "Select a &USB drive and review every volume and attached image.", AutoSize = true }, 0);
            layout.Controls.Add(Drives, 0, 1);
            layout.Controls.Add(RefreshButton, 1, 1);
            AddWide(Details, 2);
            AddWide(Progress, 3);
            AddWide(Status, 4);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange(new Control[] { CloseButton, RemoveButton });
            AddWide(buttons, 5);
            Controls.Add(layout);
            Controls.Add(new Ui.Banner("Safely remove a USB drive", "Save your work and close files before disconnecting.") { Font = Font });

            if (initialPath != null && VsuxOperations.IsVsuxPath(initialPath)) { KnownImages.Add(initialPath); }
            Shown += async (s, e) => await Scan(initialPath);
            RefreshButton.Click += async (s, e) => await Scan(null);
            Drives.SelectedIndexChanged += (s, e) => ReviewSelection();
            RemoveButton.Click += async (s, e) => await RemoveSelected();
            FormClosing += (s, e) => { if (Busy) { e.Cancel = true; } };

            void AddWide(Control control, int row) {
                layout.Controls.Add(control, 0, row);
                layout.SetColumnSpan(control, 2);
            }
        }

        private void SetBusy(bool busy) {
            Busy = busy;
            RefreshButton.Enabled = CloseButton.Enabled = !busy;
            Drives.Enabled = !busy && Choices.Length > 0;
            RemoveButton.Enabled = !busy && Selected != null;
            Progress.Visible = busy;
        }

        private void SetStatus(string message, Color? color = null) {
            Status.ForeColor = color ?? SystemColors.ControlText;
            Status.Text = message;
        }

        private async Task Scan(string initialPath) {
            if (Busy) { return; }
            SetBusy(true);
            Drives.Items.Clear();
            Choices = Array.Empty<ExternalDrive>();
            Details.Clear();
            SetStatus("Checking USB drives and their attached images…");
            try {
                Choices = await Task.Run(ExternalDrive.Discover);
                foreach (var drive in Choices) { Drives.Items.Add(Description(drive)); }
                if (Choices.Length == 0) {
                    SetStatus("No supported USB drives found. For other devices use Safely Remove Hardware in Windows.");
                } else {
                    SetStatus("Choose a drive. Nothing will be detached until you confirm.");
                    if (!string.IsNullOrEmpty(initialPath)) {
                        Drives.SelectedIndex = Array.FindIndex(Choices, drive => drive.ContainsImage(initialPath));
                    }
                }
            } catch (Exception error) {
                Drives.Items.Clear();
                Choices = Array.Empty<ExternalDrive>();
                Details.Clear();
                SetStatus("Could not check USB drives. Keep the drive connected.", Ui.Danger);
                Medo.MessageBox.ShowError(this, Status.Text + "\n\n" + error.Message);
            } finally { SetBusy(false); }
        }

        private static string Description(ExternalDrive drive) {
            var letters = drive.Volumes.Where(path => path.Length == 3 && path[1] == ':');
            return $"Disk {drive.Number}   {string.Join("  ", letters)}   {drive.Name}";
        }

        private void ReviewSelection() {
            var drive = Selected;
            RemoveButton.Enabled = !Busy && drive != null;
            if (drive == null) { return; }
            var lines = new List<string> { Description(drive), drive.DeviceId, "", "Volumes and mount points" };
            lines.AddRange(drive.Volumes);
            lines.Add("");
            lines.Add($"Attached images ({drive.Images.Length})");
            foreach (var path in drive.Images) {
                lines.Add((VsuxOperations.IsVsuxPath(path) ? "Detach and lock   " : "Detach   ") + path);
            }
            Details.Lines = lines.ToArray();
            SetStatus("Windows will check the whole drive for use. If removal stops, keep the drive connected.");
        }

        private async Task RemoveSelected() {
            var drive = Selected;
            if (Busy || drive == null) { return; }
            var description = Description(drive);
            var message = "Remove this entire USB drive, including all its volumes?\n\n" + description + "\n" + drive.DeviceId;
            if (drive.Images.Length > 0) {
                message += drive.Images.Length == 1
                    ? "\n\nVHD Studio will detach the listed image."
                    : $"\n\nVHD Studio will detach all {drive.Images.Length} listed images.";
                if (drive.Images.Any(VsuxOperations.IsVsuxPath)) {
                    message += " VSUX images will be locked. You may be asked for a password.";
                }
            }
            message += "\n\nOpen files can stop removal. Images already detached will stay detached. Wait for confirmation before unplugging.";
            if (Medo.MessageBox.ShowQuestion(this, message, "Confirm USB drive removal", MessageBoxButtons.YesNo,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }

            SetBusy(true);
            SetStatus("Checking the selected drive…");
            KnownImages.UnionWith(drive.Images.Where(VsuxOperations.IsVsuxPath));
            var removal = new SafeRemoval(
                path => PipeClient.SafeDetach(path, drive.GetImageIdentity(path)),
                path => Invoke(() => VsuxForm.RunOperation(this, "Lock", path, expectedIdentity: drive.GetImageIdentity(path))),
                VsuxOperations.IsLockedForRemoval,
                () => SafeRemoval.CheckPreviousSessions(KnownImages, drive.ContainsImage, drive.Images,
                    VsuxOperations.IsLockedForRemoval, ImageSession.GetLocalCandidates(drive.Volumes)),
                status => Invoke(() => SetStatus(status)));
            try {
                await Task.Run(() => RemoveDrive(drive, removal));
                SetStatus("Windows confirmed removal. You can now unplug " + description + ".", Ui.AccentDark);
                Details.Clear();
            } catch (Exception error) {
                SetStatus("Removal was not confirmed. Keep the drive connected and refresh before retrying.", Ui.Danger);
                var verified = drive.Images.Take(removal.VerifiedCount).ToList();
                if (verified.Count > 0) { verified.Insert(0, "These images were detached during this attempt"); }
                Details.Lines = verified.ToArray();
                Medo.MessageBox.ShowWarning(this, Status.Text + "\n\n" + error.Message);
            } finally {
                // A failure can occur after some images were detached. Never reuse a stale selection.
                Drives.Items.Clear();
                Choices = Array.Empty<ExternalDrive>();
                SetBusy(false);
            }
        }

        private static void RemoveDrive(ExternalDrive drive, SafeRemoval removal) {
            const string operation = "Safely remove USB drive";
            AuditLog.Started(operation, drive.DeviceId, Description(drive));
            try {
                removal.Run(drive);
                AuditLog.Succeeded(operation, drive.DeviceId);
            } catch (Exception error) {
                AuditLog.Failed(operation, drive.DeviceId, error);
                throw;
            }
        }
    }
}
