using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttach.Storage;
using VhdAttachCommon;

namespace VhdAttach {
    internal partial class MainForm {
        private void ShowTemporaryAttach() {
            try {
                var path = TemporaryDisk.Supported(VhdFileName) ? VhdFileName : null;
                if (!Ui.IsElevated) {
                    Ui.RunElevated("/Temporary" + (path == null ? "" : " " + Ui.Quote(path)), wait: false);
                    return;
                }
                using var form = new TemporaryDiskForm(path);
                form.ShowDialog(this);
                UpdateData(VhdFileName);
            } catch (Exception error) { Medo.MessageBox.ShowError(this, error.Message); }
        }
    }

    internal sealed class TemporaryDiskForm : Form {
        private readonly ListBox Sessions = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };
        private readonly TextBox Details = new() { ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly Button Attach = new() { AutoSize = true, Text = "Attach" };
        private readonly Button Detach = new() { AutoSize = true, Text = "Safe detach" };
        private readonly Button Keep = new() { AutoSize = true, Text = "Keep files…" };
        private readonly Button Merge = new() { AutoSize = true, Text = "Review merge…" };
        private readonly Button Discard = new() { AutoSize = true, Text = "Discard changes…", ForeColor = Ui.Danger };
        private readonly string InitialPath;
        private TemporaryDisk Selected => Sessions.SelectedItem as TemporaryDisk;
        private int Revision;

        internal TemporaryDiskForm(string path) {
            InitialPath = TemporaryDisk.Supported(path) ? path : null;
            Text = "Temporary writable disks — " + Branding.ProductName;
            Icon = Ui.AppIcon;
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(Font.Height * 36, Font.Height * 24);
            Size = new Size(Font.Height * 49, Font.Height * 29);
            using var user = WindowsIdentity.GetCurrent();
            var header = new Ui.Banner("Temporary writable disks", "Changes go to a child disk. Closing this window keeps both files and any attachment.");
            var create = new Button { Text = "New temporary disk…", AutoSize = true };
            var refresh = new Button { Text = "Refresh", AutoSize = true };
            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            top.Controls.AddRange([create, refresh, new Label { Text = "Sessions for " + user.Name, AutoSize = true, Anchor = AnchorStyles.Left }]);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            actions.Controls.AddRange([Attach, Detach, Keep, Merge, Discard]);
            var body = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill, Padding = new Padding(Font.Height / 2) };
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(top);
            body.Controls.Add(Sessions);
            body.Controls.Add(Details);
            body.Controls.Add(actions);
            Controls.Add(body);
            Controls.Add(header);

            Sessions.Format += (_, e) => { if (e.ListItem is TemporaryDisk disk) { e.Value = disk.Child; } };
            Sessions.FormattingEnabled = true;
            Sessions.SelectedIndexChanged += (_, _) => Inspect();
            Shown += (_, _) => Reload(InitialPath);
            refresh.Click += (_, _) => Reload(Selected?.Child);
            create.Click += (_, _) => StartSession();
            Attach.Click += (_, _) => {
                string notices = null;
                if (Change("Attaching temporary disk", disk => notices = disk.Attach())) { ShowNotices(notices); }
            };
            Detach.Click += (_, _) => Change("Safely detaching temporary disk", disk => disk.Detach());
            Keep.Click += (_, _) => Finish(keep: true);
            Discard.Click += (_, _) => Finish(keep: false);
            Merge.Click += (_, _) => ReviewMerge();
        }

        private void Reload(string preferred) {
            Sessions.Items.Clear();
            try {
                var records = TemporaryDisk.Sessions();
                Sessions.Items.AddRange(records);
                Sessions.SelectedItem = records.FirstOrDefault(d => string.Equals(d.Child, preferred, StringComparison.OrdinalIgnoreCase))
                    ?? records.FirstOrDefault(d => string.Equals(d.Parent, preferred, StringComparison.OrdinalIgnoreCase))
                    ?? records.FirstOrDefault();
                if (Selected == null) { Inspect(); }
            } catch (Exception error) {
                Inspect();
                Details.Text = error.Message;
            }
        }

