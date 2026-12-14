using Medo.Extensions;
using Medo.Localization.Croatia;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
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
        private string LastVsuxDisplayState;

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

        private void OpenVsuxTools(string initialAction = null) {
            if (!VsuxOperations.IsVsuxPath(this.VhdFileName)) { return; }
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
        private bool OfferMakePlain(FileInfo file) {
            if (VsuxOperations.IsVsuxPath(file.FullName) || StrictSafety.Enabled) { return false; }
            string problem;
            try { problem = file.Exists ? PlainFile.GetProblem(file.FullName) : null; } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
            if (problem == null) { return false; }
            var question = string.Format("Windows cannot use \"{0}\" as a virtual disk because {1}.\n\nThis usually comes from a compressed or encrypted folder. VHD Studio can store the file normally (like 'compact /u'); its content does not change. Large files take a while.\n\nMake it usable now?", file.Name, problem);
            if (Medo.MessageBox.ShowQuestion(this, question, MessageBoxButtons.YesNo) != DialogResult.Yes) { return false; }
            using (var wait = new ServiceWaitForm("Making " + file.Name + " usable", () => PlainFile.MakePlain(file.FullName), "The file could not be made usable. It was not changed in a harmful way; its content is intact.")) {
                wait.StartPosition = FormStartPosition.CenterParent;
                if (wait.ShowDialog(this) != DialogResult.OK) { return false; }
            }
            AuditLog.Succeeded("Make usable as virtual disk", file.FullName, problem);
            return true;
        }

        private void OpenMaintenance(string task) {
            if (this.VhdFileName == null) { return; }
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

        private string GetSelectedAttachedPath() {
            if (this.VhdFileName == null || this.PendingVhdxLog) { return null; }
            if (VsuxOperations.IsVsuxPath(this.VhdFileName)) {
                return VsuxOperations.GetInfo(this.VhdFileName).AttachedPath;
            }
            using (var document = new Medo.IO.VirtualDisk(this.VhdFileName)) {
                document.Open(Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach);
                return document.GetAttachedPath();
            }
        }

        private int? GetSelectedDiskNumber() {
            try {
                var attachedPath = this.GetSelectedAttachedPath(); //\\.\PhysicalDriveN
                if (attachedPath != null && attachedPath.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(attachedPath.Substring(17), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) { return number; }
            } catch (Exception) { }
            return null;
        }

        private void OpenDiskManager() {
            using (var form = new Storage.DiskManagerForm(this.GetSelectedDiskNumber())) {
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


        private void UpdateData(string vhdFileName) {
            if (VsuxOperations.IsVsuxPath(vhdFileName)) {
                this.UpdateVsuxData(vhdFileName);
                return;
            }
            // Windows may reject even a GetInfo open until the journal is replayed.
            this.SetStudioMode(false, vhdFileName != null && VhdxHeader.NeedsLogReplay(vhdFileName));
            if (vhdFileName == null) {
                list.Items.Clear();
                list.Groups.Clear();
                mnuRefresh.Enabled = false;
                mnuAttach.Enabled = false;
                mnuDetach.Enabled = false;
                mnuAutomount.Enabled = false;
                mnuDrive.Enabled = false;
                this.mnuMaintenance.Enabled = false;
                this.mnuProtectVsux.Enabled = false;
                mnuAutomount_DropDownOpening(null, null);
                mnuDrive_DropDownOpening(null, null);
                return;
            }

            this.LastVsuxDisplayState = null;
            mnuDetach.Text = "Detach";
            mnuDetach.ToolTipText = "Detach virtual disk";
            this.mnuProtectVsux.Enabled = false;

            try {
                this.Cursor = Cursors.WaitCursor;
                mnuRefresh.Enabled = true;

                using (var document = new Medo.IO.VirtualDisk(vhdFileName)) {
                    var items = new List<ListViewItem>();
                    var fileInfo = new FileInfo(document.FileName);
                    items.Add(new ListViewItem(new string[] { "File path", fileInfo.Directory.FullName }) { Group = GroupFileSystem });
                    items.Add(new ListViewItem(new string[] { "File name", fileInfo.Name }) { Group = GroupFileSystem });

                    try {
                        var fi = new FileInfo(document.FileName);
                        items.Add(new ListViewItem(new string[] { "File size", string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(fi.Length, "B", "0"), fi.Length) }) { Group = GroupFileSystem });
                    } catch { }

                    try {
                        var di = new DriveInfo(new FileInfo(document.FileName).Directory.Root.FullName);
                        items.Add(new ListViewItem(new string[] { "Free space on " + di.Name, string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(di.AvailableFreeSpace, "B", "0"), di.AvailableFreeSpace) }) { Group = GroupFileSystem });
                    } catch { }


                    mnuAttach.Enabled = false;
                    mnuDetach.Enabled = false;
                    mnuAutomount.Enabled = false;
                    mnuDrive.Enabled = false;
                    this.mnuMaintenance.Enabled = false;

                    if (this.PendingVhdxLog) {
                        // Snapshot repair is limited to ordinary .vhdx files. AVHDX uses Maintenance.
                        mnuAttach.Enabled = fileInfo.Extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase);
                        this.mnuMaintenance.Enabled = true;
                        mnuAutomount_DropDownOpening(null, null);
                        this.UpdateDriveMenu(null, Array.Empty<Volume>());
                        items.Insert(0, new ListViewItem(new[] { "Warning", "Pending VHDX log. The disk was not opened." }) { Group = GroupFileSystem, ForeColor = Ui.Danger });
                        if (mnuAttach.Enabled) {
                            items.Add(new ListViewItem(new[] { "Attach", StrictSafety.Enabled
                                ? "Strict data safety requires Replay log in Maintenance with a verified full backup."
                                : "Review repair with a verified metadata backup, then attach read-only." }) { Group = GroupDetails });
                        }
                        items.Add(new ListViewItem(new[] { "Maintenance", "Choose Repair → Replay log for the full backup option." }) { Group = GroupDetails });
                        items.Add(new ListViewItem(new[] { "Auto-mount", "Startup skips this image while its log is pending." }) { Group = GroupDetails });
                        this.ShowImageDetails(vhdFileName, items);
                        return;
                    }

                    try {
                        document.Open(Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach); //Workaround: The VirtualDiskAccessMask parameter must include the VIRTUAL_DISK_ACCESS_DETACH (0x00040000) flag.

                        string attachedDevice = null;
                        string[] attachedPaths = null;
                        try {
                            attachedDevice = document.GetAttachedPath();
                            attachedPaths = PathFromDevice.GetPath(attachedDevice);
                        } catch { }
                        if (attachedDevice != null) {
                            items.Add(new ListViewItem(new string[] { "Attached device", attachedDevice }) { Group = GroupFileSystem });
                        }
                        if (attachedPaths != null) {
                            for (int i = 0; i < attachedPaths.Length; i++) {
                                items.Add(new ListViewItem(new string[] { ((i == 0) ? "Attached path" : ""), attachedPaths[i] }) { Group = GroupFileSystem });
                            }
                        }

                        try {
                            long virtualSize;
                            long physicalSize;
                            int blockSize;
                            int sectorSize;
                            document.GetSize(out virtualSize, out physicalSize, out blockSize, out sectorSize);
                            items.Add(new ListViewItem(new string[] { "Virtual size", string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(virtualSize, "B", "0"), virtualSize) }) { Group = GroupDetails });
                            if (fileInfo.Length != physicalSize) {
                                items.Add(new ListViewItem(new string[] { "Physical size", string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(physicalSize, "B", "0"), physicalSize) }) { Group = GroupDetails });
                            }
                            if (blockSize != 0) {
                                items.Add(new ListViewItem(new string[] { "Block size", string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(((long)blockSize), "B", "0"), blockSize) }) { Group = GroupDetails });
                            }
                            items.Add(new ListViewItem(new string[] { "Sector size", string.Format(CultureInfo.CurrentCulture, "{0} ({1} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(((long)sectorSize), "B", "0"), sectorSize) }) { Group = GroupDetails });
                        } catch { }

                        try {
                            items.Add(new ListViewItem(new string[] { "Identifier", document.GetIdentifier().ToString() }) { Group = GroupDetails });
                        } catch { }

                        try {
                            int deviceId;
                            Guid vendorId;
                            document.GetVirtualStorageType(out deviceId, out vendorId);
                            string deviceText = string.Format(CultureInfo.InvariantCulture, "Unknown ({0})", deviceId);
                            switch (deviceId) {
                                case 1: deviceText = "ISO"; break;
                                case 2: deviceText = "VHD"; break;
                                case 3: deviceText = "VHDX"; break;
                            }
                            string vendorText = string.Format(CultureInfo.InvariantCulture, "Unknown ({0})", vendorId);
                            if (vendorId.Equals(new Guid("EC984AEC-A0F9-47e9-901F-71415A66345B"))) { vendorText = "Microsoft"; }
                            items.Add(new ListViewItem(new string[] { "Device ID", deviceText }) { Group = GroupDetails });
                            items.Add(new ListViewItem(new string[] { "Vendor ID", vendorText }) { Group = GroupDetails });
                        } catch { }

                        try {
                            var details = VirtualDiskImage.GetDetails(vhdFileName);
                            if (details.Kind != VirtualDiskKind.Unknown) {
                                items.Add(new ListViewItem(new string[] { "Disk type", details.Kind.ToString() }) { Group = GroupDetails });
                            }
                            if (details.FragmentationPercentage.HasValue) {
                                items.Add(new ListViewItem(new string[] { "Fragmentation", details.FragmentationPercentage.Value.ToString(CultureInfo.CurrentCulture) + " %" }) { Group = GroupDetails });
                            }
                            if (details.SmallestSafeVirtualSize.HasValue) {
                                items.Add(new ListViewItem(new string[] { "Smallest safe size", Ui.FormatSize(details.SmallestSafeVirtualSize.Value) }) { Group = GroupDetails });
                            }
                            if (details.PhysicalSectorSize.HasValue) {
                                items.Add(new ListViewItem(new string[] { "Physical sector size", details.PhysicalSectorSize.Value.ToString(CultureInfo.CurrentCulture) + " bytes" }) { Group = GroupDetails });
                            }
                            for (int i = 0; i < details.ParentLocations.Count; i++) {
                                items.Add(new ListViewItem(new string[] { (i == 0) ? "Parent" : "", details.ParentLocations[i] }) { Group = GroupDetails, ForeColor = (details.ParentResolved == false) ? Ui.Danger : SystemColors.WindowText });
                            }
                            if (details.ParentResolved == false) {
                                items.Add(new ListViewItem(new string[] { "", "Parent not found - use Maintenance → Repair → Fix parent path" }) { Group = GroupDetails, ForeColor = Ui.Danger });
                            }
                        } catch { }

                        try {
                            items.Add(new ListViewItem(new string[] { "Provider subtype", string.Format(CultureInfo.CurrentCulture, "{0} (0x{0:x8})", document.GetProviderSubtype()) }) { Group = GroupDetails });
                        } catch { }


                        if (document.DiskType == Medo.IO.VirtualDiskType.Vhd) {
                            try {
                                var footerCopyBytes = new byte[512];
                                var headerBytes = new byte[1024];
                                var footerBytes = new byte[512];
                                using (var vhdFile = new FileStream(vhdFileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                                    vhdFile.ReadExactly(footerCopyBytes, 0, 512);
                                    vhdFile.ReadExactly(headerBytes, 0, 1024);
                                    vhdFile.Position = vhdFile.Length - 512;
                                    vhdFile.ReadExactly(footerBytes, 0, 512);
                                }

                                var footer = new HardDiskFooter(footerBytes);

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

                                if ((footer.DiskType == VhdDiskType.DynamicHardDisk) || (footer.DiskType == VhdDiskType.DifferencingHardDisk)) {

                                    var header = new DynamicDiskHeader(headerBytes);

                                    if (header.Cookie != "cxsparse") {
                                        items.Add(new ListViewItem(new string[] { "Cookie", header.Cookie }) { Group = GroupInternalsDynamic });
                                    }

                                    if (header.DataOffset != ulong.MaxValue) {
                                        items.Add(new ListViewItem(new string[] { "Data offset", header.DataOffset.ToString("#,##0") }) { Group = GroupInternalsDynamic });
                                    }

                                    items.Add(new ListViewItem(new string[] { "Max table entries", header.MaxTableEntries.ToString("#,##0") }) { Group = GroupInternalsDynamic });

                                    items.Add(new ListViewItem(new string[] { "Block size", string.Format(CultureInfo.CurrentCulture, "{0} ({1:#,##0} bytes)", BinaryPrefixExtensions.ToBinaryPrefixString(header.BlockSize, "B", "0"), header.BlockSize) }) { Group = GroupInternalsDynamic });

                                }

                            } catch { }
                        }

                        mnuAttach.Enabled = string.IsNullOrEmpty(attachedDevice);
                        mnuDetach.Enabled = !mnuAttach.Enabled;
                        mnuAutomount.Enabled = true;
                        mnuDrive.Enabled = true;
                        this.mnuMaintenance.Enabled = (document.DiskType != Medo.IO.VirtualDiskType.Iso);
                        this.mnuProtectVsux.Enabled = mnuAttach.Enabled && string.Equals(fileInfo.Extension, ".vhdx", StringComparison.OrdinalIgnoreCase);
                        RefreshAutoMountMenu(ServiceSettings.AutoAttachVhdList, document);
                        mnuDrive_DropDownOpening(null, null);

                    } catch (InvalidDataException ex) {
                        Medo.MessageBox.ShowError(this, "Cannot open virtual disk drive.\n\n" + ex.Message);
                    }


                    this.ShowImageDetails(vhdFileName, items);
                }
            } finally {
                this.Cursor = Cursors.Default;
            }
        }

        private void ShowImageDetails(string vhdFileName, List<ListViewItem> items) {
            list.BeginUpdate();
            list.Items.Clear();
            list.Groups.Clear();
            list.Groups.Add(GroupFileSystem);
            list.Groups.Add(GroupDetails);
            list.Groups.Add(GroupInternals);
            list.Groups.Add(GroupInternalsDynamic);
            list.Items.AddRange(items.ToArray());
            list.EndUpdate();
            this.Text = GetFileTitle(vhdFileName) + " - " + Medo.Reflection.EntryAssembly.Title;
        }

        private void UpdateVsuxData(string path, bool forceRefresh = true) {
            mnuRefresh.Enabled = true;
            mnuAttach.Enabled = false;
            mnuDetach.Enabled = false;
            mnuDetach.Text = "Detach && lock";
            mnuDetach.ToolTipText = "Safely detach, then lock the VSUX drive";
            mnuAutomount.Enabled = false;
            mnuAutomount.Tag = null;
            mnuAutomount.Text = "Auto-mount";
            this.mnuMaintenance.Enabled = true;
            this.mnuProtectVsux.Enabled = false;
            this.mnuVsuxConvert.Enabled = this.mnuVsuxPortable.Enabled = this.mnuVsuxBackup.Enabled = false;
            var file = new FileInfo(path);
            var items = new List<ListViewItem> {
                new ListViewItem(new[] { "File path", file.DirectoryName }) { Group = GroupFileSystem },
                new ListViewItem(new[] { "File name", file.Name }) { Group = GroupFileSystem },
                new ListViewItem(new[] { "Format", "VSUX (VHDX mount lock)" }) { Group = GroupDetails },
                new ListViewItem(new[] { "Data encryption", "None — disk data is unencrypted" }) { Group = GroupDetails },
            };
            var companionPresent = File.Exists(path + ".json");
            bool pendingLog = false;
            string state;
            try {
                var info = LogRecoveryPrompt.InspectVsux(path);
                state = info.IsLocked ? "Locked" : info.IsAttached ? "Attached (unlocked)" : "Unlocked and detached";
                items.Add(new ListViewItem(new[] { "Status", state }) { Group = GroupDetails });
                items.Add(new ListViewItem(new[] { "File size", Ui.FormatSize(info.Length) }) { Group = GroupFileSystem });
                items.Add(new ListViewItem(new[] { "Identifier", info.DiskId.ToString() }) { Group = GroupDetails });
                var volumes = new List<Volume>();
                if (info.IsAttached) {
                    items.Add(new ListViewItem(new[] { "Attached device", info.AttachedPath }) { Group = GroupFileSystem });
                    var volumesReadable = true;
                    try { volumes.AddRange(Volume.GetVolumesOnPhysicalDrive(info.AttachedPath)); } catch (Exception) { volumesReadable = false; }
                    var letters = new List<string>();
                    foreach (var volume in volumes) {
                        if (volume.DriveLetter3 != null) { letters.Add(volume.DriveLetter3); }
                    }
                    var access = !volumesReadable ? "Unknown — open Drive → Disk Manager to check"
                        : letters.Count > 0 ? string.Join(", ", letters)
                        : volumes.Count > 0 ? "No drive letter — use Drive → Disk Manager to assign one"
                        : "No volume — use Drive → Disk Manager to create a partition";
                    items.Add(new ListViewItem(new[] { "Drive access", access }) { Group = GroupFileSystem });
                    state += "|" + access;
                }
                if (!mnuDrive.DropDownButtonPressed || !info.IsAttached) { this.UpdateDriveMenu(info.AttachedPath, volumes); }
                var hasPassword = info.HasEmbeddedPassword || companionPresent;
                mnuAttach.Enabled = !info.IsAttached && hasPassword;
                mnuDetach.Enabled = !info.IsLocked && hasPassword;
                this.mnuVsuxConvert.Enabled = !info.IsAttached && hasPassword;
                this.mnuVsuxPortable.Enabled = !info.IsAttached && !info.HasEmbeddedPassword && companionPresent;
                this.mnuVsuxBackup.Enabled = !info.IsAttached;
                items.Add(new ListViewItem(new[] { "Password information", info.HasEmbeddedPassword ? "Stored inside this file" : companionPresent ? "Earlier format — use Soft protection → Make self-contained" : "Original recovery file missing — use standalone recovery" }) { Group = GroupDetails });
                if (!info.IsLocked) { items.Add(new ListViewItem(new[] { "Lock", "Use Detach & lock to restore the mount lock" }) { Group = GroupDetails }); }
                state += "|" + info.AttachedPath + "|" + info.HasEmbeddedPassword;
            } catch (PendingVhdxLogException) {
                this.UpdateDriveMenu(null, Array.Empty<Volume>());
                pendingLog = true;
                state = "Pending VHDX log";
                mnuAttach.Enabled = true; // Full-copy recovery also works without a password record.
                items.Add(new ListViewItem(new[] { "Status", state }) { Group = GroupDetails, ForeColor = Ui.Danger });
                items.Add(new ListViewItem(new[] { "Recovery", StrictSafety.Enabled
                    ? "Click Attach to recover a separate, verified VHDX copy."
                    : "Click Attach for repair with a metadata backup or recovery to a verified full copy." }) { Group = GroupDetails });
            } catch (VsuxImageInUseException busy) {
                this.UpdateDriveMenu(null, Array.Empty<Volume>());
                state = busy.Message;
                items.Add(new ListViewItem(new[] { "Status", state }) { Group = GroupDetails, ForeColor = Ui.Danger });
            } catch (Exception ex) {
                this.UpdateDriveMenu(null, Array.Empty<Volume>());
                state = ex.Message;
                items.Add(new ListViewItem(new[] { "Status", "Unknown — " + ex.Message }) { Group = GroupDetails });
                items.Add(new ListViewItem(new[] { "Recovery", "Use VsuRecover.exe for a damaged signature or missing password metadata" }) { Group = GroupDetails });
            }
            this.SetStudioMode(true, pendingLog);
            var displayState = path + "|" + state + "|" + companionPresent;
            if (forceRefresh || this.LastVsuxDisplayState != displayState) {
                list.BeginUpdate();
                list.Items.Clear();
                list.Groups.Clear();
                list.Groups.Add(GroupFileSystem);
                list.Groups.Add(GroupDetails);
                list.Items.AddRange(items.ToArray());
                list.EndUpdate();
                this.LastVsuxDisplayState = displayState;
                this.EnsureToolbarFits();
            }
            this.Text = GetFileTitle(path) + " - " + Medo.Reflection.EntryAssembly.Title;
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
            foreach (var fwo in ServiceSettings.AutoAttachVhdList) {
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
                    try {
                        var newDocument = new Medo.IO.VirtualDisk(fileName);
                        UpdateData(newDocument.FileName);
                        this.VhdFileName = newDocument.FileName;
                        Recent.Push(fileName);
                        UpdateRecent();
                        using (var form = new AttachForm(new FileInfo(fileName), false, false)) {
                            form.StartPosition = FormStartPosition.CenterParent;
                            form.ShowDialog(this);
                        }
                    } catch (Exception ex) {
                        var exFile = new FileInfo(fileName);
                        Medo.MessageBox.ShowError(this, string.Format("Cannot open \"{0}\".\n\n{1}", exFile.Name, ex.Message));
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

        private void OpenFile(string fileName, bool removeRecent = false) {
            var file = new FileInfo(fileName);
            try {
                if (!file.Exists) { throw new IOException("File not found."); }
                var isIntegrityStream = !StrictSafety.Enabled && !VsuxOperations.IsVsuxPath(file.FullName) && ReFS.HasIntegrityStream(file) && !VhdxHeader.NeedsLogReplay(file.FullName);
                if (isIntegrityStream && Medo.MessageBox.ShowWarning(this, string.Format("Integrity stream is enabled for \"{0}\".\n\nVirtual disk does not support ReFS integrity streams.\n\nDo you wish to remove integrity stream?", file.Name), MessageBoxButtons.YesNo) == DialogResult.Yes) {
                    using (var frm = new RemoveIntegrityStreamForm(file)) {
                        frm.ShowDialog(this);
                    }
                }


                this.SelectImage(file);
                UpdateRecent();
            } catch (Exception ex) {
                if (this.OfferMakePlain(file)) { this.OpenFile(fileName, removeRecent); return; }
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

        private void SelectImage(FileInfo file) {
            this.VhdFileName = file.FullName;
            UpdateData(this.VhdFileName);
            Recent.Push(this.VhdFileName);
        }


        private void mnuRefresh_Click(object sender, EventArgs e) {
            UpdateData(this.VhdFileName);
            CheckErrors();
        }

        private void mnuAttach_ButtonClick(object sender, EventArgs e) {
            if (this.VhdFileName == null || !mnuAttach.Enabled) { return; }

            using (var form = new AttachForm(new FileInfo(this.VhdFileName), this.PendingVhdxLog, false)) {
                form.StartPosition = FormStartPosition.CenterParent;
                form.ShowDialog(this);
                if (form.RecoveredFileName != null) { this.OpenFile(form.RecoveredFileName); }
            }
            UpdateData(this.VhdFileName);
            AllowSetForegroundWindowToExplorer();
        }

        private void mnuAttachReadOnly_Click(object sender, EventArgs e) {
            if (this.VhdFileName == null || !mnuAttach.Enabled) { return; }

            using (var form = new AttachForm(new FileInfo(this.VhdFileName), true, false)) {
                form.StartPosition = FormStartPosition.CenterParent;
                form.ShowDialog(this);
                if (form.RecoveredFileName != null) { this.OpenFile(form.RecoveredFileName); }
            }
            UpdateData(this.VhdFileName);
            AllowSetForegroundWindowToExplorer();
        }

        private void mnuDetach_Click(object sender, EventArgs e) {
            if (this.VhdFileName == null) { return; }

            using (var form = new DetachForm(new FileInfo[] { new FileInfo(this.VhdFileName) })) {
                form.StartPosition = FormStartPosition.CenterParent;
                form.ShowDialog(this);
            }
            UpdateData(this.VhdFileName);
        }


        private void mnuAutomount_DropDownOpening(object sender, EventArgs e) {
            this.UpdateAutoMountMenu(ServiceSettings.AutoAttachVhdList);
        }

        private void UpdateAutoMountMenu(IEnumerable<FileWithOptions> entries) => RefreshAutoMountMenu(entries, null);

        private void RefreshAutoMountMenu(IEnumerable<FileWithOptions> entries, Medo.IO.VirtualDisk disk) {
            mnuAutomount.ToolTipText = null;
            if (VsuxOperations.IsVsuxPath(this.VhdFileName)) {
                mnuAutomount.Tag = null;
                mnuAutomount.Text = "Auto-mount";
                mnuAutomountNormal.Enabled = false;
                mnuAutomountReadonly.Enabled = false;
                mnuAutomountDisable.Enabled = false;
                return;
            }
            var entry = FileWithOptionsCollection.FindEntry(entries, this.VhdFileName);
            string problem = null;
            if (!this.PendingVhdxLog && entry != null && !entry.IsNetworkPath) {
                try {
                    if (entry.NeedsIdentityConfirmation) {
                        problem = "Confirm this image before auto-mounting it.";
                    } else {
                        // Reuse the information handle on the periodic menu refresh.
                        var identity = disk == null ? entry.ReadAutoAttachIdentity()
                            : FileWithOptions.AutoAttachToken(PathGuard.GetIdentity(this.VhdFileName), FileWithOptions.ReadAutoAttachDiskId(disk));
                        if (identity != entry.AutoAttachIdentity) { problem = "The image at this path has changed."; }
                    }
                } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                    problem = "Could not verify this image. " + ex.Message;
                }
            }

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
            } else if (this.VhdFileName == null) {
                mnuAutomount.Tag = null;
                mnuAutomount.Text = "Auto-mount";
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
            mnuAutomount_DropDownOpening(null, null);
        }

        private void mnuAutomountDisable_Click(object sender, EventArgs e) {
            var list = new FileWithOptionsCollection(ServiceSettings.AutoAttachVhdList);
            list.Remove(this.VhdFileName);
            SaveAutomountSettings(list);
            mnuAutomount_DropDownOpening(null, null);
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
            string attachedDevice = null;
            var volumes = new List<Volume>();
            try {
                attachedDevice = this.GetSelectedAttachedPath();
                if (attachedDevice != null) { volumes.AddRange(Volume.GetVolumesOnPhysicalDrive(attachedDevice)); }
            } catch { }
            this.UpdateDriveMenu(attachedDevice, volumes);
        }

        private void UpdateDriveMenu(string attachedDevice, IList<Volume> volumes) {
            string newMenuTitle = null;

            mnuDrive.Tag = null;
            mnuDrive.Text = "Drive";
            mnuDrive.DropDownItems.Clear();

            if (attachedDevice != null) {
                var availableVolumes = new List<Volume>();
                foreach (var volume in volumes) {
                    if (volume.DriveLetter2 != null) {
                        availableVolumes.Add(volume);
                    }
                }
                if (availableVolumes.Count > 0) {
                    foreach (var volume in availableVolumes) {
                        mnuDrive.DropDownItems.Add(new ToolStripMenuItem("Open " + volume.DriveLetter3, null, mnuDriveOpen_Click) { Tag = volume });
                        if (newMenuTitle == null) {
                            mnuDrive.Tag = volume;
                            newMenuTitle = volume.DriveLetter3;
                        }
                    }
                }

                if (volumes.Count > 0) {
                    if (mnuDrive.DropDownItems.Count > 0) {
                        mnuDrive.DropDownItems.Add(new ToolStripSeparator());
                    }
                    foreach (var volume in volumes) {
                        if (volume.DriveLetter2 != null) {
                            mnuDrive.DropDownItems.Add(new ToolStripMenuItem("Change drive letter " + volume.DriveLetter2, null, mnuDriveLetter_Click) { Tag = volume });
                        } else {
                            if (mnuDrive.Tag == null) { mnuDrive.Tag = volume; }
                            mnuDrive.DropDownItems.Add(new ToolStripMenuItem("Add drive letter", null, mnuDriveLetter_Click) { Tag = volume });
                        }
                    }
                }
                if (VsuxOperations.IsVsuxPath(this.VhdFileName)) {
                    if (mnuDrive.DropDownItems.Count > 0) { mnuDrive.DropDownItems.Add(new ToolStripSeparator()); }
                    mnuDrive.DropDownItems.Add("Disk Manager…", null, (s, args) => this.OpenDiskManager());
                }
            }

            if (newMenuTitle == null) { newMenuTitle = "Drive"; }
            mnuDrive.Text = newMenuTitle;

            mnuDrive.Enabled = (mnuDrive.DropDownItems.Count > 0);
        }

        private void mnuDrive_ButtonClick(object sender, EventArgs e) {
            var volume = ((ToolStripDropDownItem)sender).Tag as Volume;
            if (volume != null) {
                if (volume.DriveLetter2 != null) {
                    mnuDriveOpen_Click(sender, e);
                } else {
                    mnuDriveLetter_Click(sender, e);
                }
            } else if (VsuxOperations.IsVsuxPath(this.VhdFileName) && mnuDrive.Enabled) {
                this.OpenDiskManager();
            }
        }

        private void mnuDriveOpen_Click(object sender, EventArgs e) {
            var volume = ((ToolStripDropDownItem)sender).Tag as Volume;
            if (volume != null) {
                var drive = new DriveInfo(volume.DriveLetter3);
                if (drive.IsReady) {
                    Process.Start(new ProcessStartInfo(volume.DriveLetter3) { UseShellExecute = true }); //.NET does not shell-execute by default
                } else {
                    Process.Start("explorer.exe", "/select," + volume.DriveLetter3);
                }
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


        private void OpenFromCommandLineArgs() { //goes through all files until it can open one and redirects all other files to new instances with /OpenOrExit argument. That argument ensures that each new instance will close in case of error.
            var filesToOpen = Medo.Application.Args.Current.GetValues(null);
            FileInfo iFile;
            for (int i = 0; i < filesToOpen.Length; ++i) {
                iFile = new FileInfo(filesToOpen[i]);
                try {
                    if (!iFile.Exists) { throw new IOException("File not found."); }
                    this.SelectImage(iFile);

                    //send all other files to second instances
                    for (int j = i + 1; j < filesToOpen.Length; ++j) {
                        var jFile = new FileInfo(filesToOpen[j]);
                        Process.Start(Utility.GetProcessStartInfo(Environment.ProcessPath, @"/OpenOrExit """ + jFile.FullName + @""""));
                        Thread.Sleep(100 / Environment.ProcessorCount);
                    }
                    break; //i

                } catch (Exception ex) {
                    Medo.MessageBox.ShowError(this, string.Format("Cannot open \"{0}\".\n\n{1}", iFile.Name, ex.Message));
                    if (Medo.Application.Args.Current.ContainsKey("OpenOrExit")) {
                        System.Environment.Exit(2);
                    }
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


        private void tmrUpdateMenu_Tick(object sender, EventArgs e) {
            // Never contend with a modal repair or detach operation for exclusive access.
            if (!this.Enabled || this.OwnedForms.Length != 0) { return; }
#if DEBUG
            var sw = Stopwatch.StartNew();
#endif
            if (this.VhdFileName == null) {
                mnuRefresh.Enabled = false;
                mnuAttach.Enabled = false;
                mnuDetach.Enabled = false;
                mnuAutomount.Enabled = false;
                mnuDrive.Enabled = false;
                return;
            }

            if (VsuxOperations.IsVsuxPath(this.VhdFileName)) {
                this.UpdateVsuxData(this.VhdFileName, forceRefresh: false);
                return;
            }

            try {
                mnuRefresh.Enabled = true;

                if (!File.Exists(this.VhdFileName)) {
                    mnuAttach.Enabled = mnuDetach.Enabled = mnuAutomount.Enabled = mnuDrive.Enabled = this.mnuMaintenance.Enabled = false;
                    return;
                }
                var pending = VhdxHeader.NeedsLogReplay(this.VhdFileName);
                if (pending != this.PendingVhdxLog || (pending && !this.mnuMaintenance.Enabled)) {
                    this.UpdateData(this.VhdFileName);
                    return;
                }
                if (pending) { return; }
                using (var document = new Medo.IO.VirtualDisk(this.VhdFileName)) {
                    document.Open(Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach); //Workaround: The VirtualDiskAccessMask parameter must include the VIRTUAL_DISK_ACCESS_DETACH (0x00040000) flag.
                    string attachedDevice = null;
                    try {
                        attachedDevice = document.GetAttachedPath();
                    } catch { }

                    mnuAttach.Enabled = string.IsNullOrEmpty(attachedDevice);
                    mnuDetach.Enabled = !mnuAttach.Enabled;
                    mnuAutomount.Enabled = true;
                    mnuDrive.Enabled = true;
                    this.mnuMaintenance.Enabled = document.DiskType != Medo.IO.VirtualDiskType.Iso;
                    this.mnuProtectVsux.Enabled = mnuAttach.Enabled && string.Equals(Path.GetExtension(this.VhdFileName), ".vhdx", StringComparison.OrdinalIgnoreCase);
                    if (!mnuAutomount.DropDownButtonPressed) { RefreshAutoMountMenu(ServiceSettings.AutoAttachVhdList, document); }
                    if (!mnuDrive.DropDownButtonPressed) { mnuDrive_DropDownOpening(null, null); }
                }
            } catch { }
#if DEBUG
            sw.Stop();
            Debug.WriteLine("VhdAttach: Menu update in " + sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " milliseconds.");
#endif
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
