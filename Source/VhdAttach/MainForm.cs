using Medo.Extensions;
using Medo.Localization.Croatia;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;
using VirtualHardDiskImage;
using VhdStudio.Vsux;

namespace VhdAttach {

    internal partial class MainForm : Form {

        private string VhdFileName;
        private Medo.Configuration.RecentFiles Recent;
        private static readonly NumberDeclination CylinderSuffix = new NumberDeclination("cylinder", "cylinders", "cylinders");
        private static readonly NumberDeclination HeadSuffix = new NumberDeclination("head", "heads", "heads");
        private static readonly NumberDeclination SectorSuffix = new NumberDeclination("sector", "sectors", "sectors");
        private static readonly ListViewGroup GroupFileSystem = new ListViewGroup("File system");
        private static readonly ListViewGroup GroupDetails = new ListViewGroup("Details");
        private static readonly ListViewGroup GroupInternals = new ListViewGroup("Internals");
        private static readonly ListViewGroup GroupInternalsDynamic = new ListViewGroup("Internals (dynamic disk)");

        public MainForm() {
            InitializeComponent();
            this.Font = SystemFonts.MessageBoxFont;
            Medo.Windows.Forms.TaskbarProgress.DefaultOwner = this;
            Medo.Windows.Forms.TaskbarProgress.DoNotThrowNotImplementedException = true;

            mnu.Renderer = new Helper.ToolStripBorderlessProfessionalRenderer();
            Helper.UpdateToolstripImages(null, mnu);

            using (var g = this.CreateGraphics()) {
                var scale = (Settings.ScaleFactor > 1) ? Settings.ScaleFactor : Math.Max(g.DpiX, g.DpiY) / 96.0;
                var newScale = ((int)Math.Floor(scale * 100) / 50 * 50) / 100.0;
                if (newScale > 1) {
                    var newWidth = (int)(mnu.ImageScalingSize.Width * newScale);
                    var newHeight = (int)(mnu.ImageScalingSize.Height * newScale);
                    mnu.ImageScalingSize = new Size(newWidth, newHeight);
                    mnu.AutoSize = false; //because sometime it is needed
                }
            }

            this.Recent = new Medo.Configuration.RecentFiles();

            this.Controls.Add(new Ui.Banner(Branding.ProductName, "Attach, maintain and partition VHD, VHDX, VSUX and ISO images") { Font = this.Font });
            this.AddStudioMenu();
            this.AddToolsMenu();
        }


        private ToolStripSplitButton mnuMaintenance;
        private ToolStripButton mnuDiskManager;
        private ToolStripMenuItem mnuProtectVsux;
        private ToolStripMenuItem mnuVsuxConvert;
        private ToolStripMenuItem mnuVsuxPortable;
        private ToolStripMenuItem mnuVsuxBackup;
        private ToolStripMenuItem mnuVsuxRepair;
        private ToolStripMenuItem mnuVsuxRecover;
        private readonly List<ToolStripItem> StandardMaintenanceItems = new List<ToolStripItem>();
        private bool VsuxMenuMode;
        private bool PendingVhdxLog;

        private void AddStudioMenu() {
            var size = mnu.ImageScalingSize.Width;
            this.mnuMaintenance = new ToolStripSplitButton("Maintenance", Ui.GetGlyph(Ui.Glyph.Wrench, size, Ui.AccentDark)) { Enabled = false, ToolTipText = "Compact, resize, convert, merge and repair (Alt+T)" };
            this.mnuMaintenance.ButtonClick += (s, e) => { if (VsuxOperations.IsVsuxPath(this.VhdFileName)) { this.OpenVsuxTools(); } else { this.OpenMaintenance(this.PendingVhdxLog ? "Repair" : "Compact"); } };
            foreach (var task in MaintenanceForm.TaskNames) {
                var taskName = task;
                this.mnuMaintenance.DropDownItems.Add(task == "Differencing" ? "Create differencing disk…" : (task == "Merge" ? "Merge into parent…" : task + "…"), null, (s, e) => this.OpenMaintenance(taskName)).Tag = task;
            }
            this.mnuMaintenance.DropDownItems.Add(new ToolStripSeparator());
            this.mnuProtectVsux = new ToolStripMenuItem("Protect as VSUX…", null, (s, e) => this.ProtectVsux()) { Enabled = false };
            this.mnuMaintenance.DropDownItems.Add(this.mnuProtectVsux);
            foreach (ToolStripItem item in this.mnuMaintenance.DropDownItems) { this.StandardMaintenanceItems.Add(item); }
            this.mnuVsuxConvert = new ToolStripMenuItem("Convert back to VHDX…", null, (s, e) => this.OpenVsuxTools("Convert")) { Available = false };
            this.mnuVsuxPortable = new ToolStripMenuItem("Make self-contained…", null, (s, e) => this.OpenVsuxTools("Portable")) { Available = false };
            this.mnuVsuxBackup = new ToolStripMenuItem("Export recovery file…", null, (s, e) => this.OpenVsuxTools("Backup")) { Available = false };
            this.mnuVsuxRepair = new ToolStripMenuItem("Repair original with metadata backup…", null, (s, e) => this.OpenVsuxTools("ReplayLog")) { Available = false };
            this.mnuVsuxRecover = new ToolStripMenuItem("Recover a VHDX copy…", null, (s, e) => this.OpenVsuxTools("Recover")) { Available = false };
            this.mnuMaintenance.DropDownItems.AddRange(new ToolStripItem[] { this.mnuVsuxConvert, this.mnuVsuxPortable, this.mnuVsuxBackup, this.mnuVsuxRepair, this.mnuVsuxRecover });
            this.mnuDiskManager = new ToolStripButton("Disk Manager", Ui.GetGlyph(Ui.Glyph.Disk, size, Ui.AccentDark), (s, e) => this.OpenDiskManager()) { ToolTipText = "DiskPart-style partition tools (Ctrl+D)" };
            var index = mnu.Items.IndexOf(mnuDrive) + 1;
            mnu.Items.Insert(index, new ToolStripSeparator());
            mnu.Items.Insert(index + 1, this.mnuMaintenance);
            mnu.Items.Insert(index + 2, this.mnuDiskManager);
            mnu.Items.Insert(index + 3, this.CreateSafetyMenu(size));
        }

        private void SetStudioMode(bool vsux, bool pendingLog = false) {
            this.mnuVsuxRepair.Available = vsux && pendingLog && !StrictSafety.Enabled;
            this.mnuVsuxRecover.Available = vsux && pendingLog;
            if (this.VsuxMenuMode == vsux && this.PendingVhdxLog == pendingLog) { return; }
            this.VsuxMenuMode = vsux;
            this.PendingVhdxLog = pendingLog;
            foreach (var item in this.StandardMaintenanceItems) { item.Available = !vsux && (!pendingLog || item.Tag is "Repair"); }
            this.mnuVsuxConvert.Available = this.mnuVsuxPortable.Available = this.mnuVsuxBackup.Available = vsux && !pendingLog;
            this.mnuMaintenance.Text = vsux ? "Soft protection" : "Maintenance";
            this.mnuMaintenance.ToolTipText = vsux && pendingLog ? "Review repair or recover a VHDX copy (Alt+T)"
                : vsux ? "Convert back to VHDX, make self-contained or export a recovery file"
                : pendingLog ? "Repair the pending VHDX log (Alt+T)" : "Compact, resize, convert, merge and repair (Alt+T)";
            this.mnuAttach.ToolTipText = pendingLog ? "Review recovery options before attaching read-only (F6)" : "Attach virtual disk (F6)";
        }

