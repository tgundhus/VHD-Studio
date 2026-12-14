using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal partial class MainForm {
        private int SessionCheckGeneration;
        private bool CheckingSessions;
        private readonly HashSet<string> OfferedSessions = new(StringComparer.OrdinalIgnoreCase);

        private ToolStripDropDownButton CreateSafetyMenu(int size) {
            var menu = new ToolStripDropDownButton("Safety", Ui.GetGlyph(Ui.Glyph.Shield, size, Ui.AccentDark)) {
                Name = "SafetyMenu", ToolTipText = "Safely remove a USB drive, back up images and check recovery records",
            };
            menu.DropDownItems.Add("Safely disconnect external drive…", null, (_, _) => {
                using var dialog = new SafeRemovalForm(VhdFileName);
                dialog.ShowDialog(this);
                RefreshSafetySelection();
            });
            menu.DropDownItems.Add("Back up or resume…", null, (_, _) => {
                using var dialog = new BackupForm(VhdFileName);
                dialog.ShowDialog(this);
            });
            menu.DropDownItems.Add("Recovery Center…", null, (_, _) => {
                using var dialog = new RecoveryCenterForm();
                dialog.ShowDialog(this);
            });
            menu.DropDownItems.Add("Check interrupted sessions…", null, async (_, _) => await CheckSessionsAsync(manual: true));
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add("Strict data safety…", null, (_, _) => {
                StrictSafetyForm.ShowSettings(this);
                RefreshSafetySelection();
            });
            return menu;
        }

        private void RefreshSafetySelection() {
            if (VhdFileName == null) { return; }
            // The device can disappear between checking the path and reading the image.
            if (File.Exists(VhdFileName)) {
                try {
                    UpdateData(VhdFileName);
                    return;
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
                    Medo.MessageBox.ShowWarning(this, "Could not refresh the selected image.\n\n" + error.Message);
                }
            }
            VhdFileName = null;
            LastVsuxDisplayState = null;
            Text = Medo.Reflection.EntryAssembly.Title;
            UpdateData(null);
        }

        protected override void WndProc(ref Message m) {
            const int DeviceChange = 0x0219, DeviceArrival = 0x8000, DeviceRemoved = 0x8004;
            base.WndProc(ref m);
            if (m.Msg != DeviceChange || !Visible || IsDisposed) { return; }
            if (m.WParam == DeviceRemoved) { OfferedSessions.Clear(); }
            if (m.WParam == DeviceArrival) { QueueSessionCheck(); }
        }

        // Windows can notify several times as a drive and its volumes come online.
        private async void QueueSessionCheck() {
            int generation = ++SessionCheckGeneration;
            do {
                await Task.Delay(1200);
                if (generation != SessionCheckGeneration || Disposing || IsDisposed || !IsHandleCreated) { return; }
            } while (CheckingSessions || !Enabled || OwnedForms.Length > 0);
            await CheckSessionsAsync(manual: false);
        }

        private async Task CheckSessionsAsync(bool manual) {
            if (CheckingSessions) { return; }
            CheckingSessions = true;
            try {
                var candidates = await Task.Run(() => {
                    var detached = new List<ImageSession.Candidate>();
                    foreach (var image in ImageSession.GetLocalCandidates()) {
                        if (!VirtualDiskImage.IsAttached(image.Path)) { detached.Add(image); }
                    }
                    return detached;
                });
                if (IsDisposed || Disposing) { return; }
                if (!Enabled || OwnedForms.Length > 0) { QueueSessionCheck(); return; }
                if (!manual) { candidates.RemoveAll(image => OfferedSessions.Contains(image.Path)); }
                if (candidates.Count == 0) {
                    if (manual) { Medo.MessageBox.ShowInformation(this, "No interrupted sessions were found for accessible, detached images on connected drives."); }
                    return;
                }
                var paths = candidates.Select(image => image.Path).ToArray();
                OfferedSessions.UnionWith(paths);
                using var choice = new Storage.PromptForm("Check interrupted sessions",
                    "VHD Studio has no record of a safe detach for the selected image. A shutdown or a detach in another program can also cause this warning."
                    + "\n\nInspect the image header read-only? This check does not mount, repair or unlock the image."
                    + "\n\nUse Attach read-only and check your files before requesting write access.")
                    .AddChoice("image", "External image", paths, paths[0]);
                if (choice.ShowDialog(this) != DialogResult.OK) { return; }
                var selected = choice.GetText("image");
                var selection = candidates.Single(item => item.Path == selected);
                string report = await Task.Run(() => InspectSession(selection));
                if (!IsDisposed && !Disposing) { Medo.MessageBox.ShowInformation(this, selected + "\n\n" + report); }
            } catch (Exception error) {
                if (!IsDisposed && !Disposing && (manual || OfferedSessions.Count > 0)) {
                    Medo.MessageBox.ShowWarning(this, "The session check could not finish. No recovery operation was started.\n\n" + error.Message);
                }
            } finally {
                CheckingSessions = false;
            }
        }

        private static string InspectSession(ImageSession.Candidate image) {
            using var guard = PathGuard.Open(image.Path, directory: false, rejectHardLinks: true);
            using var reader = File.OpenHandle(guard.FinalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (PathGuard.GetIdentity(reader) != image.Identity || ImageSession.ForImage(guard.FinalPath)?.Unconfirmed != true
                || VirtualDiskImage.IsAttached(guard.FinalPath)) {
                throw new IOException("The session changed. Recheck the image before continuing.");
            }
            return InspectDetachedImage(guard.FinalPath);
        }

        internal static string InspectDetachedImage(string path) {
            bool pending;
            var status = "";
            if (VsuxOperations.IsVsuxPath(path)) {
                pending = VsuxOperations.NeedsLogReplay(path);
                status = VsuxOperations.IsLockedForRemoval(path) ? "VSUX is locked.\n" : "VSUX is unlocked.\n";
            } else if (VirtualDiskImage.IsVhdx(path)) {
                var header = VhdxHeader.Read(path, denyWriters: true)
                    ?? throw new IOException("No valid VHDX header was found. Keep the original and its backups.");
                pending = header.HasPendingLog;
            } else {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                Span<byte> cookie = stackalloc byte[8];
                if (file.Length < 512) { throw new IOException("The image is too short to contain a VHD footer."); }
                file.Position = file.Length - 512;
                file.ReadExactly(cookie);
                if (!cookie.SequenceEqual("conectix"u8)) { throw new IOException("The VHD footer signature could not be confirmed."); }
                return "The VHD footer signature is present. Check your files with Attach read-only, then detach safely.";
            }
            return status + (pending
                ? "A VHDX log is pending. Keep the original and make a verified backup. Open the image in VHD Studio to review recovery options."
                : "No pending VHDX log was detected. This does not verify the filesystem. Check your files with Attach read-only, then detach safely.");
        }
    }
}
