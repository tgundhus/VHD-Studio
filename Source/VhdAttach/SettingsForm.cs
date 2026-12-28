using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal partial class SettingsForm : Form {
        private ExplorerSettings InitialExplorerSettings;
        private FileWithOptions[] InitialAutoAttach;
        internal string SelectedImagePath { get; init; }

        public SettingsForm() {
            InitializeComponent();
            toolVhdOrder.Renderer = new Helper.ToolStripBorderlessSystemRenderer();

            Helper.UpdateToolstripImages(imagesAutoAttach, toolVhdOrder);

            this.Font = SystemFonts.MessageBoxFont;
        }

        private void SettingsForm_Load(object sender, EventArgs e) {
            checkVhdDetachDrive.Visible = false; // Legacy, unsupported on Windows 8 and later.
            buttonOpenElevated.Visible = !Ui.IsElevated;
            InitialExplorerSettings = ExplorerSettings.ReadMachine();
            var vhd = InitialExplorerSettings.Vhd;
            var iso = InitialExplorerSettings.Iso;
            checkVhdOpen.Checked = vhd.Open;
            checkVhdAttach.Checked = vhd.Attach;
            checkVhdAttachReadOnly.Checked = vhd.AttachReadOnly;
            checkVhdDetach.Checked = vhd.Detach;
            checkVhdMaintain.Checked = vhd.Maintain;
            checkIsoOpen.Checked = iso.Open;
            checkIsoAttachReadOnly.Checked = iso.AttachReadOnly;
            checkIsoDetach.Checked = iso.Detach;
            comboDefaultVhd.SelectedIndex = (int)vhd.Action;
            comboDefaultIso.SelectedIndex = iso.Action == ExplorerDefaultAction.Open ? 1
                : iso.Action == ExplorerDefaultAction.AttachReadOnly ? 2 : 0;
            ShowAssociationStatus(InitialExplorerSettings, warn: false);
            var startup = ServiceSettings.ReadAutoAttachSettings();
            InitialAutoAttach = startup.Entries;
            if (startup.Error != null) {
                groupAutoAttach.Enabled = false;
                Shown += (_, _) => Medo.MessageBox.ShowWarning(this, startup.Error +
                    "\n\nAuto-mount editing is disabled to preserve your saved list. Ask an administrator to check AutoAttachVhdList.");
            }
            var startupResults = ServiceSettings.GetAutoAttachResults();
            var selected = FileWithOptionsCollection.FindEntry(InitialAutoAttach, SelectedImagePath);
            foreach (var fwo in InitialAutoAttach) {
                var item = new ListViewVhdItem(fwo, lastStartup: ServiceSettings.FindAutoAttachResult(startupResults, fwo.FileName));
                listAutoAttach.Items.Add(item);
                if (fwo == selected) {
                    item.Selected = item.Focused = true;
                    item.EnsureVisible();
                }
            }

            toolVhdOrder.Size = new Size(toolVhdOrder.ImageScalingSize.Width + toolVhdOrder.ImageScalingSize.Width / 2, listAutoAttach.Height);
            toolVhdOrder.Location = new Point(groupAutoAttach.ClientSize.Width - toolVhdOrder.Width - SystemInformation.BorderSize.Width, toolVhdOrder.Top);
            listAutoAttach.Width = toolVhdOrder.Left - listAutoAttach.Left - SystemInformation.Border3DSize.Width;
            SettingsForm_Resize(null, null);
        }

        private string[] GetAutoAttachSettings() =>
            listAutoAttach.Items.Cast<ListViewVhdItem>().Select(item => item.GetSettingFileName()).ToArray();

        private ExplorerSettings GetExplorerSettings() {
            var vhd = new ExplorerMenu((ExplorerDefaultAction)comboDefaultVhd.SelectedIndex, checkVhdOpen.Checked,
                checkVhdAttachReadOnly.Checked, checkVhdDetach.Checked, checkVhdAttach.Checked, checkVhdMaintain.Checked, checkVhdDetachDrive.Checked);
            var isoAction = comboDefaultIso.SelectedIndex switch {
                1 => ExplorerDefaultAction.Open, 2 => ExplorerDefaultAction.AttachReadOnly, _ => ExplorerDefaultAction.WindowsDefault,
            };
            var iso = new ExplorerMenu(isoAction, checkIsoOpen.Checked, checkIsoAttachReadOnly.Checked, checkIsoDetach.Checked);
            return new ExplorerSettings(vhd, iso);
        }

        private bool ShowAssociationStatus(ExplorerSettings settings, bool warn) {
            var failures = settings.CheckDefaults(ExplorerSettings.QueryCommand, warn ? ExplorerSettings.ReadMachine() : settings);
            bool mismatch = failures.Length > 0;
            labelDefaultHint.ForeColor = mismatch ? Ui.Danger : SystemColors.ControlText;
            labelDefaultHint.Text = mismatch
                ? "Open Explorer diagnostics to check which actions Windows will use."
                : "Explorer changes apply to all users and require administrator approval.";
            if (mismatch && warn) {
                Medo.MessageBox.ShowWarning(this, "Windows could not confirm the selected double-click actions.\n\n" + failures
                    + "\nCheck Settings → Apps → Default apps for the listed extensions. Your Windows choices were preserved.");
            }
            return !mismatch;
        }

        private bool ApplyExplorerChanges(ExplorerSettings changes) {
            if (!changes.HasChanges) { return true; }
            try {
                return changes.Apply(this);
            } finally {
                ExplorerSettings.NotifyExplorer();
            }
        }

        private void buttonOk_Click(object sender, EventArgs e) {
            try {
                this.DialogResult = DialogResult.None;
                this.Cursor = Cursors.WaitCursor;

                var selected = GetExplorerSettings();
                var changes = selected.ChangesSince(InitialExplorerSettings);
                var vhds = GetAutoAttachSettings();
                var changedList = !groupAutoAttach.Enabled || vhds.SequenceEqual(InitialAutoAttach.Select(entry => entry.ToString())) ? null : vhds;
                if (!changes.SaveOptions(changedList, PipeClient.ValidateAutoAttachSettings, () => {
                    if (!ApplyExplorerChanges(changes)) { return false; }
                    InitialExplorerSettings = selected;
                    return true;
                }, PipeClient.WriteAutoAttachSettings, error => Medo.MessageBox.ShowError(this, error))) { return; }

                ShowAssociationStatus(selected, warn: true);
                this.DialogResult = DialogResult.OK;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) {
                Medo.MessageBox.ShowError(this, "Could not confirm the saved settings. Reopen Options to check them.\n\n" + ex.Message);
            } finally {
                this.Cursor = Cursors.Default;
            }
        }

        private void DefaultActionChanged(object sender, EventArgs e) {
            var vhd = (ExplorerDefaultAction)comboDefaultVhd.SelectedIndex;
            KeepDefaultMenuItem(checkVhdOpen, vhd == ExplorerDefaultAction.Open);
            KeepDefaultMenuItem(checkVhdAttach, vhd == ExplorerDefaultAction.Attach);
            KeepDefaultMenuItem(checkVhdAttachReadOnly, vhd == ExplorerDefaultAction.AttachReadOnly);
            KeepDefaultMenuItem(checkVhdMaintain, vhd == ExplorerDefaultAction.Maintain);
            KeepDefaultMenuItem(checkIsoOpen, comboDefaultIso.SelectedIndex == 1);
            KeepDefaultMenuItem(checkIsoAttachReadOnly, comboDefaultIso.SelectedIndex == 2);
        }

        private static void KeepDefaultMenuItem(CheckBox checkBox, bool isDefault) {
            if (isDefault) { checkBox.Checked = true; }
            checkBox.Enabled = !isDefault;
        }


        private void SettingsForm_Resize(object sender, EventArgs e) {
            var available = Math.Max(0, listAutoAttach.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            columnIdentity.Width = available / 3;
            columnLastStartup.Width = available / 3;
            columnFileName.Width = available - columnIdentity.Width - columnLastStartup.Width;
        }

        private void buttonMoveVhdUp_Click(object sender, EventArgs e) {
            if (listAutoAttach.FocusedItem != null) {
                if (listAutoAttach.FocusedItem.Index > 0) {
                    listAutoAttach.BeginUpdate();
                    var index = listAutoAttach.FocusedItem.Index;
                    var item = listAutoAttach.FocusedItem;
                    listAutoAttach.Items.RemoveAt(index);
                    listAutoAttach.Items.Insert(index - 1, item);
                    item.Focused = true;
                    item.Selected = true;
                    listAutoAttach.EnsureVisible(item.Index);
                    listAutoAttach.EndUpdate();
                    listAutoAttach_SelectedIndexChanged(null, null);
                }
            }
        }

        private void buttonMoveVhdDown_Click(object sender, EventArgs e) {
            if (listAutoAttach.FocusedItem != null) {
                if (listAutoAttach.FocusedItem.Index < (listAutoAttach.Items.Count - 1)) {
                    listAutoAttach.BeginUpdate();
                    var index = listAutoAttach.FocusedItem.Index;
                    var item = listAutoAttach.FocusedItem;
                    listAutoAttach.Items.RemoveAt(index);
                    listAutoAttach.Items.Insert(index + 1, item);
                    item.Focused = true;
                    item.Selected = true;
                    listAutoAttach.EnsureVisible(item.Index);
                    listAutoAttach.EndUpdate();
                    listAutoAttach_SelectedIndexChanged(null, null);
                }
            }
        }

        private void buttonVhdReadOnly_Click(object sender, EventArgs e) {
            if (SelectedAutoAttachItem is { } item) {
                item.IsReadOnly = !item.IsReadOnly;
            }
        }

        private ListViewVhdItem SelectedAutoAttachItem =>
            listAutoAttach.SelectedItems.Count == 1 ? (ListViewVhdItem)listAutoAttach.SelectedItems[0] : null;

        private void EditAutoAttach(object sender, EventArgs e) {
            if (SelectedAutoAttachItem is not { } item) { return; }
            using var editor = new AutoMountEditorForm(item);
            if (editor.ShowDialog(this) == DialogResult.OK) { listAutoAttach_SelectedIndexChanged(null, null); }
        }

        private void OpenElevatedOptions(object sender, EventArgs e) {
            // The elevated process must load its own settings. Never forward file paths or consent.
            if (GetExplorerSettings() != InitialExplorerSettings ||
                !GetAutoAttachSettings().SequenceEqual(InitialAutoAttach.Select(entry => entry.ToString()))) {
                Medo.MessageBox.ShowInformation(this, "You have unsaved changes. Save or cancel them first, then reopen Options and choose Run as administrator.");
                return;
            }
            try {
                if (Ui.RunElevated("/Options", wait: false)) { this.DialogResult = DialogResult.Cancel; }
            } catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) {
                Medo.MessageBox.ShowError(this, "Could not open Options as administrator.\n\n" + ex.Message);
            }
        }

        private void buttonConfirmImage_Click(object sender, EventArgs e) {
            try {
                SelectedAutoAttachItem?.ConfirmImage(question => Medo.MessageBox.ShowQuestion(this, question,
                    MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                Medo.MessageBox.ShowError(this, "Could not confirm the image. Reopen Options to check it again.\n\n" + ex.Message);
            }
            listAutoAttach_SelectedIndexChanged(null, null);
        }

        private void listAutoAttach_SelectedIndexChanged(object sender, EventArgs e) {
            var item = SelectedAutoAttachItem;
            buttonVhdRemove.Enabled = item != null;
            buttonEditAutoAttach.Enabled = item != null;
            buttonMoveVhdUp.Enabled = item?.Index > 0;
            buttonMoveVhdDown.Enabled = item?.Index < listAutoAttach.Items.Count - 1;
            buttonVhdReadOnly.Enabled = item != null && !item.IsIso;
            buttonVhdReadOnly.Checked = item != null && (item.IsReadOnly || item.IsIso);
            buttonConfirmImage.Enabled = item?.CanConfirmIdentity == true;
        }

        private void listAutoAttach_PreviewKeyDown(object sender, PreviewKeyDownEventArgs e) {
            switch (e.KeyData) {
                case Keys.Alt | Keys.Up: {
                        buttonMoveVhdUp_Click(null, null);
                        listAutoAttach_SelectedIndexChanged(null, null);
                        e.IsInputKey = false;
                    } break;
                case Keys.Alt | Keys.Down: {
                        buttonMoveVhdDown_Click(null, null);
                        listAutoAttach_SelectedIndexChanged(null, null);
                        e.IsInputKey = false;
                    } break;
            }
        }

        private void buttonVhdAdd_Click(object sender, EventArgs e) {
            using (var dialog = new OpenFileDialog()) {
                dialog.CheckFileExists = true;
                dialog.CheckPathExists = true;
                dialog.Multiselect = true;
                dialog.ShowReadOnly = false;
                dialog.Filter = "Virtual disks and images (*.vhd; *.vhdx; *.iso)|*.vhd;*.vhdx;*.iso|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK) {
                    ListViewVhdItem item = null;
                    var startupResults = ServiceSettings.GetAutoAttachResults();
                    foreach (var file in dialog.FileNames) {
                        try {
                            var path = PathHelper.ToServicePath(file);
                            var existing = listAutoAttach.Items.Cast<ListViewVhdItem>().FirstOrDefault(row =>
                                string.Equals(row.FileName, path, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(row.FileName, file, StringComparison.OrdinalIgnoreCase));
                            if (existing != null) {
                                item = existing;
                                continue;
                            }
                            // Removing and re-adding in one edit must not bypass the confirmation prompt.
                            var original = FileWithOptionsCollection.FindEntry(InitialAutoAttach, file);
                            item = original == null
                                ? new ListViewVhdItem(FileWithOptionsCollection.NewEntry(path), isNew: true)
                                : new ListViewVhdItem(original, lastStartup: ServiceSettings.FindAutoAttachResult(startupResults, original.FileName));
                            listAutoAttach.Items.Add(item);
                        } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                            Medo.MessageBox.ShowError(this, $"Could not add {file} for auto-mount.\n\n{ex.Message}");
                        }
                    }
                    if (item != null) {
                        item.Focused = true;
                        item.Selected = true;
                        listAutoAttach.EnsureVisible(item.Index);
                    }
                }
            }
        }

        private void buttonVhdRemove_Click(object sender, EventArgs e) {
            if (listAutoAttach.FocusedItem != null) {
                listAutoAttach.BeginUpdate();
                var index = listAutoAttach.FocusedItem.Index;
                listAutoAttach.Items.RemoveAt(index);
                if (listAutoAttach.Items.Count > 0) {
                    ListViewItem item;
                    if (index > (listAutoAttach.Items.Count - 1)) {
                        item = listAutoAttach.Items[listAutoAttach.Items.Count - 1];
                    } else {
                        item = listAutoAttach.Items[index];
                    }
                    item.Focused = true;
                    item.Selected = true;
                    listAutoAttach.EnsureVisible(item.Index);
                }
                listAutoAttach.EndUpdate();
                listAutoAttach_SelectedIndexChanged(null, null);
            }
        }

        private void btnExplorerDiagnostics_Click(object sender, EventArgs e) {
            using var dialog = new ExplorerDiagnosticsForm();
            dialog.ShowDialog(this);
        }

        private void btnRepairExplorer_Click(object sender, EventArgs e) {
            if (GetExplorerSettings() != InitialExplorerSettings) {
                Medo.MessageBox.ShowInformation(this, "Save your new Explorer actions first, then reopen Options to repair the saved commands.");
                return;
            }
            if (Medo.MessageBox.ShowQuestion(this,
                "Refresh the saved VHD Studio commands for all users? Your Windows default app choices and auto-mount list will be preserved.",
                MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return; }
            try {
                if (!ApplyExplorerChanges(new ExplorerSettings(Repair: true))) { return; }
                var saved = ExplorerSettings.ReadMachine();
                if (ShowAssociationStatus(saved, warn: true)) {
                    Medo.MessageBox.ShowInformation(this, "Explorer integration was refreshed. Windows confirmed the saved actions for this account.");
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) {
                Medo.MessageBox.ShowError(this, "Could not confirm Explorer repair. Reopen Options before trying again.\n\n" + ex.Message);
            }
        }
    }
}