        private async void OpenVsuxTools(string initialAction = null) {
            if (!await ReadyForCommandAsync() || !this.mnuMaintenance.Enabled || !VsuxOperations.IsVsuxPath(this.VhdFileName)) { return; }
            using (var form = new VsuxToolsForm(this.VhdFileName, initialAction)) {
                form.ShowDialog(this);
                if (form.ResultFileName != null) { this.OpenFile(form.ResultFileName); return; }
            }
            this.UpdateData(this.VhdFileName);
        }

        /// <summary>
        /// Keeps every toolbar button visible: the window can never be narrower than the toolbar needs,
        /// so features do not silently disappear into the overflow chevron.
        /// </summary>
        private void EnsureToolbarFits() {
            var needed = mnu.Padding.Horizontal + this.Font.Height * 3; //slack for changing texts (drive letter, auto-mount state)
            foreach (ToolStripItem item in mnu.Items) {
                if (!item.Available) { continue; }
                needed += item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
            }
            var frame = this.Width - this.ClientSize.Width;
            var minimumWidth = needed + frame;
            var screen = Screen.FromControl(this).WorkingArea.Width;
            minimumWidth = Math.Min(minimumWidth, screen); //tiny screens: overflow remains as a last resort
            this.MinimumSize = new Size(minimumWidth, this.MinimumSize.Height);
            if (this.Width < minimumWidth) { this.Width = minimumWidth; }
            if (this.Right > Screen.FromControl(this).WorkingArea.Right) { this.Left = Math.Max(Screen.FromControl(this).WorkingArea.Left, Screen.FromControl(this).WorkingArea.Right - this.Width); }
        }

        /// <summary>
        /// Windows refuses virtual disk files that are compressed, encrypted or sparse (often inherited from the folder).
        /// Offers to fix the file in place; the content does not change. Returns true if the file was fixed.
        /// </summary>
        private bool OfferMakePlain(FileInfo file, string problem) {
            if (problem == null || VsuxOperations.IsVsuxPath(file.FullName) || StrictSafety.Enabled) { return false; }
            var question = string.Format("Windows cannot use \"{0}\" as a virtual disk because {1}.\n\nThis usually comes from a compressed or encrypted folder. VHD Studio can store the file normally (like 'compact /u'); its content does not change. Large files take a while.\n\nMake it usable now?", file.Name, problem);
            if (Medo.MessageBox.ShowQuestion(this, question, MessageBoxButtons.YesNo) != DialogResult.Yes) { return false; }
            using (var wait = new ServiceWaitForm("Making " + file.Name + " usable", () => PlainFile.MakePlain(file.FullName), "The file could not be made usable. It was not changed in a harmful way; its content is intact.")) {
                wait.StartPosition = FormStartPosition.CenterParent;
                if (wait.ShowDialog(this) != DialogResult.OK) { return false; }
            }
            AuditLog.Succeeded("Make usable as virtual disk", file.FullName, problem);
            return true;
        }

        private async void OpenMaintenance(string task) {
            if (!await ReadyForCommandAsync() || this.VhdFileName == null || !this.mnuMaintenance.Enabled) { return; }
            if ((this.PendingVhdxLog && task != "Repair") || (task == "Soft protection" && !this.mnuProtectVsux.Enabled)) { return; }
            if (VsuxOperations.IsVsuxPath(this.VhdFileName)) { return; }
            using (var form = new MaintenanceForm(this.VhdFileName, task)) {
                form.ShowDialog(this);
                if (form.ProtectedFileName != null) {
                    this.OpenFile(form.ProtectedFileName);
                    return;
                }
            }
            UpdateData(this.VhdFileName);
        }

        private void ProtectVsux() {
            this.OpenMaintenance("Soft protection");
        }

        private string GetSelectedAttachedPath() =>
            this.CurrentImage is { Error: null, PendingLog: false } image ? image.Device : null;

