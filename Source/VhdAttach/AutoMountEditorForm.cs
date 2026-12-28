using System;
using System.Drawing;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal sealed class AutoMountEditorForm : Form {
        internal AutoMountEditorForm(ListViewVhdItem item) {
            Text = "Edit startup auto-mount";
            Font = SystemFonts.MessageBoxFont;
            ShowIcon = ShowInTaskbar = MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var unit = Font.Height;
            var width = 32 * unit;
            var elevated = Ui.IsElevated;
            var table = new TableLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Padding = new Padding(unit),
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width - 7 * unit));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 7 * unit));
            Controls.Add(table);

            void Row(Control control) {
                table.Controls.Add(control);
                table.SetColumnSpan(control, 2);
            }
            Label Caption(string text) => new() {
                Text = text, AutoSize = true, MaximumSize = new Size(width - 6, 0),
                ForeColor = Ui.Muted, Margin = new Padding(3, unit / 2, 3, 3),
            };

            Row(Caption("Image"));
            Row(new TextBox { Text = item.FileName, ReadOnly = true, TabStop = false, Dock = DockStyle.Fill, AccessibleName = "Image" });
            var readOnly = new CheckBox {
                Text = "Attach &read-only", Checked = item.IsReadOnly, Enabled = !item.IsIso, AutoSize = true,
            };
            Row(readOnly);

            Row(Caption("&Mount location"));
            var location = new ComboBox {
                DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Mount location",
            };
            location.Items.AddRange(["Automatic drive letter", "No drive letter", "First volume in an empty local folder"]);
            location.SelectedIndex = (int)item.MountTarget;
            Row(location);
            var folder = new TextBox { Text = item.MountFolder, Dock = DockStyle.Fill, AccessibleName = "Mount folder" };
            var browse = new Button { Text = "&Browse…", AutoSize = true, Dock = DockStyle.Fill };
            browse.Click += (_, _) => {
                using var picker = new FolderBrowserDialog {
                    Description = "Select an existing empty folder on a local drive", UseDescriptionForTitle = true,
                    ShowNewFolderButton = false,
                };
                if (picker.ShowDialog(this) == DialogResult.OK) { folder.Text = picker.SelectedPath; }
            };
            table.Controls.Add(folder);
            table.Controls.Add(browse);
            var guidance = Caption("");
            Row(guidance);

            Row(Caption($"Retry &delay in seconds (0 for automatic, 1–{FileWithOptions.MaxRetryDelaySeconds} for a fixed delay)"));
            var delay = new NumericUpDown {
                Maximum = FileWithOptions.MaxRetryDelaySeconds, Value = item.RetryDelaySeconds,
                Width = unit * 6, AccessibleName = "Retry delay in seconds",
            };
            Row(delay);
            Row(Caption("Last startup result for this path"));
            Row(new TextBox {
                Text = item.LastStartup, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                Height = 4 * unit, Dock = DockStyle.Fill, AccessibleName = "Last startup result",
            });
            var saveHint = Caption("Click OK in Options to save changes for the next startup.");
            Row(saveHint);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK", AutoSize = true };
            buttons.Controls.AddRange([cancel, ok]);
            Row(buttons);
            CancelButton = cancel;
            AcceptButton = ok;
            location.SelectedIndexChanged += (_, _) => UpdateTarget();
            UpdateTarget();
            void UpdateTarget() {
                var useFolder = location.SelectedIndex == (int)StartupMountTarget.Folder;
                var needsAdmin = !elevated && (useFolder || item.IsNetworkPath);
                ok.Enabled = saveHint.Visible = !needsAdmin;
                location.Enabled = elevated || !item.IsNetworkPath;
                readOnly.Enabled = !item.IsIso && !needsAdmin;
                delay.Enabled = !needsAdmin;
                folder.Visible = browse.Visible = useFolder;
                folder.Enabled = browse.Enabled = useFolder && !needsAdmin;
                guidance.Visible = useFolder || needsAdmin;
                guidance.ForeColor = needsAdmin ? Ui.Danger : Ui.Muted;
                guidance.Text = needsAdmin
                    ? "To edit a network image or use a folder mount, close this editor and choose Run as administrator in Options."
                    : "Detach the image first if this folder is currently mounted. Choose an existing empty folder without links.";
            }
            ok.Click += (_, _) => {
                try {
                    item.EditMount((StartupMountTarget)location.SelectedIndex, folder.Text, (int)delay.Value, readOnly.Checked);
                    DialogResult = DialogResult.OK;
                } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                    Medo.MessageBox.ShowError(this, ex.Message);
                    folder.Focus();
                }
            };
        }
    }
}
