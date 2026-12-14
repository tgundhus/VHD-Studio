using System;
using System.IO;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal class ListViewVhdItem : ListViewItem {
        private readonly FileWithOptions Options;
        private readonly string DisplayedIdentity;

        public ListViewVhdItem(FileWithOptions fwo, bool isNew = false) {
            // Keep edits local to Options until OK. A saved entry cannot carry consent.
            Options = new FileWithOptions(fwo.ToString()) { ConfirmIdentity = false };
            Text = FileName;
            ToolTipText = FileName;
            try {
                var file = new FileInfo(FileName);
                Text = file.Name;
                ImageIndex = IsReadOnly ? 4 : 0;
                if (Options.IsNetworkPath) {
                    SubItems.Add("Network path");
                    return;
                }
                if (!file.Exists) {
                    ImageIndex = 2;
                    ShowProblem("Unavailable", "Check the drive and file permissions, then reopen Options.");
                    return;
                }
                if (file.IsReadOnly) {
                    ToolTipText = "File is read-only.\n" + FileName;
                    ImageIndex = 1;
                }
                DisplayedIdentity = isNew ? Options.AutoAttachIdentity : Options.ReadAutoAttachIdentity();
                if (Options.NeedsIdentityConfirmation) {
                    ShowProblem("Paused · Confirm image", "This entry predates image verification. Confirm the image before auto-mounting it.");
                } else if (CanConfirmIdentity) {
                    ShowProblem("Paused · Image changed", "The file or disk ID has changed. Check the drive before confirming a replacement.");
                } else {
                    SubItems.Add(isNew ? "New · Save with OK" : "Image ID matches");
                }
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                ImageIndex = 3;
                ShowProblem("Cannot verify", ex.Message);
            }
        }

        private void ShowProblem(string status, string reason) {
            ForeColor = Ui.Danger;
            SubItems.Add(status);
            ToolTipText = reason + "\n" + ToolTipText;
        }

        public string FileName => Options.FileName;
        internal bool IsIso => FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

        public bool IsReadOnly {
            get { return Options.ReadOnly; }
            set {
                Options.ReadOnly = value;
                if (ImageIndex == 0 || ImageIndex == 4) {
                    ImageIndex = value ? 4 : 0;
                }
            }
        }

        internal bool CanConfirmIdentity => DisplayedIdentity != null && DisplayedIdentity != Options.AutoAttachIdentity;

        internal void ConfirmImage(Func<string, bool> confirm) {
            if (!CanConfirmIdentity) { return; }
            var reason = Options.NeedsIdentityConfirmation
                ? "This entry has no saved image ID."
                : "The file or disk ID differs from the saved image. Confirming will replace the previous image ID.";
            var mode = IsReadOnly || IsIso ? "read-only" : "read/write";
            var previous = Options.NeedsIdentityConfirmation ? "" : $"Saved image ID\n{Options.AutoAttachIdentity}\n\n";
            if (!confirm($"{reason}\n\n{FileName}\n\n{previous}Current image ID\n{DisplayedIdentity}\n\n"
                + $"Check that this is the intended drive and image. Allow Windows to auto-mount it {mode} at startup when you save with OK?")) { return; }
            // The service compares the same token again on save, including after any elevation prompt.
            if (Options.ReadAutoAttachIdentity() != DisplayedIdentity) {
                throw new IOException("The image changed during confirmation. Reopen Options and check the drive.");
            }
            Options.AutoAttachIdentity = DisplayedIdentity;
            Options.ConfirmIdentity = true;
            if (IsIso) { IsReadOnly = true; }
            SubItems[1].Text = "Confirmed · Save with OK";
            ForeColor = System.Drawing.SystemColors.WindowText;
            ToolTipText = FileName;
        }

        public string GetSettingFileName() => Options.ToString();

        public override string ToString() => GetSettingFileName();
    }
}