        private int? GetSelectedDiskNumber() {
            try {
                var attachedPath = this.GetSelectedAttachedPath(); //\\.\PhysicalDriveN
                if (attachedPath != null && attachedPath.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(attachedPath.Substring(17), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) { return number; }
            } catch (Exception) { }
            return null;
        }

        private async void OpenDiskManager() {
            if (!this.mnuDiskManager.Enabled) { return; }
            int? target = null;
            if (this.VhdFileName != null) {
                // A drive number may have been reassigned since the last menu refresh.
                this.PollImage();
                if (!await ReadyForCommandAsync() || !this.mnuDiskManager.Enabled) { return; }
                target = this.GetSelectedDiskNumber();
                if (target == null) { return; }
            }
            using (var form = new Storage.DiskManagerForm(target, this.VhdFileName)) {
                form.ShowDialog(this);
            }
            if (this.VhdFileName != null) { UpdateData(this.VhdFileName); }
        }


        private bool SuppressMenuKey = false;

        protected override bool ProcessDialogKey(Keys keyData) {
            if (((keyData & Keys.Alt) == Keys.Alt) && (keyData != (Keys.Alt | Keys.Menu))) { this.SuppressMenuKey = true; }

            switch (keyData) {

                case Keys.F10:
                    ToggleMenu();
                    return true;

                case Keys.Control | Keys.N:
                case Keys.Alt | Keys.N:
                    mnuNew.PerformClick();
                    return true;

                case Keys.Control | Keys.O:
                    mnuOpen.PerformButtonClick();
                    return true;

                case Keys.Alt | Keys.O:
                    mnuOpen.ShowDropDown();
                    return true;

                case Keys.F6:
                    mnuAttach.PerformButtonClick();
                    return true;

                case Keys.Alt | Keys.A:
                    if (mnuAttach.Enabled) {
                        mnuAttach.ShowDropDown();
                    }
                    return true;

                case Keys.Alt | Keys.D:
                    mnuDetach.PerformClick();
                    return true;

                case Keys.Alt | Keys.M:
                    if (mnuAutomount.Enabled) { mnuAutomount.ShowDropDown(); }
                    return true;

                case Keys.Alt | Keys.L:
                    if (mnuDrive.Enabled) { mnuDrive.ShowDropDown(); }
                    return true;

                case Keys.F1:
                    mnuApp.ShowDropDown();
                    mnuAppAbout.Select();
                    return true;


                case Keys.F5:
                    mnuRefresh.PerformClick();
                    return true;

                case Keys.Alt | Keys.T:
                    if (this.mnuMaintenance.Enabled) { this.mnuMaintenance.ShowDropDown(); }
                    return true;

                case Keys.Control | Keys.D:
                    this.mnuDiskManager.PerformClick();
                    return true;


                case Keys.Control | Keys.C:
                    mnxListCopy.PerformClick();
                    return true;

                case Keys.Control | Keys.A:
                    mnxListSelectAll.PerformClick();
                    return true;

            }

            return base.ProcessDialogKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            if (e.KeyData == Keys.Menu) {
                if (this.SuppressMenuKey) { this.SuppressMenuKey = false; return; }
                ToggleMenu();
                e.Handled = true;
                e.SuppressKeyPress = true;
            } else {
                base.OnKeyDown(e);
            }
        }

        protected override void OnKeyUp(KeyEventArgs e) {
            if (e.KeyData == Keys.Menu) {
                if (this.SuppressMenuKey) { this.SuppressMenuKey = false; return; }
                ToggleMenu();
                e.Handled = true;
                e.SuppressKeyPress = true;
            } else {
                base.OnKeyUp(e);
            }
        }


        private void Form_Load(object sender, EventArgs e) {
            Medo.Windows.Forms.State.Load(this, list);
            this.EnsureToolbarFits(); //after restoring the saved size, which may predate the newer toolbar buttons
            OpenFromCommandLineArgs();
            UpdateRecent();

            CheckErrors();

            Form_Resize(null, null);
        }

        private void Form_FormClosing(object sender, FormClosingEventArgs e) {
            Medo.Windows.Forms.State.Save(this, list);
            this.Recent.Save();
            bwCheckForUpgrade.CancelAsync();
        }

        private void Form_Resize(object sender, EventArgs e) {
            using (var listGraphics = list.CreateGraphics()) {
                var x = listGraphics.MeasureString("XxWwAaZz ��QqXxWw", list.Font).ToSize();
                list.Columns[0].Width = x.Width;
            }
            list.Columns[1].Width = list.ClientSize.Width - list.Columns[0].Width - SystemInformation.VerticalScrollBarWidth;
        }

        private void Form_Shown(object sender, EventArgs e) {
            this.QueueSessionCheck();
            var version = Assembly.GetExecutingAssembly().GetName().Version; //don't auto-check for development builds
            if ((version.Major != 0) || (version.Minor != 0)) { bwCheckForUpgrade.RunWorkerAsync(); }
        }


        private int SelectionVersion;
        private ImageInspection CurrentImage;
        internal Task RefreshTask { get; private set; } = Task.CompletedTask;
        internal Func<string, ImageInspection, ImageInspection> InspectImage { get; set; } = ImageInspection.Read;
        private int? WaitingVersion;

        // No inspection handle may still be open while an operation requests exclusive
        // access. Await only the current selection, and abandon the click on a switch.
        private async Task<bool> ReadyForCommandAsync() {
            var version = this.SelectionVersion;
            if (this.WaitingVersion == version) { return false; }
            this.WaitingVersion = version;
            try { await this.RefreshTask; }
            finally { if (this.WaitingVersion == version) { this.WaitingVersion = null; } }
            return !this.IsDisposed && !this.Disposing && this.Enabled && this.OwnedForms.Length == 0 && this.SelectionVersion == version;
        }

        private void UpdateData(string path) {
            // Invalidate delayed results even when the same path was selected again.
            var version = ++this.SelectionVersion;
            this.CurrentImage = null;
            this.mnuDiskManager.Enabled = path == null;
            this.SetStudioMode(VsuxOperations.IsVsuxPath(path));
            mnuRefresh.Enabled = mnuAttach.Enabled = mnuDetach.Enabled = mnuAutomount.Enabled = false;
            this.mnuMaintenance.Enabled = this.mnuProtectVsux.Enabled = false;
            this.mnuVsuxConvert.Enabled = this.mnuVsuxPortable.Enabled = this.mnuVsuxBackup.Enabled = false;
            this.UpdateDriveMenu(null, []);
            this.UpdateAutoMountMenu(null, null);
            list.Items.Clear();
            list.Groups.Clear();
            if (path == null) {
                this.Text = Medo.Reflection.EntryAssembly.Title;
                this.RefreshTask = Task.CompletedTask;
                return;
            }
            this.Text = GetFileTitle(path) + " - " + Medo.Reflection.EntryAssembly.Title;
            list.Items.Add(new ListViewItem(new[] { "Status", "Checking image…" }));
            this.RefreshTask = this.RefreshImageAsync(path, version, null);
        }

        private async Task RefreshImageAsync(string path, int version, ImageInspection previous) {
            var inspect = this.InspectImage;
            ImageInspection image;
            try { image = await Task.Run(() => inspect(path, previous)); }
            catch (Exception error) { image = new ImageInspection(path) { Error = error }; }
            if (this.IsDisposed || this.Disposing || version != this.SelectionVersion || path != this.VhdFileName) { return; }
            if (previous != null && (!this.Enabled || this.OwnedForms.Length != 0)) { return; }
            this.CurrentImage = image;
            this.mnuDiskManager.Enabled = !image.IsIso && this.GetSelectedDiskNumber() != null;
            this.SetStudioMode(image.IsVsux, image.PendingLog);
            mnuRefresh.Enabled = true;
            var known = image.Error == null;
            var info = image.Vsux;
            var hasPassword = info?.HasEmbeddedPassword == true || image.Companion;
            mnuDetach.Text = image.IsVsux ? "Detach && lock" : "Detach";
            mnuDetach.ToolTipText = image.IsVsux ? "Safely detach, then lock the VSUX drive" : "Detach virtual disk";
            mnuAttach.Enabled = known && (image.PendingLog
                ? image.IsVsux || path.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)
                : image.Device == null && (!image.IsVsux || hasPassword));
            mnuDetach.Enabled = known && !image.PendingLog && (image.IsVsux
                ? info?.IsLocked == false && hasPassword : image.Device != null);
            this.mnuMaintenance.Enabled = known && !image.IsIso;
            this.mnuProtectVsux.Enabled = mnuAttach.Enabled && !image.PendingLog && path.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase);
            this.mnuVsuxConvert.Enabled = info?.IsAttached == false && hasPassword && known;
            this.mnuVsuxPortable.Enabled = this.mnuVsuxConvert.Enabled && !info.HasEmbeddedPassword;
            this.mnuVsuxBackup.Enabled = info?.IsAttached == false && known;
            if (!mnuAutomount.DropDownButtonPressed || !known) { this.UpdateAutoMountMenu(image.Startup, image.StartupProblem); }
            if (!image.SameDisplay(previous)) {
                if (mnuDrive.DropDownButtonPressed) { mnuDrive.HideDropDown(); }
                this.UpdateDriveMenu(known ? image.Device : null, image.Volumes);
                this.ShowImageDetails(image);
                this.EnsureToolbarFits();
            }
        }

