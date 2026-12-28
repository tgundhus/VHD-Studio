using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {

    /// <summary>
    /// Image maintenance: compact, resize, convert, differencing disks, merge and repair.
    /// Everything runs on VirtDisk.dll, so it works on Windows Home without the Hyper-V module.
    /// </summary>
    internal sealed class MaintenanceForm : Form {

        public static readonly string[] TaskNames = { "Details", "Soft protection", "Compact", "Resize", "Convert", "Differencing", "Merge", "Repair" };

        public string ProtectedFileName { get; private set; }
        internal Action<string, string> VerifyMergeSelection { get; init; }

        private readonly string FileName;
        private VirtualDiskDetails Details;
        private bool HasPendingLog;
        private bool StrictMode;
        private readonly ListBox TaskList;
        private readonly Panel Page;
        private readonly ProgressBar Progress;
        private readonly Label ProgressText;
        private readonly Button CancelTaskButton;
        private CancellationTokenSource Cancellation;
        private bool IsBusy;

        public MaintenanceForm(string fileName, string initialTask = null) {
            this.FileName = Path.GetFullPath(fileName);
            this.Text = "Maintenance - " + Path.GetFileName(fileName) + " - " + Branding.ProductName;
            this.Font = SystemFonts.MessageBoxFont;
            this.Icon = Ui.AppIcon;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Size = new Size(this.Font.Height * 52, this.Font.Height * 34);
            this.MinimumSize = new Size(this.Font.Height * 44, this.Font.Height * 28);

            var banner = new Ui.Banner("Maintenance", this.FileName) { Font = this.Font };

            this.TaskList = new ListBox { Dock = DockStyle.Left, Width = this.Font.Height * 11, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = (int)(this.Font.Height * 2.2), BorderStyle = BorderStyle.None, BackColor = Ui.AccentSoft, AccessibleName = "Maintenance tasks" };
            this.TaskList.Items.AddRange(TaskNames.Cast<object>().ToArray());
            this.TaskList.DrawItem += this.TaskList_DrawItem;
            this.TaskList.SelectedIndexChanged += (s, e) => { this.ReloadDetails(); this.ShowTask(this.TaskList.SelectedItem as string); };

            this.Page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(this.Font.Height), AutoScroll = true };

            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 3, AutoSize = true, Padding = new Padding(this.Font.Height / 2) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            this.Progress = new ProgressBar { Dock = DockStyle.Fill, Visible = false };
            this.ProgressText = new Label { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ui.Muted };
            this.CancelTaskButton = new Button { Text = "Cancel", AutoSize = true, Visible = false };
            this.CancelTaskButton.Click += (s, e) => { this.Cancellation?.Cancel(); this.CancelTaskButton.Enabled = false; };
            bottom.Controls.Add(this.Progress, 0, 0);
            bottom.Controls.Add(this.ProgressText, 1, 0);
            bottom.Controls.Add(this.CancelTaskButton, 2, 0);

            this.Controls.Add(this.Page);
            this.Controls.Add(this.TaskList);
            this.Controls.Add(bottom);
            this.Controls.Add(banner);

            this.Load += (s, e) => {
                if (VerifyMergeSelection != null) { this.TaskList.Enabled = false; }
                this.ReloadDetails();
                var index = Array.FindIndex(TaskNames, t => string.Equals(t, initialTask, StringComparison.OrdinalIgnoreCase));
                this.TaskList.SelectedIndex = Math.Max(0, index);
            };
            this.Activated += (s, e) => { //the disk may have been attached, detached or changed in another window meanwhile
                if (this.IsBusy || (this.TaskList.SelectedItem == null)) { return; }
                var before = this.Details;
                var wasPending = this.HasPendingLog;
                this.ReloadDetails();
                if (wasPending != this.HasPendingLog || this.StrictMode != StrictSafety.Enabled || !SameState(before, this.Details)) { this.ShowTask(this.TaskList.SelectedItem as string); }
            };
            this.FormClosing += (s, e) => {
                if (this.IsBusy) {
                    e.Cancel = true;
                    Medo.MessageBox.ShowWarning(this, "An operation is still running. Cancel it first.");
                }
            };
        }


        #region Pages

        private void ShowTask(string task) {
            this.StrictMode = StrictSafety.Enabled;
            this.Page.SuspendLayout();
            this.Page.Controls.Clear();
            var flow = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, MaximumSize = new Size(this.Font.Height * 38, 0) };
            this.Page.Controls.Add(flow);

            if (this.HasPendingLog && task != "Repair") {
                this.AddParagraph(flow, "This VHDX has a pending log. Use Repair → Replay log before other operations.", Ui.Danger);
                this.Page.ResumeLayout();
                return;
            }
            if (this.Details?.Attached == null && !this.HasPendingLog) {
                this.AddParagraph(flow, "Attachment status unavailable. Check that the image is accessible and refresh its details before making changes.", Ui.Danger);
                // WSL can hold an exclusive lock. Compressed files can be refused by the provider.
                // Those two operations verify detachment separately before changing anything.
                var special = this.Details == null && (task == "Repair" || (task == "Compact" && this.LooksLikeWslImage()));
                if (!special && task != "Details") {
                    var retry = this.AddButton(flow, "Refresh", Ui.Glyph.Refresh);
                    retry.Click += (s, e) => { this.ReloadDetails(); this.ShowTask(task); };
                    if (!Ui.IsElevated) {
                        this.AddButton(flow, "Restart as administrator", Ui.Glyph.Shield).Click += (s, e) => this.Elevate(task);
                    }
                    this.Page.ResumeLayout();
                    return;
                }
            }

            switch (task) {
                case "Details": this.BuildDetails(flow); break;
                case "Soft protection": this.BuildSoftProtection(flow); break;
                case "Compact": this.BuildCompact(flow); break;
                case "Resize": this.BuildResize(flow); break;
                case "Convert": this.BuildConvert(flow); break;
                case "Differencing": this.BuildDifferencing(flow); break;
                case "Merge": this.BuildMerge(flow); break;
                case "Repair": this.BuildRepair(flow); break;
            }
            if (!Ui.IsElevated && (task != "Details") && (task != "Soft protection")) {
                var elevate = this.AddButton(flow, "Restart as administrator", Ui.Glyph.Shield);
                elevate.Click += (s, e) => this.Elevate(task);
                this.AddParagraph(flow, "Maintenance operations require administrator rights.", Ui.Muted);
            }
            this.Page.ResumeLayout();
        }

        private void BuildDetails(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Details");
            var d = this.Details;
            if (d == null) {
                this.AddButton(flow, "Refresh", Ui.Glyph.Refresh).Click += (s, e) => { this.ReloadDetails(); this.ShowTask("Details"); };
                return;
            }
            var rows = new (string, string)[] {
                ("Format", d.Format),
                ("Type", d.Kind.ToString()),
                ("Virtual size", Ui.FormatSize(d.VirtualSize)),
                ("Size on disk", Ui.FormatSize(d.PhysicalSize)),
                ("Smallest safe size", Ui.FormatSize(d.SmallestSafeVirtualSize)),
                ("Fragmentation", d.FragmentationPercentage.HasValue ? d.FragmentationPercentage + " %" : ""),
                ("Block size", Ui.FormatSize(d.BlockSize)),
                ("Sector size (logical / physical)", string.Format(CultureInfo.CurrentCulture, "{0} / {1} bytes", d.LogicalSectorSize, d.PhysicalSectorSize)),
                ("4K aligned", d.Is4KAligned?.ToString() ?? ""),
                ("Identifier", d.Identifier?.ToString() ?? ""),
                ("Attached as", d.Attached switch { true => d.AttachedPath, false => "Not attached", null => "Unknown" }),
                ("Parent", string.Join(Environment.NewLine, d.ParentLocations) + ((d.ParentResolved == false) ? " (NOT FOUND)" : "")),
                ("Pending log", d.NeedsLogReplay ? "Yes - replay required" : "No"),
            };
            var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, this.Font.Height) };
            foreach (var (key, value) in rows.Where(r => !string.IsNullOrEmpty(r.Item2))) {
                table.Controls.Add(new Label { Text = key, AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, 2, this.Font.Height, 2) });
                table.Controls.Add(new TextBox { Text = value, ReadOnly = true, BorderStyle = BorderStyle.None, Width = this.Font.Height * 22, BackColor = this.BackColor, Multiline = value.Contains(Environment.NewLine), Height = this.Font.Height * (value.Count(c => c == '\n') + 1) });
            }
            flow.Controls.Add(table);
            var refresh = this.AddButton(flow, "Refresh", Ui.Glyph.Refresh);
            refresh.Click += (s, e) => { this.ReloadDetails(); this.ShowTask("Details"); };
        }

        private bool CanProtectVsux() {
            return !this.IsBusy
                && string.Equals(Path.GetExtension(this.FileName), ".vhdx", StringComparison.OrdinalIgnoreCase)
                && this.Details != null && this.Details.Format == "VHDX"
                && (this.Details.Kind == VirtualDiskKind.Fixed || this.Details.Kind == VirtualDiskKind.Dynamic)
                && this.Details.Attached == false && !this.Details.NeedsLogReplay;
        }

        private void BuildSoftProtection(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Soft protection (VSUX)");
            this.AddParagraph(flow, "Create a soft protected drive that asks for a password when you click Attach in VHD Studio. Ordinary virtual disk tools cannot open it while locked.");
            this.AddParagraph(flow, "The disk data stays unencrypted. Specialists and the standalone recovery tool can restore access without the password.", Ui.Muted);
            this.AddParagraph(flow, "Protection stores a small password record inside the VHDX and renames it to .vsux. The file travels by itself. Initial protection changes container metadata; later signature locking changes eight bytes. Make a full backup first.");
            this.AddParagraph(flow, "Use Detach && lock in VHD Studio when finished. It flushes and safely detaches the drive before locking, and refuses while files are open.");
            var run = this.AddButton(flow, "&Protect as VSUX…", Ui.Glyph.Shield);
            run.Name = "ProtectVsuxButton";
            run.AccessibleName = "Protect as VSUX (soft protected drive)";
            run.Enabled = this.CanProtectVsux();
            if (!run.Enabled) {
                this.AddParagraph(flow, "Choose a detached, standalone VHDX with no pending log to enable protection. Detach an attached image first; convert VHD files to VHDX.", Ui.Muted);
            }
            run.Click += (s, e) => this.ProtectVsux();
        }

        private void ProtectVsux() {
            if (this.IsBusy) { return; }
            this.ReloadDetails();
            if (!this.CanProtectVsux()) { this.ShowTask("Soft protection"); return; }
            var target = Path.ChangeExtension(this.FileName, ".vsux");
            if (File.Exists(target) || Directory.Exists(target)) {
                Medo.MessageBox.ShowError(this, "File already exists");
                return;
            }
            this.IsBusy = true;
            this.Page.Enabled = false;
            this.TaskList.Enabled = false;
            try {
                if (VsuxForm.RunOperation(this, "Protect", this.FileName, destination: target) == DialogResult.OK) {
                    this.ProtectedFileName = target;
                    this.IsBusy = false;
                    this.DialogResult = DialogResult.OK;
                    this.Close();
                }
            } finally {
                this.IsBusy = false;
                if (this.ProtectedFileName == null && !this.IsDisposed) {
                    this.Page.Enabled = true;
                    this.TaskList.Enabled = true;
                    this.ReloadDetails();
                    this.ShowTask("Soft protection");
                }
            }
        }

        private void BuildCompact(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Compact");
            this.AddParagraph(flow, "Returns unused space inside a dynamic or differencing disk to the host drive. Fixed disks cannot be compacted. The disk must be detached.");
            var aware = new RadioButton { Text = "Full compact (Windows file systems + zeroed blocks) - recommended", AutoSize = true, Checked = true };
            var zeroOnly = new RadioButton { Text = "Zeroed blocks only (Linux / WSL / Docker ext4 images; run 'fstrim' inside first)", AutoSize = true };
            var isWsl = this.LooksLikeWslImage();
            if (isWsl) { zeroOnly.Checked = true; }
            var wslShutdown = new CheckBox { Text = "Run 'wsl --shutdown' first (releases WSL and Docker Desktop images)", AutoSize = true, Checked = isWsl };
            flow.Controls.AddRange(new Control[] { aware, zeroOnly, wslShutdown });
            if (this.Details != null) {
                this.AddParagraph(flow, string.Format(CultureInfo.CurrentCulture, "Size on disk: {0} of {1} virtual.", Ui.FormatSize(this.Details.PhysicalSize), Ui.FormatSize(this.Details.VirtualSize)), Ui.Muted);
            }
            var backup = this.AddBackupOption(flow, this.FileName);
            var run = this.AddButton(flow, "Compact now", Ui.Glyph.Compact);
            void CheckState() => run.Enabled = this.Details?.Kind != VirtualDiskKind.Fixed &&
                (this.Details?.Attached == false || (isWsl && wslShutdown.Checked));
            wslShutdown.CheckedChanged += (_, _) => CheckState();
            CheckState();
            run.Click += (s, e) => {
                var before = this.Details?.PhysicalSize;
                var fsAware = aware.Checked;
                var shutdownWsl = wslShutdown.Checked;
                this.RunOperation(new Operation {
                    Title = "Compact", Verb = "Compacting", Cancellable = true, BackupOf = this.FileName, Backup = backup,
                    Summary = "Unused blocks inside the disk will be released and the file will shrink. Data inside the disk is not changed." + (shutdownWsl ? " WSL (and Docker Desktop) will be shut down first." : ""),
                    ShutdownWslFirst = shutdownWsl,
                    Action = (selection, progress, token) => VirtualDiskImage.Compact(this.FileName, fsAware, progress, token, selection),
                    OnSuccess = () => {
                        var after = new FileInfo(this.FileName).Length;
                        return (before.HasValue) ? string.Format(CultureInfo.CurrentCulture, "Compacted from {0} to {1} (saved {2}).", Ui.FormatSize(before.Value), Ui.FormatSize(after), Ui.FormatSize(Math.Max(0, before.Value - after))) : "Compact completed.";
                    },
                });
            };
        }

        private void BuildResize(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Resize");
            var isVhdx = VirtualDiskImage.IsVhdx(this.FileName) || (this.Details?.Format == "VHDX");
            this.AddParagraph(flow, isVhdx
                ? "Grow or shrink the virtual disk. A disk and its partition are separate: growing the disk adds unused space, which the partition can then be extended into. To shrink, first shrink the partition in Disk Manager, then shrink the file to the smallest safe size."
                : "VHD files can only grow. Convert to VHDX to be able to shrink. A disk and its partition are separate: growing the disk adds unused space, which the partition can then be extended into.");
            if (this.Details != null) {
                this.AddParagraph(flow, string.Format(CultureInfo.CurrentCulture, "Current size: {0}. Smallest safe size: {1}.", Ui.FormatSize(this.Details.VirtualSize), Ui.FormatSize(this.Details.SmallestSafeVirtualSize)), Ui.Muted);
            }
            if (this.Details?.Attached == true) { //attached: the partition can be extended right now, safely while in use
                (Storage.DiskInfo Disk, Storage.PartitionInfo Partition, long Gain)? extendable = null;
                try { extendable = Storage.PartitionExtender.FindExtendable(this.FileName); } catch (Exception ex) when (ex is System.Management.ManagementException || ex is InvalidOperationException || ex is UnauthorizedAccessException) { }
                if (extendable != null) {
                    var found = extendable.Value;
                    this.AddParagraph(flow, string.Format(CultureInfo.CurrentCulture, "⚠ {0} at the end of this disk is not used by any partition. {1} is {2}.", Ui.FormatSize(found.Gain), found.Partition.DisplayName, Ui.FormatSize(found.Partition.Size)), Ui.Danger);
                    var extendNow = this.AddButton(flow, "Extend " + found.Partition.DisplayName + " by " + Ui.FormatSize(found.Gain), Ui.Glyph.Resize);
                    extendNow.Enabled = !this.StrictMode;
                    if (this.StrictMode) { this.AddParagraph(flow, "Strict data safety blocks online extension because an attached image cannot be backed up here.", Ui.Muted); }
                    extendNow.Click += (s, e) => this.RunOperation(new Operation {
                        Title = "Extend partition", Verb = "Extending", Cancellable = false,
                        Summary = found.Partition.DisplayName + " will grow by " + Ui.FormatSize(found.Gain) + " into the unused space at the end of the disk. Its data stays where it is, and it can stay in use.",
                        Action = (_, p, t) => extendResult = Storage.PartitionExtender.ExtendOnline(Storage.StorageManager.Revalidate(found.Disk)),
                        OnSuccess = () => extendResult,
                    });
                }
            }
            var newSize = new RadioButton { Text = "New size:", AutoSize = true, Checked = true };
            var sizeBox = new TextBox { Width = this.Font.Height * 10, Text = (this.Details?.VirtualSize != null) ? Ui.FormatSize(this.Details.VirtualSize.Value * 2) : "" };
            var shrink = new RadioButton { Text = "Shrink to smallest safe size", AutoSize = true, Enabled = isVhdx };
            flow.Controls.AddRange(new Control[] { newSize, sizeBox, shrink });
            var extend = new CheckBox { Text = "After growing, extend the last partition to use the new space (recommended)", AutoSize = true, Checked = true, Margin = new Padding(0, this.Font.Height / 2, 0, 0) };
            flow.Controls.Add(extend);
            shrink.CheckedChanged += (s, e) => extend.Enabled = !shrink.Checked;
            var backup = this.AddBackupOption(flow, this.FileName);
            var run = this.AddButton(flow, "Resize now", Ui.Glyph.Resize);
            run.Click += (s, e) => {
                long size = 0;
                if (newSize.Checked && !Ui.TryParseSize(sizeBox.Text, out size)) { Medo.MessageBox.ShowWarning(this, "Size is not valid (e.g. 64 GB)."); return; }
                if (newSize.Checked && (this.Details?.VirtualSize != null) && (size < this.Details.VirtualSize) && (this.Details.SmallestSafeVirtualSize != null) && (size < this.Details.SmallestSafeVirtualSize)) {
                    Medo.MessageBox.ShowWarning(this, "The new size is below the smallest safe size. Shrink the partition first (Disk Manager), or choose 'Shrink to smallest safe size'.");
                    return;
                }
                var summary = (size == 0)
                    ? "The virtual disk will shrink to its smallest safe size (" + Ui.FormatSize(this.Details?.SmallestSafeVirtualSize) + "). Partitions are not changed; space after the last partition is removed."
                    : "The virtual disk will change from " + Ui.FormatSize(this.Details?.VirtualSize) + " to " + Ui.FormatSize(size) + ".";
                var grows = (size > 0) && ((this.Details?.VirtualSize == null) || (size > this.Details.VirtualSize));
                var extendAfter = grows && extend.Checked && extend.Enabled;
                if (size > 0) { summary += extendAfter ? " Afterwards the last partition is extended into the new space (the disk is attached briefly without a drive letter)." : " Partitions are not changed; extend the partition yourself to use the new space."; }
                var result = "";
                this.RunOperation(new Operation {
                    Title = "Resize", Verb = "Resizing", Cancellable = false, BackupOf = this.FileName, Backup = backup, Summary = summary,
                    Action = (selection, progress, token) => {
                        VirtualDiskImage.Resize(this.FileName, size, progress, selection);
                        if (extendAfter) {
                            try {
                                result = Storage.PartitionExtender.ExtendLastPartition(this.FileName);
                            } catch (Exception ex) when (ex is not (OutOfMemoryException or Storage.PartitionExtender.DetachFailureException)) {
                                result = "Automatic partition extension did not finish. " + ex.Message;
                            }
                        }
                    },
                    OnSuccess = () => "Disk resized to " + Ui.FormatSize(size == 0 ? this.Details?.SmallestSafeVirtualSize : size) + ". " + (extendAfter ? result : (size == 0 ? "" : "The partition was not changed; extend it to use the new space.")),
                });
            };
        }

        private string extendResult = "";

        private static bool SameState(VirtualDiskDetails a, VirtualDiskDetails b) {
            if ((a == null) || (b == null)) { return a == b; }
            return (a.Attached == b.Attached) && (a.AttachedPath == b.AttachedPath) && (a.VirtualSize == b.VirtualSize) && (a.PhysicalSize == b.PhysicalSize) && (a.NeedsLogReplay == b.NeedsLogReplay) && (a.ParentResolved == b.ParentResolved);
        }

        private void BuildConvert(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Convert");
            this.AddParagraph(flow, "Creates a new virtual disk with the same content. The original file is not changed. Choose the format with the file extension (.vhd or .vhdx).");
            var target = new TextBox { Width = this.Font.Height * 30, Text = SuggestConvertName(this.FileName) };
            var browse = new Button { Text = "Browse…", AutoSize = true };
            browse.Click += (s, e) => {
                using (var dialog = new SaveFileDialog { Filter = "Virtual disk (*.vhdx)|*.vhdx|Legacy virtual disk (*.vhd)|*.vhd", FileName = target.Text, OverwritePrompt = false }) {
                    if (dialog.ShowDialog(this) == DialogResult.OK) { target.Text = dialog.FileName; }
                }
            };
            var dynamic = new RadioButton { Text = "Dynamically expanding", AutoSize = true, Checked = this.Details?.Kind != VirtualDiskKind.Fixed };
            var fixedSize = new RadioButton { Text = "Fixed size (pre-allocated)", AutoSize = true, Checked = this.Details?.Kind == VirtualDiskKind.Fixed };
            var typePanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
            typePanel.Controls.AddRange(new Control[] { dynamic, fixedSize });

            flow.Controls.Add(new Label { Text = "Destination:", AutoSize = true });
            flow.Controls.Add(target);
            flow.Controls.Add(browse);
            flow.Controls.Add(typePanel);
            this.AddParagraph(flow, "The logical sector size is kept, so partitions and file systems stay readable.", Ui.Muted);
            var run = this.AddButton(flow, "Convert now", Ui.Glyph.Convert);
            run.Click += (s, e) => {
                var destination = target.Text.Trim();
                if (string.IsNullOrEmpty(destination) || string.Equals(Path.GetFullPath(destination), this.FileName, StringComparison.OrdinalIgnoreCase)) { Medo.MessageBox.ShowWarning(this, "Choose a different destination file."); return; }
                if (File.Exists(destination)) { Medo.MessageBox.ShowWarning(this, "Destination file already exists."); return; }
                var sectorSize = 0; //always the source's sector size
                var isFixed = fixedSize.Checked;
                this.RunOperation(new Operation {
                    Title = "Convert", Verb = "Converting", Cancellable = true, CreatesNewImage = true,
                    Summary = "A new " + (isFixed ? "fixed-size" : "dynamic") + " disk will be created at " + destination + ". The original file is only read, never changed.",
                    Action = (_, progress, token) => VirtualDiskImage.Convert(this.FileName, destination, isFixed, sectorSize, progress, token),
                    OnSuccess = () => "Created and verified " + destination + ".",
                });
            };
        }

        private void BuildDifferencing(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Create differencing disk");
            this.AddParagraph(flow, "Creates a child disk that records only changes. Attach the child to experiment safely; the parent stays untouched (do not modify or move the parent while children exist). Merge the child later to keep the changes, or delete it to discard them.");
            var target = new TextBox { Width = this.Font.Height * 30, Text = SuggestChildName(this.FileName) };
            flow.Controls.Add(new Label { Text = "Child file:", AutoSize = true });
            flow.Controls.Add(target);
            var protect = new CheckBox { Text = "Mark the parent read-only so it cannot be changed by accident (recommended)", AutoSize = true, Checked = true };
            var attach = new CheckBox { Text = "Open the child disk when done", AutoSize = true, Checked = true };
            flow.Controls.Add(protect);
            flow.Controls.Add(attach);
            var run = this.AddButton(flow, "Create child disk", Ui.Glyph.Branch);
            run.Click += (s, e) => {
                var child = target.Text.Trim();
                if (File.Exists(child)) { Medo.MessageBox.ShowWarning(this, "Child file already exists."); return; }
                var protectParent = protect.Checked;
                this.RunOperation(new Operation {
                    Title = "Create differencing disk", Verb = "Creating", Cancellable = false, CreatesNewImage = true,
                    Summary = "A new child disk will be created at " + child + "." + (protectParent ? " The parent file will be marked read-only." : " Warning: any later change to the parent will corrupt the child."),
                    Action = (_, progress, token) => VirtualDiskImage.CreateDifferencing(this.FileName, child, protectParent),
                    OnSuccess = () => {
                        if (attach.Checked) { Process.Start(new ProcessStartInfo(Environment.ProcessPath, Ui.Quote(child)) { UseShellExecute = false }); }
                        return "Created " + child + ".";
                    },
                });
            };
        }

        private const string DependencyScope = "Checks the image and parent folders and the local folders of recent and startup images. Subfolders and other locations can contain additional dependent disks. Check those before proceeding.";
        private readonly HashSet<string> DependencyFolders = new(StringComparer.OrdinalIgnoreCase);

        private void AddDependencyFolders(FlowLayoutPanel flow) {
            this.AddParagraph(flow, DependencyScope, Ui.Muted);
            if (!Ui.IsElevated) { return; }
            var add = this.AddButton(flow, "Include another folder…", Ui.Glyph.Branch);
            var list = new Label { AutoSize = true, UseMnemonic = false, MaximumSize = flow.MaximumSize, Text = string.Join(Environment.NewLine, this.DependencyFolders) };
            flow.Controls.Add(list);
            add.Click += (s, e) => {
                using var dialog = new FolderBrowserDialog { Description = "Include this local folder in dependency checks", UseDescriptionForTitle = true, ShowNewFolderButton = false };
                if (dialog.ShowDialog(this) != DialogResult.OK) { return; }
                var path = dialog.SelectedPath;
                if (path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)).DriveType is not (DriveType.Fixed or DriveType.Removable)) {
                    Medo.MessageBox.ShowWarning(this, "Choose a folder on a local disk.");
                    return;
                }
                this.DependencyFolders.Add(path.TrimEnd('\\') + "\\");
                list.Text = string.Join(Environment.NewLine, this.DependencyFolders);
            };
        }

        internal static string[] KnownImages() {
            var recent = new Medo.Configuration.RecentFiles().Items.Select(entry => entry.FileName);
            return ServiceSettings.AutoAttachVhdList.Select(entry => entry.FileName).Concat(recent)
                .Where(path => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
                    && Path.GetExtension(path).ToLowerInvariant() is ".vhd" or ".vhdx" or ".avhd" or ".avhdx"
                    && new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Network)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private VirtualDiskImage.DependencyScan ReviewDependencies(string parent) {
            if (!Ui.IsElevated) { return null; } // RunOperation prompts to restart before confirming.
            VirtualDiskImage.DependencyScan scan = null;
            bool protectedParent = false;
            using var wait = new ServiceWaitForm("Checking for dependent disks…", () => {
                if (parent != null) {
                    VirtualDiskImage.RequireDetached(VirtualDiskImage.GetDetails(parent));
                    protectedParent = (File.GetAttributes(parent) & FileAttributes.ReadOnly) != 0;
                }
                scan = VirtualDiskImage.ScanDependents(this.FileName, KnownImages().Concat(this.DependencyFolders), parent);
            }, "Could not check disk dependencies. No changes were made.");
            if (wait.ShowDialog(this) != DialogResult.OK) { return null; }
            if (!protectedParent && scan.Dependents.Count + scan.Siblings.Count + scan.Unreadable.Count == 0) { return scan; }

            var blocked = protectedParent || scan.Dependents.Count > 0;
            var text = scan.Dependents.Count > 0 ? "This image has dependent disks. Resolve them before changing this image." :
                protectedParent ? "The parent is protected. Check for other children first. To allow a merge, deliberately clear Read-only on the parent in Explorer and try again." :
                "Check these results carefully. Continuing can make other disks unusable.";
            using var review = new Form {
                Text = "Review dependent disks", Font = this.Font, StartPosition = FormStartPosition.CenterParent,
                Size = new Size(this.Font.Height * 38, this.Font.Height * 23), Padding = new Padding(this.Font.Height), MinimizeBox = false,
            };
            var results = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
            results.Lines = new[] { text, "", DependencyScope, "" }
                .Concat(scan.Dependents.Select(path => "Depends on this image — " + path))
                .Concat(scan.Siblings.Select(path => "Will stop working after merge — " + path))
                .Concat(scan.Unreadable.Select(path => "Could not check — " + path)).ToArray();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
            var cancel = new Button { Text = blocked ? "Close" : "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            buttons.Controls.Add(cancel);
            if (!blocked) { buttons.Controls.Add(new Button { Text = "Continue to confirmation", DialogResult = DialogResult.OK, AutoSize = true }); }
            review.CancelButton = review.AcceptButton = cancel;
            review.Controls.Add(results);
            review.Controls.Add(buttons);
            return review.ShowDialog(this) == DialogResult.OK ? scan : null;
        }

        private static string DependencyWarning(VirtualDiskImage.DependencyScan scan) =>
            (scan?.Siblings.Count > 0 ? $"\nThe merge will invalidate {scan.Siblings.Count} other known child disk(s)." : "") +
            (scan?.Unreadable.Count > 0 ? $"\nThe dependency check was incomplete. {scan.Unreadable.Count} file(s) or folder(s) could not be checked." : "");

        private void BuildMerge(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Merge into parent");
            if (this.Details?.Kind != VirtualDiskKind.Differencing) {
                this.AddParagraph(flow, "This is not a differencing disk, so there is nothing to merge.", Ui.Muted);
                return;
            }
            this.AddParagraph(flow, "Writes all changes from this child disk into its parent. Afterwards the child is no longer needed and can be deleted. Other children of the same parent become invalid.");
            this.AddParagraph(flow, "Parent: " + string.Join(", ", this.Details.ParentLocations), Ui.Muted);
            var parentFile = this.Details.ParentLocations.FirstOrDefault();
            this.AddDependencyFolders(flow);
            var deleteChild = new CheckBox { Text = "Move this child file to the Recycle Bin after a successful merge", AutoSize = true };
            flow.Controls.Add(deleteChild);
            var backup = (parentFile != null) ? this.AddBackupOption(flow, parentFile, "parent") : null;
            var run = this.AddButton(flow, "Merge now", Ui.Glyph.Merge);
            run.Enabled = (parentFile != null) && (this.Details.ParentResolved != false);
            run.Click += (s, e) => {
                var delete = deleteChild.Checked;
                var review = this.ReviewDependencies(parentFile);
                if (Ui.IsElevated && review == null) { return; }
                this.RunOperation(new Operation {
                    Title = "Merge", Verb = "Merging", Cancellable = false, BackupOf = parentFile, Backup = backup, TypedConfirmation = "Merge",
                    Summary = "All changes in this child disk will be written permanently into the parent " + parentFile + ". Any other differencing disks based on the same parent will stop working." + DependencyWarning(review),
                    Parent = parentFile,
                    Action = (selection, progress, token) => VirtualDiskImage.MergeIntoParent(this.FileName, progress, selection, review),
                    RecycleMergedChild = delete,
                    OnSuccess = () => "Merged into parent. The child disk is no longer needed.",
                });
            };
        }

        private void BuildRepair(FlowLayoutPanel flow) {
            this.AddHeading(flow, "Repair");

            string plainProblem = null;
            try { plainProblem = PlainFile.GetProblem(this.FileName); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (plainProblem != null && !this.HasPendingLog) {
                this.AddSubheading(flow, "Make usable as a virtual disk");
                this.AddParagraph(flow, "Windows cannot use this file as a virtual disk because " + plainProblem + " (usually inherited from a compressed or encrypted folder). This stores the file normally again, like 'compact /u'. The content does not change; large files take a while.", Ui.Danger);
                var makePlain = this.AddButton(flow, "Make usable", Ui.Glyph.Repair);
                makePlain.Enabled = !this.StrictMode;
                if (this.StrictMode) { this.AddParagraph(flow, "Strict data safety blocks changing the original storage attributes here. Create a verified full copy in an unencrypted folder.", Ui.Muted); }
                makePlain.Click += (s, e) => this.RunOperation(new Operation {
                    Title = "Make usable as a virtual disk", Verb = "Converting storage",
                    Summary = "The file will be stored uncompressed, unencrypted and not sparse. Its content stays exactly the same.",
                    Action = (_, p, t) => {
                        if (VirtualDiskImage.IsAttached(this.FileName)) { throw new InvalidOperationException("Detach the image before changing its storage attributes."); }
                        MaintenanceSelection.RequireCleanSession(this.FileName);
                        PlainFile.MakePlain(this.FileName);
                    },
                    OnSuccess = () => "The file can now be used as a virtual disk.",
                });
            }

            if (this.Details == null && !this.HasPendingLog) { return; }
            this.AddSubheading(flow, "Replay log");
            this.AddParagraph(flow, "A VHDX that was not closed cleanly (crash, power loss) keeps a log that must be replayed before Windows will open it, often reported as \"Access denied\". Replaying opens the file read/write once.");
            if (this.HasPendingLog) {
                this.AddParagraph(flow, "The backup keeps the exact pre-repair bytes, including the pending log. Windows may need to replay that log before the copy can be opened.", Ui.Danger);
            } else if (this.Details != null) {
                this.AddParagraph(flow, "No pending log.", Ui.Teal);
            }
            var replayBackup = this.AddBackupOption(flow, this.FileName);
            var replay = this.AddButton(flow, "Replay log", Ui.Glyph.Repair);
            replay.Enabled = this.HasPendingLog;
            replay.Click += (s, e) => this.RunOperation(new Operation {
                Title = "Replay log", Verb = "Replaying", BackupOf = this.FileName, Backup = replayBackup,
                Summary = "Windows will replay pending VHDX metadata updates in the original file. Keep the drive connected.",
                ReplayLog = true,
                OnSuccess = () => "Log replayed. The disk can be attached again.",
            });
            if (this.HasPendingLog) { return; }

            this.AddSubheading(flow, "Fix parent path");
            this.AddParagraph(flow, "Re-links a differencing disk whose parent was moved or renamed (like Set-VHD -ParentPath).");
            this.AddParagraph(flow, "The selected file is verified to be the real parent; on a mismatch nothing is changed.", Ui.Muted);
            var parentBackup = this.AddBackupOption(flow, this.FileName);
            parentBackup.Enabled = false; //mandatory for this operation
            var fixParent = this.AddButton(flow, "Choose new parent…", Ui.Glyph.Branch);
            fixParent.Enabled = ((this.Details == null) || (this.Details.Kind == VirtualDiskKind.Differencing)) && parentBackup.Checked;
            if (!parentBackup.Checked) { this.AddParagraph(flow, "A backup is required for this repair; free up space first.", Ui.Danger); }
            fixParent.Click += (s, e) => {
                using (var dialog = new OpenFileDialog { Filter = "Virtual disks (*.vhd; *.vhdx; *.avhd; *.avhdx)|*.vhd;*.vhdx;*.avhd;*.avhdx|All files (*.*)|*.*" }) {
                    if (dialog.ShowDialog(this) != DialogResult.OK) { return; }
                    var parent = dialog.FileName;
                    this.RunOperation(new Operation {
                        Title = "Fix parent path", Verb = "Updating", BackupOf = this.FileName, Backup = parentBackup,
                        Summary = "This disk will be linked to " + parent + ". Only the parent reference inside this file changes.",
                        Parent = parent,
                        Action = (selection, p, t) => VirtualDiskImage.SetParentPath(this.FileName, parent, selection),
                        OnSuccess = () => "Parent set to " + parent + " and the chain verified.",
                    });
                }
            };

            this.AddSubheading(flow, "Reset disk identifier");
            this.AddParagraph(flow, "Gives the disk a new unique ID. Use this when two copies of the same disk cannot be attached at the same time. Differencing children of this disk will stop working.");
            this.AddDependencyFolders(flow);
            var resetBackup = this.AddBackupOption(flow, this.FileName);
            var reset = this.AddButton(flow, "Reset identifier…", Ui.Glyph.Refresh);
            reset.Click += (s, e) => {
                var review = this.ReviewDependencies(null);
                if (Ui.IsElevated && review == null) { return; }
                Guid newId = Guid.Empty;
                this.RunOperation(new Operation {
                    Title = "Reset identifier", Verb = "Updating", BackupOf = this.FileName, Backup = resetBackup, TypedConfirmation = "Reset",
                    Summary = "This disk gets a new unique identifier. Existing differencing disks based on it will no longer open." + DependencyWarning(review),
                    Action = (selection, p, t) => newId = VirtualDiskImage.ResetIdentifier(this.FileName, selection, review),
                    OnSuccess = () => "New identifier: " + newId + ".",
                });
            };

            this.AddSubheading(flow, "File system");
            this.AddParagraph(flow, "To check or repair the file system inside the disk, attach it and use Disk Manager → Partition → Check / Repair file system.");
        }

        #endregion


        #region Running

        /// <summary>
        /// Everything that changes a disk goes through one path: preconditions, explicit confirmation,
        /// optional verified backup, the operation, and an audit log entry.
        /// </summary>
        internal sealed class Operation {
            public string Title;
            public string Verb;
            public string Summary;
            public string BackupOf;              //file changed in place; null if nothing existing is modified
            public CheckBox Backup;
            public string Parent;
            public bool RecycleMergedChild;
            public bool ShutdownWslFirst;
            public bool ReplayLog;
            public bool CreatesNewImage;
            public bool Cancellable;             //only operations that are safe to interrupt
            public string TypedConfirmation;     //high-impact operations require typing this word
            public Action<MaintenanceSelection, IProgress<VirtualDiskProgress>, CancellationToken> Action;
            public Func<string> OnSuccess;

            internal void CheckBackup(bool strict, bool hasBackup) {
                if (strict && (!this.CreatesNewImage || this.BackupOf != null || this.ReplayLog) && !hasBackup) {
                    throw new InvalidOperationException("Strict data safety requires a verified full backup before this operation. No image change was started.");
                }
            }

            internal void Execute(MaintenanceSelection selection, VirtualDiskBackup.PendingLogReplay replay,
                                  IProgress<VirtualDiskProgress> progress, CancellationToken token) {
                // Honor a final Cancel from the backup phase before suppressing cancellation for a native write.
                token.ThrowIfCancellationRequested();
                // Policy can change while the dialog is open. Only an actual, still-protected
                // verified copy counts, never the state of the checkbox.
                this.CheckBackup(StrictSafety.Enabled, this.ReplayLog ? replay?.HasVerifiedBackup == true : selection?.HasVerifiedBackup == true);
                if (this.ReplayLog) { replay.Replay(); return; }
                if (this.BackupOf != null && selection == null) { throw new InvalidOperationException("No image was confirmed for this operation."); }
                this.Action(selection, progress, this.Cancellable ? token : CancellationToken.None);
            }
        }

        private async void RunOperation(Operation op) {
            if (!Ui.IsElevated) {
                if (Medo.MessageBox.ShowQuestion(this, op.Title + " requires administrator rights.\n\nRestart maintenance as administrator?", MessageBoxButtons.YesNo) == DialogResult.Yes) {
                    this.Elevate(this.TaskList.SelectedItem as string);
                }
                return;
            }
            if (this.IsBusy) { return; }

            var strict = StrictSafety.Enabled;
            var makeBackup = op.BackupOf != null && (strict || op.Backup?.Checked == true);
            VirtualDiskBackup.PendingLogReplay pending = null;
            MaintenanceSelection images = null;
            try {
                op.CheckBackup(strict, makeBackup);
                if (op.ReplayLog) {
                    pending = new VirtualDiskBackup.PendingLogReplay(this.FileName);
                } else if (op.BackupOf != null) {
                    if (!op.ShutdownWslFirst) { VirtualDiskImage.RequireDetached(VirtualDiskImage.GetDetails(this.FileName)); }
                    images = new MaintenanceSelection(this.FileName, op.Parent, waitForShutdown: op.ShutdownWslFirst);
                    VerifyMergeSelection?.Invoke(this.FileName, op.Parent);
                } else if (VhdxHeader.NeedsLogReplay(this.FileName)) {
                    Medo.MessageBox.ShowWarning(this, "This VHDX now has a pending log. Use Repair → Replay log before other operations.");
                    return;
                }
            } catch (Exception error) {
                images?.Dispose();
                Medo.MessageBox.ShowError(this, "Could not verify the selected image. No changes were made.\n\n" + error.Message);
                return;
            }
            using var replay = pending;
            using var selection = images;
            var backupPath = makeBackup ? VirtualDiskBackup.GetDefaultBackupPath(op.BackupOf) : null;
            bool resumable = false, resume = false;
            try {
                resumable = makeBackup && VirtualDiskBackup.CanResume(op.BackupOf);
                if (resumable) {
                    var choice = CopyDestination.Choose(this, backupPath, "Verified maintenance backup",
                        (strict ? "Strict data safety requires a full backup. " : "") +
                        "Choose a local drive for the backup of " + op.BackupOf + ". You can pause before the disk change starts.");
                    if (choice == null) { return; }
                    backupPath = choice.Path;
                    resume = choice.Resume;
                    using var location = PathGuard.Open(Path.GetDirectoryName(backupPath), directory: true, rejectHardLinks: false);
                    if (new DriveInfo(Path.GetPathRoot(location.FinalPath)).DriveType is not (DriveType.Fixed or DriveType.Removable)) {
                        throw new IOException("Choose a local backup drive.");
                    }
                } else if (makeBackup && strict) {
                    using var folder = new FolderBrowserDialog {
                        Description = "Choose a local folder for the full backup", UseDescriptionForTitle = true,
                    };
                    if (folder.ShowDialog(this) != DialogResult.OK) { return; }
                    using var location = PathGuard.Open(folder.SelectedPath, directory: true, rejectHardLinks: false);
                    backupPath = Path.Combine(location.FinalPath, Path.GetFileName(backupPath));
                }
                if (makeBackup && !resume && !VirtualDiskBackup.HasRoomFor(op.BackupOf, backupPath, out var required, out var free)) {
                    throw new IOException("Choose another folder. The backup needs " + Ui.FormatSize(required) + " and only " + Ui.FormatSize(free) + " is available.");
                }
                if (makeBackup && !CopyPreflight.Confirm(this, op.BackupOf, backupPath)) { return; }
            } catch (Exception error) {
                Medo.MessageBox.ShowError(this, "Could not confirm the backup destination. No changes were made.\n\n" + error.Message);
                return;
            }
            var message = op.Summary + "\n\n";
            if (op.BackupOf != null) {
                message += !makeBackup ? "⚠ No backup will be made. If something goes wrong, the original cannot be recovered."
                    : (resume ? "The saved bytes will be checked and the backup resumed and verified first.\n"
                              : "A verified backup will be created first.\n") + backupPath;
                message += "\n\n";
                if (makeBackup && op.ReplayLog) { message += "The backup checksum must match the original. The copy retains the pending log and may require replay before Windows can open it.\n\n"; }
            }
            if (!op.Cancellable && (op.BackupOf != null)) { message += "Once the disk change starts, it cannot be interrupted. Do not shut down or put the computer to sleep.\n\n"; }
            message += "Continue?";
            using (var confirm = new Storage.PromptForm(op.Title, message, null, destructive: (op.BackupOf != null) && !makeBackup)) {
                if (op.TypedConfirmation != null) { confirm.RequireTyping(op.TypedConfirmation); }
                if (confirm.ShowDialog(this) != DialogResult.OK) { return; }
            }

            this.IsBusy = true;
            using var cancellation = new CancellationTokenSource();
            this.Cancellation = cancellation;
            this.Page.Enabled = false;
            this.TaskList.Enabled = false;
            this.Progress.Visible = true;
            this.Progress.Style = ProgressBarStyle.Marquee;
            this.ProgressText.ForeColor = Ui.Muted;
            Medo.Windows.Forms.TaskbarProgress.DefaultOwner = this;
            Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Indeterminate);
            var verb = op.Verb;
            var progress = new Progress<VirtualDiskProgress>(p => {
                if (p.Total <= 0 || this.Cancellation != cancellation || (p.Phase != null && verb != "Backing up")) { return; }
                this.Progress.Style = ProgressBarStyle.Continuous;
                this.Progress.Value = p.Percentage;
                var label = p.Phase == "Checking saved data" ? p.Phase :
                    ((verb == "Backing up") && (p.Current > p.Total / 2)) ? "Verifying backup" : verb;
                this.ProgressText.Text = label + " " + p.Percentage.ToString(CultureInfo.CurrentCulture) + " %";
                Medo.Windows.Forms.TaskbarProgress.SetPercentage(p.Percentage);
            });
            var token = this.Cancellation.Token;
            var auditTarget = this.FileName;
            var backupDone = false;
            string receiptWarning = null;
            try {
                op.CheckBackup(StrictSafety.Enabled, makeBackup); // the policy may have changed during confirmation
                if (op.ShutdownWslFirst) {
                    this.ProgressText.Text = "Waiting for WSL to shut down…";
                    await Task.Run(() => {
                        WslCleanup.ShutDown();
                        selection.LockImages();
                        VirtualDiskImage.RequireDetached(VirtualDiskImage.GetDetails(this.FileName));
                    });
                }
                if (makeBackup) {
                    verb = "Backing up";
                    this.CancelTaskButton.Text = resumable ? "Pause backup" : "Cancel";
                    this.ShowCancel(true);
                    this.ProgressText.Text = verb + "…";
                    AuditLog.Started("Backup", op.BackupOf, backupPath);
                    bool ConfirmTail(string path, long bytes) => CopyDestination.ConfirmTail(this, path, bytes);
                    void RecordHash(string digest) {
                        if (!RecoveryCenter.RecordMaintenance(op.BackupOf, backupPath, digest)) {
                            receiptWarning = "The backup checksum matched, but the local verification receipt could not be saved. Keep this SHA-256 checksum for later comparison.\n\n"
                                + backupPath + "\n\n" + digest;
                        }
                    }
                    await Task.Run(() => {
                        if (replay != null) { replay.CreateBackup(backupPath, progress, token, resume, ConfirmTail, RecordHash); }
                        else { selection.CreateBackup(op.BackupOf, backupPath, progress, token, resume, ConfirmTail, RecordHash); }
                    });
                    backupDone = true;
                    if (receiptWarning != null) {
                        Medo.MessageBox.ShowWarning(this, receiptWarning);
                        receiptWarning = null;
                    }
                    token.ThrowIfCancellationRequested();
                }

                verb = op.Verb;
                this.CancelTaskButton.Text = "Cancel";
                this.ShowCancel(op.Cancellable);
                this.Progress.Style = ProgressBarStyle.Marquee;
                this.ProgressText.Text = verb + "…";
                AuditLog.Started(op.Title, auditTarget, op.Summary);
                await Task.Run(() => op.Execute(selection, replay, progress, token));
                AuditLog.Succeeded(op.Title, auditTarget, backupDone ? "backup: " + backupPath : null);

                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.NoProgress);
                var result = op.RecycleMergedChild ? RecycleMergedChild(this.FileName, selection) : op.OnSuccess();
                this.ProgressText.Text = result + (backupDone ? " Backup: " + Path.GetFileName(backupPath) : "");
                this.ProgressText.ForeColor = Ui.Teal;
                if (backupDone && op.ReplayLog) {
                    Medo.MessageBox.ShowInformation(this, "Windows replayed the log on the original image. The verified backup still contains the pending log. Keep it until you have checked the disk.\n\n" + backupPath);
                }
            } catch (OperationCanceledException) {
                AuditLog.Failed(op.Title, auditTarget, new OperationCanceledException("Cancelled by user."));
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.NoProgress);
                this.ProgressText.Text = op.Title + " was cancelled.";
                if (backupDone) {
                    Medo.MessageBox.ShowInformation(this, this.ProgressText.Text + " Your verified backup was retained."
                        + (op.ReplayLog ? " The copy still contains the pending log." : "") + "\n\n" + backupPath);
                } else if (resumable && File.Exists(backupPath + ".partial") && File.Exists(backupPath + ".partial.resume")) {
                    this.ProgressText.Text = "Backup paused. " + op.Title + " did not start.";
                    Medo.MessageBox.ShowInformation(this, CopyDestination.PauseMessage(backupPath));
                }
            } catch (Exception ex) {
                AuditLog.Failed(op.Title, auditTarget, ex);
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Error);
                this.ProgressText.Text = ex is Storage.PartitionExtender.DetachFailureException
                    ? "Disk resized. Safe detach was not confirmed." : op.Title + " failed.";
                this.ProgressText.ForeColor = Ui.Danger;
                var text = this.ProgressText.Text + "\n\n" + ex.Message;
                if (receiptWarning != null) { text += "\n\n" + receiptWarning; }
                if (backupDone) { text += "\n\nYour verified backup is at:\n" + backupPath + "\n\nKeep it until you have checked the disk."; }
                if (backupDone && op.ReplayLog) { text += " The backup still contains the pending log."; }
                Medo.MessageBox.ShowError(this, text);
            } finally {
                this.Cancellation = null;
                this.IsBusy = false;
                this.Progress.Visible = false;
                this.ShowCancel(false);
                this.Page.Enabled = true;
                this.TaskList.Enabled = VerifyMergeSelection == null;
                this.ReloadDetails();
                var current = this.TaskList.SelectedItem as string;
                var status = this.ProgressText.Text;
                var color = this.ProgressText.ForeColor;
                this.ShowTask(current);
                this.ProgressText.Text = status;
                this.ProgressText.ForeColor = color;
            }
        }

        private void ShowCancel(bool visible) {
            this.CancelTaskButton.Visible = visible;
            this.CancelTaskButton.Enabled = visible;
        }

        /// <summary>
        /// Offers a verified backup of a file that an operation changes in place. Checked whenever there is room for it.
        /// </summary>
        private CheckBox AddBackupOption(FlowLayoutPanel flow, string fileToBackUp, string what = null) {
            var check = new CheckBox { AutoSize = true, MaximumSize = new Size(this.Font.Height * 36, 0), Margin = new Padding(0, this.Font.Height / 2, 0, 0) };
            if (this.StrictMode) {
                check.Text = "Verified full backup of the " + (what ?? "file") + " required. Choose its destination before confirming.";
                check.Checked = true;
                check.Enabled = false;
                flow.Controls.Add(check);
                return check;
            }
            try {
                var size = new FileInfo(fileToBackUp).Length;
                if (VirtualDiskBackup.CanResume(fileToBackUp)) {
                    check.Text = "Create or resume a verified backup of the " + (what ?? "file") + " first (recommended, " + Ui.FormatSize(size) + "). Choose a local destination before confirming.";
                    check.Checked = true;
                    flow.Controls.Add(check);
                    return check;
                }
                var hasRoom = VirtualDiskBackup.HasRoomFor(fileToBackUp, fileToBackUp, out _, out var available);
                check.Text = string.Format(CultureInfo.CurrentCulture, "Create a verified backup of the {0} first (recommended, {1}; {2} free)", what ?? "file", Ui.FormatSize(size), Ui.FormatSize(available));
                check.Checked = hasRoom;
                check.Enabled = hasRoom;
                if (!hasRoom) { check.Text += " - not enough free space; copy the file elsewhere manually before continuing."; check.ForeColor = Ui.Danger; }
            } catch (IOException) {
                check.Text = "Create a verified backup first (file not accessible)";
                check.Enabled = false;
            }
            flow.Controls.Add(check);
            return check;
        }

        /// <summary>
        /// Moves a file to the Recycle Bin. Refuses for locations without a Recycle Bin instead of deleting permanently.
        /// </summary>
        private static string RecycleMergedChild(string fileName, MaintenanceSelection selection) {
            try {
                var root = Path.GetPathRoot(Path.GetFullPath(fileName));
                if (root.StartsWith(@"\\", StringComparison.Ordinal) || (new DriveInfo(root).DriveType != DriveType.Fixed)) {
                    throw new IOException("its location has no Recycle Bin. Delete it manually once you have verified the parent.");
                }
                selection.ReleaseForRecycle(fileName);
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(fileName, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                AuditLog.Succeeded("Recycle merged child", fileName);
                return "Merged. The child disk was moved to the Recycle Bin.";
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception) {
                return "Merged into parent. Could not recycle the child. " + ex.Message;
            }
        }
        private void ReloadDetails() {
            this.HasPendingLog = VhdxHeader.NeedsLogReplay(this.FileName);
            if (this.HasPendingLog) {
                this.Details = null;
                return;
            }
            try {
                this.Details = VirtualDiskImage.GetDetails(this.FileName);
                this.HasPendingLog = this.Details.NeedsLogReplay;
            } catch (Exception ex) {
                this.Details = null;
                this.ProgressText.Text = ex.Message;
                this.ProgressText.ForeColor = Ui.Danger;
            }
        }

        private void Elevate(string task) {
            if (Ui.RunElevated("/Maintain " + Ui.Quote(this.FileName) + " /Task=" + task, wait: false)) {
                this.DialogResult = DialogResult.Retry;
                this.Close();
            }
        }

        private bool LooksLikeWslImage() {
            var name = this.FileName.ToLowerInvariant();
            return name.EndsWith("ext4.vhdx", StringComparison.Ordinal) || name.Contains(@"\docker\") || name.Contains("docker_data") || name.Contains(@"\packages\canonical") || name.Contains(@"\wsl\");
        }

        private static string SuggestConvertName(string fileName) {
            var directory = Path.GetDirectoryName(fileName);
            var name = Path.GetFileNameWithoutExtension(fileName);
            var extension = VirtualDiskImage.IsVhdx(fileName) ? ".vhd" : ".vhdx";
            return Path.Combine(directory, name + extension);
        }

        private static string SuggestChildName(string fileName) {
            var directory = Path.GetDirectoryName(fileName);
            var name = Path.GetFileNameWithoutExtension(fileName);
            var extension = VirtualDiskImage.IsVhdx(fileName) ? ".avhdx" : ".avhd";
            return Path.Combine(directory, name + "_" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + extension);
        }

        #endregion


        #region Layout helpers

        private void AddHeading(FlowLayoutPanel flow, string text) {
            flow.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font(this.Font.FontFamily, this.Font.Size * 1.35f, FontStyle.Bold), ForeColor = Ui.AccentDark, Margin = new Padding(0, 0, 0, this.Font.Height / 2) });
        }

        private void AddSubheading(FlowLayoutPanel flow, string text) {
            flow.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font(this.Font, FontStyle.Bold), Margin = new Padding(0, this.Font.Height, 0, 2) });
        }

        private void AddParagraph(FlowLayoutPanel flow, string text, Color? color = null) {
            flow.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(this.Font.Height * 36, 0), ForeColor = color ?? SystemColors.ControlText, Margin = new Padding(0, 0, 0, this.Font.Height / 2) });
        }

        private Button AddButton(FlowLayoutPanel flow, string text, char glyph) {
            var size = Ui.ScaledIconSize(this);
            var button = new Button {
                Text = "  " + text, AutoSize = true, Image = Ui.GetGlyph(glyph, size, Ui.Accent), ImageAlign = ContentAlignment.MiddleLeft,
                TextImageRelation = TextImageRelation.ImageBeforeText, Padding = new Padding(this.Font.Height / 2, 2, this.Font.Height / 2, 2), Margin = new Padding(0, this.Font.Height / 2, 0, this.Font.Height / 2),
            };
            flow.Controls.Add(button);
            return button;
        }

        private void TaskList_DrawItem(object sender, DrawItemEventArgs e) {
            if (e.Index < 0) { return; }
            var selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? Ui.Accent : Ui.AccentSoft)) { e.Graphics.FillRectangle(back, e.Bounds); }
            var task = (string)this.TaskList.Items[e.Index];
            var glyph = task switch {
                "Details" => Ui.Glyph.Info, "Soft protection" => Ui.Glyph.Shield, "Compact" => Ui.Glyph.Compact, "Resize" => Ui.Glyph.Resize, "Convert" => Ui.Glyph.Convert,
                "Differencing" => Ui.Glyph.Branch, "Merge" => Ui.Glyph.Merge, _ => Ui.Glyph.Repair,
            };
            var size = Ui.ScaledIconSize(this);
            var color = selected ? Color.White : Ui.AccentDark;
            using (var icon = Ui.GetGlyph(glyph, size, color)) {
                e.Graphics.DrawImage(icon, e.Bounds.Left + this.Font.Height / 2, e.Bounds.Top + (e.Bounds.Height - size) / 2);
            }
            var textBounds = new Rectangle(e.Bounds.Left + this.Font.Height + size, e.Bounds.Top, e.Bounds.Width - size - this.Font.Height, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, task == "Differencing" ? "Differencing disk" : task, this.Font, textBounds, color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }

        #endregion

    }
}
