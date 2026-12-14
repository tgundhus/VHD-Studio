using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal static class StrictSafetyForm {
        internal const string Switch = "/StrictSafety";
        private const string Title = "Strict data safety";

        internal static void ShowSettings(IWin32Window owner) {
            var current = StrictSafety.Read();
            var status = current switch {
                true => "Strict data safety is on.",
                false => "Strict data safety is off.",
                null => "Windows could not confirm the saved setting. VHD Studio is applying strict safeguards.",
            };
            using var dialog = new Storage.PromptForm(Title, status + "\n\n"
                + "For all users on this computer, VHD Studio will require verified full backups for in-place image maintenance and block forced detach and unattended log replay. After an interrupted session, inspect the image read-only first.\n\n"
                + "For a pending VSUX log, recover a separate VHDX copy. Keep independent backups of your images. Disk Manager and VSUX format changes have separate safeguards.")
                .AddCheck("strict", "Enable strict data safety for all users", current != false);
            if (dialog.ShowDialog(owner) != DialogResult.OK) { return; }
            bool enabled = dialog.GetCheck("strict");
            if (enabled == current) { return; }
            if (Ui.IsElevated) { ConfirmAndSave(owner, enabled); return; }
            try {
                var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, Branding.ApplicationExe)) { UseShellExecute = true, Verb = "runas" };
                start.ArgumentList.Add(Switch);
                start.ArgumentList.Add(enabled ? "On" : "Off");
                using var helper = Process.Start(start) ?? throw new IOException("The settings helper could not start.");
                helper.WaitForExit();
                if (helper.ExitCode == 0 && StrictSafety.Read() != enabled) {
                    Medo.MessageBox.ShowWarning(owner, "Could not confirm the new setting. Reopen Strict data safety to check its status.");
                }
            } catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { // UAC cancelled
            } catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException) {
                Medo.MessageBox.ShowError(owner, "Could not confirm strict data safety settings.\n\n" + ex.Message);
            }
        }

        internal static int RunHelper(string[] args) {
            if (!Ui.IsElevated || !TryParse(args, out bool enabled)) { return 1; }
            return ConfirmAndSave(null, enabled);
        }

        internal static bool TryParse(string[] args, out bool enabled) {
            enabled = args is [_, Switch, "On"];
            return enabled || args is [_, Switch, "Off"];
        }

        // A direct helper invocation must also require the administrator's explicit consent.
        private static int ConfirmAndSave(IWin32Window owner, bool enabled) {
            var question = enabled ? "Enable strict data safety in VHD Studio for all users on this computer?"
                : "Disable strict data safety for all users on this computer? This will allow maintenance without a full backup and let administrators force detach.";
            if (Medo.MessageBox.ShowQuestion(owner, question, Title, MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { return 2; }
            try {
                StrictSafety.Save(enabled);
                AuditLog.Succeeded(Title, Environment.MachineName, enabled ? "Enabled" : "Disabled");
                Medo.MessageBox.ShowInformation(owner, enabled ? "Strict data safety is on." : "Strict data safety is off.");
                return 0;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
                Medo.MessageBox.ShowError(owner, "Could not save and confirm the setting.\n\n" + ex.Message);
                return 1;
            }
        }
    }
}