        private void ShowImageDetails(ImageInspection image) {
            var items = new List<ListViewItem>();
            void Add(string name, string value, ListViewGroup group, bool warning = false) {
                items.Add(new ListViewItem(new[] { name, value }) { Group = group, ForeColor = warning ? Ui.Danger : SystemColors.WindowText });
            }
            var file = new FileInfo(image.FileName);
            Add("File path", file.DirectoryName, GroupFileSystem);
            Add("File name", file.Name, GroupFileSystem);
            if (image.FileSize is long size) { Add("File size", FormatBytes(size), GroupFileSystem); }
            if (image.AvailableSpace is long available) { Add("Free space on " + file.Directory.Root.Name, FormatBytes(available), GroupFileSystem); }
            if (image.IsVsux) {
                Add("Format", "VSUX (VHDX mount lock)", GroupDetails);
                Add("Data encryption", "None — disk data is unencrypted", GroupDetails);
            }
            if (image.Error != null) {
                Add("Status", "Attachment unknown — " + image.Error.Message, GroupDetails, true);
                Add("Next step", "Check the image and its connection, then refresh (F5).", GroupDetails);
                if (image.IsVsux && image.Error is not VsuxImageInUseException) {
                    Add("Recovery", "Use VsuRecover.exe for a damaged signature or missing password metadata.", GroupDetails);
                }
            } else if (image.PendingLog) {
                Add("Status", "Pending VHDX log", GroupDetails, true);
                if (mnuAttach.Enabled) {
                    Add("Recovery", image.FileName.StartsWith(@"\\", StringComparison.Ordinal)
                        ? "Copy recovery requires a local image."
                        : StrictSafety.Enabled ? "Use Attach to review recovery to a verified VHDX copy."
                        : "Use Attach to review recovery to a verified copy or repair with a metadata backup.", GroupDetails);
                }
                if (!image.IsVsux) {
                    Add("Maintenance", "Choose Repair → Replay log for the full backup option.", GroupDetails);
                    Add("Auto-mount", "Startup skips this image while its log is pending.", GroupDetails);
                }
            } else {
                if (image.Device != null) {
                    Add("Attached device", image.Device, GroupFileSystem);
                    var letters = image.Volumes.Where(v => v.Letter != null).Select(v => v.Letter).ToArray();
                    if (image.VolumesUnavailable || image.IsVsux || letters.Length == 0) {
                        var access = image.VolumesUnavailable || image.Volumes.Length == 0
                            ? "Windows did not report any volumes"
                            : letters.Length > 0 ? string.Join(", ", letters) : "No drive letter reported";
                        if (letters.Length == 0 && this.mnuDiskManager.Enabled) { access += " — check in Disk Manager"; }
                        Add("Drive access", access, GroupFileSystem);
                    } else {
                        for (int i = 0; i < letters.Length; i++) { Add(i == 0 ? "Attached path" : "", letters[i], GroupFileSystem); }
                    }
                }
                if (image.Vsux is { } info) {
                    Add("Status", info.IsLocked ? "Locked" : info.IsAttached ? "Attached (unlocked)" : "Unlocked and detached", GroupDetails);
                    Add("File size", Ui.FormatSize(info.Length), GroupFileSystem);
                    Add("Identifier", info.DiskId.ToString(), GroupDetails);
                    Add("Password information", info.HasEmbeddedPassword ? "Stored inside this file" : image.Companion ? "Earlier format — use Soft protection → Make self-contained" : "Original recovery file missing — use standalone recovery", GroupDetails);
                    if (!info.IsLocked) { Add("Lock", "Use Detach & lock to restore the mount lock", GroupDetails); }
                } else {
                    Add("Status", image.Device == null ? "Detached" : "Attached", GroupDetails);
                    if (image.Details is { } details) {
                        if (details.VirtualSize is long virtualSize) { Add("Virtual size", FormatBytes(virtualSize), GroupDetails); }
                        if (details.PhysicalSize is long physical && physical != image.FileSize) { Add("Physical size", FormatBytes(physical), GroupDetails); }
                        if (details.BlockSize is > 0) { Add("Block size", FormatBytes(details.BlockSize.Value), GroupDetails); }
                        if (details.LogicalSectorSize is int sector) { Add("Sector size", FormatBytes(sector), GroupDetails); }
                        if (details.Identifier is Guid identifier) { Add("Identifier", identifier.ToString(), GroupDetails); }
                        if (details.Kind != VirtualDiskKind.Unknown) { Add("Disk type", details.Kind.ToString(), GroupDetails); }
                        if (details.FragmentationPercentage is int fragmentation) { Add("Fragmentation", fragmentation + " %", GroupDetails); }
                        if (details.SmallestSafeVirtualSize is long minimum) { Add("Smallest safe size", Ui.FormatSize(minimum), GroupDetails); }
                        if (details.PhysicalSectorSize is int physicalSector) { Add("Physical sector size", physicalSector + " bytes", GroupDetails); }
                        for (int i = 0; i < details.ParentLocations.Count; i++) {
                            Add(i == 0 ? "Parent" : "", details.ParentLocations[i], GroupDetails, details.ParentResolved == false);
                        }
                        if (details.ParentResolved == false) { Add("", "Parent not found - use Maintenance → Repair → Fix parent path", GroupDetails, true); }
                    }
                    if (image.DeviceId is int id) {
                        Add("Device ID", id switch { 1 => "ISO", 2 => "VHD", 3 => "VHDX", _ => $"Unknown ({id})" }, GroupDetails);
                        Add("Vendor ID", image.Vendor == new Guid("EC984AEC-A0F9-47e9-901F-71415A66345B") ? "Microsoft" : $"Unknown ({image.Vendor})", GroupDetails);
                    }
                    if (image.Subtype is int subtype) { Add("Provider subtype", $"{subtype} (0x{subtype:x8})", GroupDetails); }
                    if (image.Footer != null) { AddVhdInternals(image.Footer, image.Header, items); }
                }
            }
            list.BeginUpdate();
            list.Items.Clear();
            list.Groups.Clear();
            list.Groups.Add(GroupFileSystem);
            list.Groups.Add(GroupDetails);
            list.Groups.Add(GroupInternals);
            list.Groups.Add(GroupInternalsDynamic);
            list.Items.AddRange(items.ToArray());
            list.EndUpdate();
        }