        private async void Inspect() {
            int revision = ++Revision;
            Attach.Enabled = Detach.Enabled = Keep.Enabled = Merge.Enabled = Discard.Enabled = false;
            var disk = Selected;
            if (disk == null) {
                Details.Text = "Select New temporary disk to attach a writable child of a detached local VHD or VHDX. "
                    + "The parent stays read-only. Return here after detaching to keep, merge or discard your changes.";
                return;
            }
            string summary = $"Parent    {disk.Parent}\r\nChild       {disk.Child}\r\n\r\n";
            if (!disk.Ready) {
                Details.Text = summary + "Creation was interrupted. Never mount a partial image. Keep files removes only the tracking record.";
                Keep.Enabled = true;
                return;
            }
            Details.Text = summary + "Checking attachment…";
            try {
                var (details, location) = await Task.Run(() => {
                    using var guard = PathGuard.Open(disk.Child, directory: false, rejectHardLinks: true);
                    if (PathGuard.GetIdentity(disk.Child).Token != disk.ChildIdentity) { throw new IOException("The selected child was replaced."); }
                    var snapshot = VirtualDiskImage.GetDetails(disk.Child);
                    var device = snapshot.AttachedPath;
                    if (snapshot.Attached == true) {
                        try {
                            var paths = Volume.GetVolumesOnPhysicalDrive(device).SelectMany(v => Volume.GetAccessPaths(v.VolumeName));
                            device = string.Join(", ", paths.DefaultIfEmpty(device));
                        } catch (Exception error) when (FileWithOptionsCollection.IsImageError(error)) { } // Use the device path.
                    }
                    return (snapshot, device);
                });
                if (IsDisposed || revision != Revision) { return; }
                if (details.Attached == true) {
                    disk.ValidateIdentity(disk.ChildIdentity, details);
                    Details.Text = summary + "Attached at " + location + ". Save your work and close files before detaching.";
                    Detach.Enabled = true;
                } else {
                    disk.ValidateChild(disk.ChildIdentity, details);
                    Details.Text = summary + "Detached. Attach again, keep the child as a differencing disk, review a merge or discard changes.";
                    Attach.Enabled = Keep.Enabled = Merge.Enabled = Discard.Enabled = true;
                }
            } catch (Exception error) {
                if (IsDisposed || revision != Revision) { return; }
                Details.Text = summary + error.Message + "\r\nCheck the disk in VHD Studio. Keep files only removes the record.";
                Keep.Enabled = true;
            }
        }

        private void StartSession() {
            using var open = new OpenFileDialog {
                Filter = "Virtual disks (*.vhdx;*.vhd)|*.vhdx;*.vhd", Title = "Choose a detached parent disk",
                FileName = InitialPath ?? "", Multiselect = false,
            };
            if (open.ShowDialog(this) != DialogResult.OK) { return; }
            TemporaryDisk disk;
            try { disk = TemporaryDisk.Plan(open.FileName); }
            catch (Exception error) { Medo.MessageBox.ShowError(this, error.Message); return; }
            using var confirm = new PromptForm("Attach with temporary writes",
                $"Mark this parent read-only and create a writable differencing disk beside it?\n\nParent\n{disk.Parent}\n\nChild\n{disk.Child}"
                + "\n\nThe parent stays read-only after detach. Keep both files together. The child can grow as you write to it. "
                + "Return to Tools → Temporary writable disk to finish the session.");
            if (confirm.ShowDialog(this) != DialogResult.OK) { return; }
            string notices = null;
            using var wait = new ServiceWaitForm("Creating and attaching temporary disk", () => notices = disk.CreateAndAttach(),
                "Could not confirm attachment. Check the session and the parent's read-only setting before trying again. Do not mount incomplete files.\n\n" + disk.Child);
            if (wait.ShowDialog(this) == DialogResult.OK) { ShowNotices(notices); }
            Reload(disk.Child);
        }

        private void ShowNotices(string notices) {
            if (!string.IsNullOrEmpty(notices)) { Medo.MessageBox.ShowInformation(this, notices); }
        }

        private bool Change(string title, Action<TemporaryDisk> action) {
            var disk = Selected;
            if (disk == null) { return false; }
            using var wait = new ServiceWaitForm(title, () => action(disk), "Check the temporary disk before retrying.\n\n" + disk.Child);
            bool ok = wait.ShowDialog(this) == DialogResult.OK;
            Reload(disk.Child);
            return ok;
        }

        private void Finish(bool keep) {
            var disk = Selected;
            if (disk == null) { return; }
            var message = keep
                ? "Remove only this session record? All files and any active attachment remain. A differencing disk needs its original parent."
                : "Permanently delete this temporary disk and every change stored in it? This cannot be undone. Check that no other image depends on the child.";
            using var prompt = new PromptForm(keep ? "Keep files" : "Discard changes",
                message + $"\n\nChild\n{disk.Child}\n\nParent\n{disk.Parent}\n\nThe parent's read-only setting is unchanged.", destructive: !keep);
            if (!keep) { prompt.RequireTyping("DISCARD"); }
            if (prompt.ShowDialog(this) != DialogResult.OK) { return; }
            if (keep) { Change("Keeping files", d => d.Keep()); }
            else { Change("Discarding temporary disk", d => d.Discard()); }
        }

        private void ReviewMerge() {
            var disk = Selected;
            if (disk == null || !Change("Checking disk and parent", d => d.CheckForMerge())) { return; }
            using var prompt = new PromptForm("Review merge in Maintenance",
                $"Merge permanently changes the parent and invalidates other children.\n\nParent\n{disk.Parent}\n\nChild\n{disk.Child}\n\n"
                + "In Maintenance, include any other folders that could contain dependent disks. Select Merge now to review dependencies. "
                + "Only if safe, clear Read-only in the parent's Explorer properties and try again. "
                + "Maintenance will ask for confirmation. Leave the backup enabled. After a successful merge, use Keep files to remove the session record.");
            if (prompt.ShowDialog(this) != DialogResult.OK) { return; }
            try {
                disk.ReviewMerge(() => {
                    using var maintenance = new MaintenanceForm(disk.Child, "Merge") { VerifyMergeSelection = disk.VerifyMergeSelection };
                    maintenance.ShowDialog(this);
                });
            } catch (Exception error) { Medo.MessageBox.ShowError(this, error.Message); }
            Reload(disk.Child);
        }
    }
}
