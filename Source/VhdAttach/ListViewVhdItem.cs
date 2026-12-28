using System;
using System.IO;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal enum StartupMountTarget { DriveLetter, NoDriveLetter, Folder }

    internal class ListViewVhdItem : ListViewItem {
        private readonly FileWithOptions Options;
        private readonly string DisplayedIdentity;
        private readonly string InitialIdentity;

        public ListViewVhdItem(FileWithOptions fwo, bool isNew = false, string lastStartup = null) {
            // Keep edits local to Options until OK. A saved entry cannot carry consent.
            Options = new FileWithOptions(fwo.ToString()) { ConfirmIdentity = false };
            InitialIdentity = Options.AutoAttachIdentity;
            Text = FileName;
            ToolTipText = FileName;
            SubItems.Add("");
            SubItems.Add(lastStartup ?? "No result recorded");
            try {
                var file = new FileInfo(FileName);
                Text = file.Name;
                ImageIndex = IsReadOnly ? 4 : 0;
                if (Options.IsNetworkPath) {
                    SubItems[1].Text = "Network path";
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
                    SubItems[1].Text = isNew ? "New · Save with OK" : "Image ID matches";
                }
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                ImageIndex = 3;
                ShowProblem("Cannot verify", ex.Message);
            }
        }

        private void ShowProblem(string status, string reason) {
            ForeColor = Ui.Danger;
            SubItems[1].Text = status;
            ToolTipText = reason + "\n" + ToolTipText;
        }

        public string FileName => Options.FileName;
        internal bool IsIso => FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
        internal bool IsNetworkPath => Options.IsNetworkPath;
        internal string LastStartup => SubItems[2].Text;
        internal int RetryDelaySeconds => Options.RetryDelaySeconds;
        internal string MountFolder => Options.MountFolder;
        internal StartupMountTarget MountTarget => !string.IsNullOrEmpty(MountFolder) ? StartupMountTarget.Folder
            : Options.NoDriveLetter ? StartupMountTarget.NoDriveLetter : StartupMountTarget.DriveLetter;

        internal void EditMount(StartupMountTarget target, string folder, int retrySeconds, bool readOnly) {
            if (!Enum.IsDefined(target)) { throw new ArgumentOutOfRangeException(nameof(target)); }
            if (retrySeconds < 0 || retrySeconds > FileWithOptions.MaxRetryDelaySeconds) {
                throw new ArgumentOutOfRangeException(nameof(retrySeconds));
            }
            if (target == StartupMountTarget.Folder) {
                folder = folder?.Trim();
                if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || !char.IsAsciiLetter(folder[0]) ||
                    folder[1] != ':' || folder.AsSpan(2).Contains(':')) {
                    throw new ArgumentException("Select an existing empty folder on a local drive.");
                }
                // The service verifies that the destination is still empty, link-free and writable.
                folder = Path.GetFullPath(folder);
            } else {
                folder = null;
            }
            if (target != MountTarget) { Options.NoDriveLetter = target == StartupMountTarget.NoDriveLetter; }
            Options.MountFolder = folder;
            Options.RetryDelaySeconds = retrySeconds;
            IsReadOnly = readOnly;
        }

        public bool IsReadOnly {
            get { return Options.ReadOnly || IsIso; }
            set {
                if (Options.ConfirmIdentity && IsReadOnly && !value && !IsIso) {
                    // Read-only confirmation must never grant write access to a replacement image.
                    Options.AutoAttachIdentity = InitialIdentity;
                    Options.ConfirmIdentity = false;
                    ShowProblem("Paused · Confirm image", "Confirm this image again to allow read/write auto-mount.");
                }
                Options.ReadOnly = value || IsIso;
                if (ImageIndex == 0 || ImageIndex == 4) {
                    ImageIndex = IsReadOnly ? 4 : 0;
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