        private static string FormatBytes(long bytes) => string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)",
            BinaryPrefixExtensions.ToBinaryPrefixString(bytes, "B", "0"), bytes);

        private static void AddVhdInternals(HardDiskFooter footer, DynamicDiskHeader header, List<ListViewItem> items) {
            if (footer.Cookie != "conectix") {
                items.Add(new ListViewItem(new string[] { "Cookie", footer.Cookie }) { Group = GroupInternals });
            }

            items.Add(new ListViewItem(new string[] { "Creation time stamp", string.Format(CultureInfo.CurrentCulture, "{0}", footer.TimeStamp.ToLocalTime()) }) { Group = GroupInternals });

            var creatorApplicationText = string.Format(CultureInfo.InvariantCulture, "Unknown (0x{0:x4})", (int)footer.CreatorApplication);
            switch (footer.CreatorApplication) {
                case VhdCreatorApplication.JosipMedvedVhdAttach: creatorApplicationText = "VHD Attach / VHD Studio"; break;
                case VhdCreatorApplication.MicrosoftSysinternalsDisk2Vhd: creatorApplicationText = "Microsoft Sysinternals Disk2vhd"; break;
                case VhdCreatorApplication.MicrosoftVirtualPC: creatorApplicationText = "Microsoft Virtual PC"; break;
                case VhdCreatorApplication.MicrosoftVirtualServer: creatorApplicationText = "Microsoft Virtual Server"; break;
                case VhdCreatorApplication.MicrosoftWindows: creatorApplicationText = "Microsoft Windows"; break;
                case VhdCreatorApplication.OracleVirtualBox: creatorApplicationText = "Oracle VirtualBox"; break;
            }
            items.Add(new ListViewItem(new string[] { "Creator application", string.Format(CultureInfo.InvariantCulture, "{0} {1}.{2}", creatorApplicationText, footer.CreatorVersion.Major, footer.CreatorVersion.Minor) }) { Group = GroupInternals });

            var creatorHostOsText = string.Format(CultureInfo.InvariantCulture, "Unknown (0x{0:x4})", (int)footer.CreatorHostOs);
            switch (footer.CreatorHostOs) {
                case VhdCreatorHostOs.Windows: creatorHostOsText = "Windows"; break;
                case VhdCreatorHostOs.Macintosh: creatorHostOsText = "Macintosh"; break;
            }
            items.Add(new ListViewItem(new string[] { "Creator host OS", creatorHostOsText }) { Group = GroupInternals });

            items.Add(new ListViewItem(new string[] { "Disk geometry", string.Format(CultureInfo.CurrentCulture, "{0}, {1}, {2}", CylinderSuffix.GetText(footer.DiskGeometryCylinders), HeadSuffix.GetText(footer.DiskGeometryHeads), SectorSuffix.GetText(footer.DiskGeometrySectors)) }) { Group = GroupInternals });

            var diskTypeText = string.Format(CultureInfo.CurrentCulture, "Unknown ({0}: 0x{0:x4})", (int)footer.DiskType);
            switch ((int)footer.DiskType) {
                case 0: diskTypeText = "None"; break;
                case 1: diskTypeText = "Reserved (deprecated: 0x0001)"; break;
                case 2: diskTypeText = "Fixed hard disk"; break;
                case 3: diskTypeText = "Dynamic hard disk"; break;
                case 4: diskTypeText = "Differencing hard disk"; break;
                case 5: diskTypeText = "Reserved (deprecated: 0x0005)"; break;
                case 6: diskTypeText = "Reserved (deprecated: 0x0006)"; break;
            }
            items.Add(new ListViewItem(new string[] { "Disk type", diskTypeText }) { Group = GroupInternals });

            if (header != null) {
                if (header.Cookie != "cxsparse") {
                    items.Add(new ListViewItem(new string[] { "Cookie", header.Cookie }) { Group = GroupInternalsDynamic });
                }

                if (header.DataOffset != ulong.MaxValue) {
                    items.Add(new ListViewItem(new string[] { "Data offset", header.DataOffset.ToString("#,##0") }) { Group = GroupInternalsDynamic });
                }

                items.Add(new ListViewItem(new string[] { "Max table entries", header.MaxTableEntries.ToString("#,##0") }) { Group = GroupInternalsDynamic });

                items.Add(new ListViewItem(new string[] { "Block size", string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(header.BlockSize, "B", "0"), header.BlockSize) }) { Group = GroupInternalsDynamic });

            }
        }

        private void UpdateRecent() {
            mnuOpen.DropDownItems.Clear();
            var paths = new List<string>();
            foreach (var iRecentFile in this.Recent.Items) {
                var item2 = new ToolStripMenuItem(iRecentFile.Title);
                item2.Tag = iRecentFile;
                item2.Click += new EventHandler(recentItem_Click);
                mnuOpen.DropDownItems.Add(item2);
                paths.Add(iRecentFile.FileName.ToUpperInvariant());
            }
            foreach (var fwo in ServiceSettings.ReadAutoAttachSettings().Entries) {
                Medo.Configuration.RecentFile iRecentFile;
                iRecentFile = Medo.Configuration.RecentFile.GetRecentFile(fwo.FileName);
                if (iRecentFile != null) {
                    if (paths.Contains(iRecentFile.FileName.ToUpperInvariant()) == false) {
                        var item2 = new ToolStripMenuItem(iRecentFile.Title);
                        item2.Tag = iRecentFile;
                        item2.Click += new EventHandler(recentItem_Click);
                        mnuOpen.DropDownItems.Add(item2);
                    }
                }
            }
        }

        void recentItem_Click(object sender, EventArgs e) {
            var item = (ToolStripMenuItem)sender;
            var recentItem = (Medo.Configuration.RecentFile)item.Tag;
            this.OpenFile(recentItem.FileName, removeRecent: true);
        }


        #region Menu

        private void mnuFile_Click(object sender, EventArgs e) {
            using (var frm = new NewDiskForm()) {
                if (frm.ShowDialog(this) == DialogResult.OK) {
                    AllowSetForegroundWindowToExplorer();
                    var fileName = frm.FileName;
                    if (VsuxOperations.IsVsuxPath(fileName)) {
                        this.OpenFile(fileName);
                        Medo.MessageBox.ShowInformation(this, frm.CreateSinglePartition
                            ? "The new VSUX drive has one formatted NTFS partition and is locked. Click Attach and enter its password to use it as a drive.\n\nPassword information is stored inside this file."
                            : "The new VSUX drive is locked and blank. Click Attach and enter its password, then use Disk Manager to initialize and format the new disk.\n\nPassword information is stored inside this file.");
                        return;
                    }
                    // The modal dialog pumps earlier OpenFile continuations. Invalidate those
                    // before showing it, and wait until attach finishes before reading this file.
                    this.BeginOpen(fileName);
                    try {
                        Recent.Push(fileName);
                        UpdateRecent();
                        using (var form = new AttachForm(new FileInfo(fileName), false, false)) {
                            form.StartPosition = FormStartPosition.CenterParent;
                            form.ShowDialog(this);
                        }
                    } catch (Exception ex) {
                        var exFile = new FileInfo(fileName);
                        Medo.MessageBox.ShowError(this, string.Format("Cannot open \"{0}\".\n\n{1}", exFile.Name, ex.Message));
                    } finally {
                        this.VhdFileName = fileName;
                        UpdateData(fileName);
                    }
                }
            }
        }

        private void mnuOpen_Click(object sender, EventArgs e) {
            using (var dialog = new OpenFileDialog()) {
                dialog.AddExtension = true;
                dialog.CheckFileExists = true;
                dialog.CheckPathExists = true;
                dialog.DefaultExt = "vhd";
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) >= 6000002) { //show if equal to or higher than Windows 8
                    dialog.Filter = "Supported files (*.vhd; *.vhdx; *.vsux; *.iso)|*.vhd;*.vhdx;*.vsux;*.iso|Virtual disk files (*.vhd; *.vhdx; *.vsux)|*.vhd;*.vhdx;*.vsux|VSUX drives (*.vsux)|*.vsux|ISO image files (*.iso)|*.iso|All files (*.*)|*.*";
                } else {
                    dialog.Filter = "Virtual disk files (*.vhd)|*.vhd|All files (*.*)|*.*";
                }
                dialog.Multiselect = false;
                dialog.ShowReadOnly = false;
                if (dialog.ShowDialog(this) == DialogResult.OK) {
                    this.OpenFile(dialog.FileName);
                }
            }
        }

        private void BeginOpen(string path) {
            this.VhdFileName = null;
            UpdateData(null);
            this.mnuDiskManager.Enabled = false;
            list.Items.Add(new ListViewItem(new[] { "Opening", path }));
        }

        private async void OpenFile(string fileName, bool removeRecent = false) {
            var file = new FileInfo(fileName);
            var previous = this.VhdFileName;
            this.BeginOpen(file.FullName);
            var version = this.SelectionVersion;
            try {
                var isIntegrityStream = await Task.Run(() => {
                    if (!file.Exists) { throw new IOException("File not found."); }
                    return !StrictSafety.Enabled && !VsuxOperations.IsVsuxPath(file.FullName) && ReFS.HasIntegrityStream(file) && !VhdxHeader.NeedsLogReplay(file.FullName);
                });
                if (this.IsDisposed || this.Disposing || version != this.SelectionVersion) { return; }
                if (isIntegrityStream && Medo.MessageBox.ShowWarning(this, string.Format("Integrity stream is enabled for \"{0}\".\n\nVirtual disk does not support ReFS integrity streams.\n\nDo you wish to remove integrity stream?", file.Name), MessageBoxButtons.YesNo) == DialogResult.Yes) {
                    using (var frm = new RemoveIntegrityStreamForm(file)) {
                        frm.ShowDialog(this);
                    }
                }


                var selection = this.SelectImage(file);
                version = this.SelectionVersion;
                await selection;
            } catch (Exception ex) {
                if (this.IsDisposed || this.Disposing || version != this.SelectionVersion) { return; }
                if (this.Enabled && this.CurrentImage is { PlainFileProblem: { } problem } && this.OfferMakePlain(file, problem)) {
                    this.OpenFile(fileName, removeRecent);
                    return;
                }
                if (this.VhdFileName == null) {
                    this.VhdFileName = previous;
                    UpdateData(previous);
                }
                if (removeRecent) {
                    if (Medo.MessageBox.ShowError(this, string.Format("Cannot open \"{0}\".\n\n{1}\n\nDo you wish to remove it from list?", file.Name, ex.Message), MessageBoxButtons.YesNo) == DialogResult.Yes) {
                        Recent.Remove(fileName);
                        UpdateRecent();
                    }
                } else {
                    Medo.MessageBox.ShowError(this, string.Format("Cannot open \"{0}\".\n\n{1}", file.Name, ex.Message));
                }
            }
        }

        private async Task<bool> SelectImage(FileInfo file) {
            this.VhdFileName = file.FullName;
            UpdateData(this.VhdFileName);
            var version = this.SelectionVersion;
            await this.RefreshTask;
            if (this.IsDisposed || this.Disposing || version != this.SelectionVersion) { return false; }
            if (this.CurrentImage?.Error is { } error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error); }
            Recent.Push(file.FullName);
            UpdateRecent();
            return true;
        }


        private void mnuRefresh_Click(object sender, EventArgs e) {
            UpdateData(this.VhdFileName);
            CheckErrors();
        }

        private void mnuAttach_ButtonClick(object sender, EventArgs e) => AttachSelected(this.PendingVhdxLog);
        private void mnuAttachReadOnly_Click(object sender, EventArgs e) => AttachSelected(true);

        private async void AttachSelected(bool readOnly) {
            if (!await ReadyForCommandAsync() || this.VhdFileName == null || !mnuAttach.Enabled) { return; }
            using (var form = new AttachForm(new FileInfo(this.VhdFileName), readOnly || this.PendingVhdxLog, false)) {
                form.StartPosition = FormStartPosition.CenterParent;
                form.ShowDialog(this);
                if (form.RecoveredFileName != null) { this.OpenFile(form.RecoveredFileName); }
                else { UpdateData(this.VhdFileName); }
            }
            AllowSetForegroundWindowToExplorer();
        }

        private async void mnuDetach_Click(object sender, EventArgs e) {
            if (!await ReadyForCommandAsync() || this.VhdFileName == null || !mnuDetach.Enabled) { return; }

            using (var form = new DetachForm(new FileInfo[] { new FileInfo(this.VhdFileName) })) {
                form.StartPosition = FormStartPosition.CenterParent;
                form.ShowDialog(this);
            }
            UpdateData(this.VhdFileName);
        }


        private void mnuAutomount_DropDownOpening(object sender, EventArgs e) {
            this.UpdateAutoMountMenu(this.CurrentImage?.Startup, this.CurrentImage?.StartupProblem);
        }

        private void UpdateAutoMountMenu(FileWithOptions entry, string problem) {
            mnuAutomount.ToolTipText = null;
            if (this.CurrentImage == null || this.CurrentImage.Error != null || this.CurrentImage.IsVsux) {
                mnuAutomount.Tag = null;
                mnuAutomount.Text = "Auto-mount";
                mnuAutomount.Image = mnuAutomountDisable.Image;
                mnuAutomount.Enabled = mnuAutomountNormal.Enabled = mnuAutomountReadonly.Enabled = mnuAutomountDisable.Enabled = false;
                return;
            }
            if (entry == null && problem != null) {
                mnuAutomount.Tag = null;
                mnuAutomount.Text = "Auto-mount unavailable";
                mnuAutomount.ToolTipText = problem;
                mnuAutomount.Image = mnuAutomountDisable.Image;
                mnuAutomount.Enabled = mnuAutomountNormal.Enabled = mnuAutomountReadonly.Enabled = mnuAutomountDisable.Enabled = false;
                return;
            }
            mnuAutomount.Enabled = true;

            var configured = entry != null;
            var iso = this.VhdFileName?.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) == true;
            var canChange = this.VhdFileName != null && !this.PendingVhdxLog && problem == null;
            mnuAutomountNormal.Enabled = canChange && !iso && entry?.ReadOnly != false;
            mnuAutomountReadonly.Enabled = canChange && (!configured || (!iso && !entry.ReadOnly));
            mnuAutomountDisable.Enabled = configured;

            if (this.PendingVhdxLog) {
                mnuAutomount.Enabled = configured;
                mnuAutomount.Tag = configured ? true : null;
                mnuAutomount.Text = configured ? "Disable auto-mount" : "Auto-mount";
                mnuAutomount.Image = mnuAutomountDisable.Image;
            } else if (problem != null) {
                mnuAutomount.Tag = entry;
                mnuAutomount.Text = "Check auto-mount";
                mnuAutomount.ToolTipText = problem + " Click to review it in Options.";
                mnuAutomount.Image = mnuAutomountDisable.Image;
            } else if (configured) {
                mnuAutomount.Tag = true;
                mnuAutomount.Text = "Auto-mounted";
                mnuAutomount.Image = iso || entry.ReadOnly ? mnuAutomountReadonly.Image : mnuAutomountNormal.Image;
            } else {
                mnuAutomount.Tag = false;
                mnuAutomount.Text = "Not auto-mounted";
                mnuAutomount.Image = mnuAutomountDisable.Image;
            }
        }

        private void mnuAutomount_ButtonClick(object sender, EventArgs e) {
            var action = ((ToolStripDropDownItem)sender).Tag;
            if (action is FileWithOptions entry) {
                ShowOptions(entry.FileName);
            } else if (action is bool isMounted) {
                if (isMounted) {
                    mnuAutomountDisable_Click(null, null);
                } else {
                    mnuAutomountNormal_Click(null, null);
                }
            }
        }

        private void mnuAutomountNormal_Click(object sender, EventArgs e) => SetAutoMountMode(readOnly: false);

        private void mnuAutomountReadonly_Click(object sender, EventArgs e) => SetAutoMountMode(readOnly: true);

        private void SetAutoMountMode(bool readOnly) {
            if (this.VhdFileName == null || this.PendingVhdxLog || VsuxOperations.IsVsuxPath(this.VhdFileName)) { return; }
            try {
                var list = new FileWithOptionsCollection(ServiceSettings.AutoAttachVhdList);
                list.SetReadOnly(this.VhdFileName, readOnly);
                SaveAutomountSettings(list);
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                Medo.MessageBox.ShowError(this, "Could not update auto-mount. Review this image in Options.\n\n" + ex.Message);
            }
            UpdateData(this.VhdFileName);
        }

        private void mnuAutomountDisable_Click(object sender, EventArgs e) {
            try {
                var list = new FileWithOptionsCollection(ServiceSettings.AutoAttachVhdList);
                list.Remove(this.VhdFileName);
                SaveAutomountSettings(list);
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                Medo.MessageBox.ShowError(this, "Could not disable auto-mount.\n\n" + ex.Message);
            }
            UpdateData(this.VhdFileName);
        }

        private void SaveAutomountSettings(IEnumerable<FileWithOptions> files) {
            try {
                this.Cursor = Cursors.WaitCursor;

                var vhds = new List<string>();
                foreach (FileWithOptions file in files) {
                    vhds.Add(file.ToString());
                }
                var resAA = PipeClient.WriteAutoAttachSettings(vhds.ToArray());
                if (resAA.IsError) {
                    Medo.MessageBox.ShowError(this, resAA.Message);
                }
            } catch (IOException ex) {
                Messages.ShowServiceIOException(this, ex);
            } finally {
                this.Cursor = Cursors.Default;
            }
        }


        private void mnuDrive_DropDownOpening(object sender, EventArgs e) {
            if (this.CurrentImage is { Error: null } image) { this.UpdateDriveMenu(image.Device, image.Volumes); }
        }

        private void UpdateDriveMenu(string attachedDevice, (Volume Volume, string Letter)[] volumes) {
            mnuDrive.Tag = null;
            mnuDrive.Text = "Drive";
            mnuDrive.DropDownItems.Clear();
            if (attachedDevice != null) {
                foreach (var (volume, letter) in volumes) {
                    if (letter == null) { continue; }
                    mnuDrive.DropDownItems.Add(new ToolStripMenuItem("Open " + letter, null, mnuDriveOpen_Click) { Tag = volume });
                    if (mnuDrive.Tag == null) {
                        mnuDrive.Tag = volume;
                        mnuDrive.Text = letter;
                    }
                }
                if (mnuDrive.DropDownItems.Count > 0) { mnuDrive.DropDownItems.Add(new ToolStripSeparator()); }
                foreach (var (volume, letter) in volumes) {
                    mnuDrive.Tag ??= volume;
                    var label = letter == null ? "Add drive letter" : "Change drive letter " + letter[..2];
                    mnuDrive.DropDownItems.Add(new ToolStripMenuItem(label, null, mnuDriveLetter_Click) { Tag = volume });
                }
                if (VsuxOperations.IsVsuxPath(this.VhdFileName)) {
                    if (mnuDrive.DropDownItems.Count > 0) { mnuDrive.DropDownItems.Add(new ToolStripSeparator()); }
                    mnuDrive.DropDownItems.Add("Disk Manager…", null, (s, args) => this.OpenDiskManager());
                }
            }
            mnuDrive.Enabled = mnuDrive.DropDownItems.Count > 0;
        }

        private void mnuDrive_ButtonClick(object sender, EventArgs e) {
            var volume = ((ToolStripDropDownItem)sender).Tag as Volume;
            if (volume != null) {
                if (this.CurrentImage.Volumes.Any(v => v.Volume.VolumeName == volume.VolumeName && v.Letter != null)) {
                    mnuDriveOpen_Click(sender, e);
                } else {
                    mnuDriveLetter_Click(sender, e);
                }
            } else if (VsuxOperations.IsVsuxPath(this.VhdFileName) && mnuDrive.Enabled) {
                this.OpenDiskManager();
            }
        }

        private async void mnuDriveOpen_Click(object sender, EventArgs e) {
            var volume = ((ToolStripDropDownItem)sender).Tag as Volume;
            if (volume == null || this.CurrentImage == null) { return; }
            var version = this.SelectionVersion;
            var letter = this.CurrentImage.Volumes.FirstOrDefault(v => v.Volume.VolumeName == volume.VolumeName).Letter;
            if (letter == null) { return; }
            try {
                var (ready, current) = await Task.Run(() => (new DriveInfo(letter).IsReady, volume.DriveLetter3));
                if (this.IsDisposed || this.Disposing || version != this.SelectionVersion) { return; }
                if (current != letter) { UpdateData(this.VhdFileName); return; }
                if (ready) { Process.Start(new ProcessStartInfo(letter) { UseShellExecute = true }); }
                else { Process.Start("explorer.exe", "/select," + letter); }
            } catch (Exception error) when (FileWithOptionsCollection.IsImageError(error)) {
                if (!this.IsDisposed && !this.Disposing && version == this.SelectionVersion) { Medo.MessageBox.ShowError(this, error.Message); }
            }
        }

        private void mnuDriveLetter_Click(object sender, EventArgs e) {
            if (VsuxOperations.IsVsuxPath(this.VhdFileName)) { this.OpenDiskManager(); return; }
            var volume = ((ToolStripDropDownItem)sender).Tag as Volume;
            using (var frm = new ChangeDriveLetterForm(volume)) {
                if (frm.ShowDialog(this) == DialogResult.OK) {
                    UpdateData(this.VhdFileName);
                }
            }
        }


        private void mnuAppOptions_Click(object sender, EventArgs e) => ShowOptions(null);

        private void ShowOptions(string selectedImagePath) {
            using (var form = new SettingsForm { SelectedImagePath = selectedImagePath }) {
                if (form.ShowDialog(this) == DialogResult.OK) {
                    staErrorStolenExtension.Visible = !ServiceSettings.ContextMenuVhd;
                    UpdateData(this.VhdFileName);
                }
            }
        }


        private void mnuAppFeedback_Click(object sender, EventArgs e) {
            mnuHelpReportABug_Click(null, null);
        }

        private void mnuAppUpgrade_Click(object sender, EventArgs e) {
            Feedback.OpenReleases();
        }

        private void mnuAppAbout_Click(object sender, EventArgs e) {
            mnuHelpAbout_Click(null, null);
        }

        private void mnuHelpReportABug_Click(object sender, EventArgs e) {
            Feedback.ReportIssue();
        }

        private void mnuHelpAbout_Click(object sender, EventArgs e) {
            Medo.Windows.Forms.AboutBox.ShowDialog(this, new Uri(Branding.ProjectUrl));
        }

        #endregion


        #region ContextMenu: List

        private void mnxList_Opening(object sender, CancelEventArgs e) {
            mnxListCopy.Enabled = (list.SelectedItems.Count > 0);
            mnxListSelectAll.Enabled = (list.Items.Count > 0);
        }


        private void mnxListCopy_Click(object sender, EventArgs e) {
            if (list.SelectedItems.Count > 0) {
                var maxLength = 0;
                foreach (ListViewItem item in list.Items) {
                    if (maxLength < item.Text.Length) { maxLength = item.Text.Length; }
                }

                var sb = new StringBuilder();
                foreach (ListViewItem item in list.SelectedItems) {
                    var key = item.Text;
                    if (key.Length < maxLength) {
                        if (key.Length > 0) {
                            key += " ";
                            if (key.Length < maxLength) {
                                key += new string('.', maxLength - key.Length);
                            }
                        }
                    }
                    var value = item.SubItems[1].Text;
                    if (key.Length > 0) {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1}", key, value));
                    } else {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0}  {1}", new string(' ', maxLength), value));
                    }
                }
                Clipboard.SetText(sb.ToString());
            }
        }

        private void mnxListSelectAll_Click(object sender, EventArgs e) {
            foreach (var iItem in list.Items) {
                ((ListViewItem)iItem).Selected = true;
            }
        }

        #endregion


        private async void OpenFromCommandLineArgs() {
            var filesToOpen = Medo.Application.Args.Current.GetValues(null);
            void ReportError(string path, Exception ex) {
                Medo.MessageBox.ShowError(this, string.Format("Cannot open \"{0}\".\n\n{1}", Path.GetFileName(path), ex.Message));
                if (Medo.Application.Args.Current.ContainsKey("OpenOrExit")) { System.Environment.Exit(2); }
            }
            await OpenCommandLineImagesAsync(filesToOpen, ReportError, async path => {
                Process.Start(Utility.GetProcessStartInfo(Environment.ProcessPath, @"/OpenOrExit """ + path + @""""));
                await Task.Delay(100 / Environment.ProcessorCount);
            });
        }

        internal async Task OpenCommandLineImagesAsync(string[] filesToOpen, Action<string, Exception> reportError, Func<string, Task> openWindow) {
            var useThisWindow = true;
            foreach (var path in filesToOpen) {
                if (IsDisposed || Disposing) { return; }
                try {
                    var file = new FileInfo(path);
                    if (useThisWindow) {
                        // A newer selection also claims this window. Only a failed open should try the next file here.
                        await SelectImage(file);
                        useThisWindow = false;
                    } else {
                        await openWindow(file.FullName);
                    }
                } catch (Exception ex) {
                    reportError(path, ex);
                }
            }
        }

        private string GetFileTitle(string vhdFileName) {
            string fileNamePart;
            if (vhdFileName == null) {
                fileNamePart = "Untitled";
            } else {
                var fi = new FileInfo(vhdFileName);
                fileNamePart = fi.Name;
            }
            return fileNamePart;
        }

        private void bwExecutor_DoWork(object sender, DoWorkEventArgs e) {
            try {
                var startInfo = (ProcessStartInfo)e.Argument;
                startInfo.Arguments += string.Format(CultureInfo.InvariantCulture, " /ParentWindow=\"{0},{1},{2},{3}\"", this.Left, this.Top, this.Width, this.Height);
                using (var process = new Process()) {
                    process.StartInfo = startInfo;
                    process.Start();
                    process.WaitForExit();
                }
                Thread.Sleep(250);
            } catch (Exception ex) {
                throw new InvalidOperationException(ex.Message, ex);
            }
        }

        private void bwExecutor_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e) {
            if (e.Error != null) {
                Medo.MessageBox.ShowError(this, string.Format("Error during execution of external process.\n\n{0}", e.Error.Message));
            }
            mnu.Enabled = true;
            UpdateData(this.VhdFileName);
            this.Cursor = Cursors.Default;
        }


        private static void AllowSetForegroundWindowToExplorer() {
            var pathToExplorer = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot"), "explorer.exe");
            foreach (var process in Process.GetProcesses()) {
                try {
                    var mainModule = process.MainModule;
                    if (mainModule != null) {
                        var fileName = mainModule.FileName;
                        if ((fileName != null) && (fileName.Equals(pathToExplorer, StringComparison.OrdinalIgnoreCase))) {
                            NativeMethods.AllowSetForegroundWindow(process.Id);
                        }
                    }
                } catch (Exception) { }
            }
        }


        private void tmrUpdateMenu_Tick(object sender, EventArgs e) => this.PollImage();

        private void PollImage() {
            if (this.VhdFileName == null || !this.Enabled || this.OwnedForms.Length != 0 || this.WaitingVersion == this.SelectionVersion || !this.RefreshTask.IsCompleted) { return; }
            this.RefreshTask = this.RefreshImageAsync(this.VhdFileName, this.SelectionVersion, this.CurrentImage);
        }


        private static class NativeMethods {

            [DllImportAttribute("user32.dll", EntryPoint = "AllowSetForegroundWindow")]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            internal static extern bool AllowSetForegroundWindow(int dwProcessId);

        }


        private void list_DragEnter(object sender, DragEventArgs e) {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                e.Effect = (files.Length == 1) ? DragDropEffects.Move : DragDropEffects.None;
            } else {
                e.Effect = DragDropEffects.None;
            }
        }

        private void list_DragDrop(object sender, DragEventArgs e) {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length == 1) {
                    this.OpenFile(files[0]);
                }
            }
        }

        private void staStolenExtensionText_Click(object sender, EventArgs e) {
            mnuAppOptions_Click(null, null);
        }

        private void staErrorServiceMissingText_Click(object sender, EventArgs e) {
            try {
                Utility.ForceInstallService();
            } catch (InvalidOperationException ex) {
                Medo.MessageBox.ShowWarning(this, string.Format("Cannot install service.\n\n{0}", ex.Message));
            }
            CheckErrors();
        }

        private void staErrorServiceNotRunningText_Click(object sender, EventArgs e) {
            try {
                Utility.ForceStartService();
            } catch (InvalidOperationException ex) {
                Medo.MessageBox.ShowWarning(this, string.Format("Cannot install service.\n\n{0}", ex.Message));
            }
            CheckErrors();
        }


        private void CheckErrors() {
            staErrorStolenExtension.Visible = false;
            staErrorServiceMissing.Visible = false;
            staErrorServiceNotRunning.Visible = false;

            using (var service = new ServiceController(Branding.ServiceName)) {
                try {
                    if (service.Status != ServiceControllerStatus.Running) {
                        staErrorServiceNotRunning.Visible = true;
                    }
                } catch (InvalidOperationException) {
                    staErrorServiceMissing.Visible = true;
                }
            }

            if (ServiceSettings.ContextMenuVhd == false) {
                staErrorStolenExtension.Visible = true;
            }
        }

        private void ToggleMenu() {
            if (mnu.ContainsFocus) {
                list.Select();
            } else {
                mnu.Select();
                mnu.Items[0].Select();
            }
        }


        private void bwCheckForUpgrade_DoWork(object sender, DoWorkEventArgs e) {
            e.Cancel = true;

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000) { //wait for three seconds
                Thread.Sleep(100);
                if (bwCheckForUpgrade.CancellationPending) { return; }
            }

            using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                var newerRelease = Feedback.GetNewerReleaseAsync(cancellation.Token).GetAwaiter().GetResult();
                if (newerRelease != null) {
                    if (bwCheckForUpgrade.CancellationPending) { return; }
                    e.Result = newerRelease;
                    e.Cancel = false;
                }
            }
        }

        private void bwCheckForUpgrade_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e) {
            if (!e.Cancelled && (e.Error == null)) {
                Helper.UpdateToolstripImage(mnuApp, "mnuAppUpgrade");
                mnuAppUpgrade.Text = "Update available (" + e.Result + ")";
            }
        }

    }
}
