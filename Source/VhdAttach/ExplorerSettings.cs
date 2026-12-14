using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using VhdAttachCommon;
using Microsoft.Win32;

namespace VhdAttach {
    internal sealed record ExplorerDiagnostic(string Extension, ExplorerDefaultAction Configured,
        ExplorerDefaultAction? Resolved, string Command, bool SavedChanged) {
        internal bool Matches => !SavedChanged && Configured == Resolved;
        internal string Status => SavedChanged ? "Changed" : Resolved == null ? "Unconfirmed" : Matches ? "Matches" : "Mismatch";
        internal string ResolvedText => Resolved switch {
            null => Command == null ? "No command" : "Unknown command",
            ExplorerDefaultAction.WindowsDefault => "Windows or other app",
            _ => ActionText(Resolved.Value),
        };

        internal static string ActionText(ExplorerDefaultAction action) => action switch {
            ExplorerDefaultAction.WindowsDefault => "Windows default",
            ExplorerDefaultAction.Open => "Open in VHD Studio",
            ExplorerDefaultAction.Attach => "Attach",
            ExplorerDefaultAction.AttachReadOnly => "Attach (read-only)",
            ExplorerDefaultAction.Maintain => "Maintenance",
            _ => "Unknown",
        };
    }

    // Only changed groups cross the elevation boundary. Auto-mount entries and file paths stay with the caller.
    internal sealed record ExplorerSettings(ExplorerMenu Vhd = null, ExplorerMenu Iso = null, bool Repair = false) {
        internal const string Switch = "/ConfigureExplorer";
        internal bool HasChanges => Vhd != null || Iso != null || Repair;

        internal ExplorerSettings ChangesSince(ExplorerSettings original) =>
            new(Vhd == original.Vhd ? null : Vhd, Iso == original.Iso ? null : Iso, Repair);

        internal static ExplorerSettings ReadMachine() {
            using var classes = Registry.LocalMachine.OpenSubKey(ServiceSettings.Classes);
            return new(ServiceSettings.ReadMenu(classes, iso: false), ServiceSettings.ReadMenu(classes, iso: true));
        }

        // Auto-mount permissions must be checked with the original user's token before elevation.
        // The actual write rechecks permissions, since a drive can disappear during UAC.
        internal bool SaveOptions(string[] autoAttach, Func<string[], PipeResponse> validate, Func<bool> apply,
            Func<string[], PipeResponse> write, Action<string> report) {
            Vhd?.Validate(iso: false);
            Iso?.Validate(iso: true);
            if (HasChanges && autoAttach != null) {
                var check = validate(autoAttach);
                if (check.IsError) {
                    report("No changes were saved. Check the auto-mount entries.\n\n" + check.Message);
                    return false;
                }
            }
            if (HasChanges && !apply()) { return false; }
            if (autoAttach == null) { return true; }

            var saved = HasChanges ? "Explorer changes were saved for " +
                (Vhd != null && Iso != null ? "VHD, VHDX and ISO" : Vhd != null ? "VHD and VHDX" : "ISO") +
                ". Closing Options will keep these changes.\n\n" : "";
            try {
                var response = write(autoAttach);
                if (!response.IsError) { return true; }
                report(saved + "Could not confirm the auto-mount changes.\n\n" + response.Message);
            } catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException) {
                report(saved + "Could not confirm the auto-mount changes. Reopen Options before retrying.\n\n" + ex.Message);
            }
            return false;
        }

        private static string Executable => Path.Combine(AppContext.BaseDirectory, Branding.ApplicationExe);

        internal ProcessStartInfo ElevationRequest() {
            var start = new ProcessStartInfo(Executable) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add(Switch);
            start.ArgumentList.Add(JsonSerializer.Serialize(this));
            return start;
        }

        internal bool Apply(IWin32Window owner) {
            if (!HasChanges) { return true; }
            if (Ui.IsElevated) { return Save(owner); }
            try {
                using var process = Process.Start(ElevationRequest()) ?? throw new IOException("Could not start the Explorer settings helper.");
                process.WaitForExit();
                return process.ExitCode == 0;
            } catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) {
                return false; // UAC declined. Leave Options open and do not save other settings.
            } catch (Exception ex) when (ex is Win32Exception or IOException) {
                Medo.MessageBox.ShowError(owner, "Could not apply Explorer settings.\n\n" + ex.Message);
                return false;
            }
        }

        internal static int RunHelper(string[] args) {
            if (!Ui.IsElevated || args.Length != 3 || args[1] != Switch) { return 1; }
            try {
                return JsonSerializer.Deserialize<ExplorerSettings>(args[2])?.Save(null) == true ? 0 : 1;
            } catch (Exception ex) when (ex is IOException or JsonException or ArgumentException) {
                Medo.MessageBox.ShowError(null, "Could not save Explorer settings.\n\n" + ex.Message);
                return 1;
            }
        }

        private bool Save(IWin32Window owner) {
            if (!HasChanges || (Repair && (Vhd != null || Iso != null))) { throw new ArgumentException("Invalid Explorer settings request."); }
            Vhd?.Validate(iso: false);
            Iso?.Validate(iso: true);
            var response = PipeClient.WriteExplorerSettings(this);
            if (!response.IsError) { return true; }
            Medo.MessageBox.ShowError(owner, response.Message + "\n\nCheck the saved commands in Options before trying again.");
            return false;
        }

        // Run in the interactive user's session, including after over-the-shoulder elevation.
        internal static void NotifyExplorer() => SHChangeNotify(0x08000000, 0x1000, IntPtr.Zero, IntPtr.Zero); // ASSOCCHANGED, FLUSH

        internal static string QueryCommand(string extension) {
            uint size = 32768;
            var buffer = new StringBuilder((int)size);
            return AssocQueryStringW(0, 1, extension, null, buffer, ref size) == 0 ? buffer.ToString() : null;
        }

        internal string CheckDefaults(Func<string, string> query, ExplorerSettings saved = null) {
            var failures = new StringBuilder();
            foreach (var row in Diagnose(query, saved)) {
                if (row.Matches) { continue; }
                failures.AppendLine(row.Extension + " — " + (row.SavedChanged ? "The saved action changed. Reopen Options to check it."
                    : row.Command ?? "Windows did not return a command."));
            }
            return failures.ToString();
        }

        // Query each extension independently, including when VHD and VHDX share a machine setting.
        // The command is untrusted display text. No process is started and no file is opened.
        internal IReadOnlyList<ExplorerDiagnostic> Diagnose(Func<string, string> query, ExplorerSettings saved = null) {
            var rows = new List<ExplorerDiagnostic>(3);
            Check(".vhd", Vhd, saved?.Vhd);
            Check(".vhdx", Vhd, saved?.Vhd);
            Check(".iso", Iso, saved?.Iso);
            return rows;

            void Check(string extension, ExplorerMenu menu, ExplorerMenu current) {
                if (menu == null) { return; }
                var action = current?.Action ?? menu.Action;
                var command = query(extension)?.Trim();
                if (command?.Length == 0) { command = null; }
                rows.Add(new(extension, menu.Action, ResolveCommand(command, extension, action), command, action != menu.Action));
            }
        }

        private static ExplorerDefaultAction? ResolveCommand(string command, string extension, ExplorerDefaultAction saved) {
            if (command == null) { return null; }
            var prefix = $"\"{Executable}\" ";
            if (!command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                // A stale install path is not evidence of a successful return to the Windows handler.
                return command.Contains(Branding.ApplicationExe, StringComparison.OrdinalIgnoreCase) ? null : ExplorerDefaultAction.WindowsDefault;
            }
            return command[prefix.Length..].TrimStart().ToLowerInvariant() switch {
                "\"%1\"" => ExplorerDefaultAction.Open,
                "/explorer \"%1\"" => ResolveHandler(extension, saved),
                "/attach \"%1\"" when extension != ".iso" => ExplorerDefaultAction.Attach,
                "/readonly /attach \"%1\"" => ExplorerDefaultAction.AttachReadOnly,
                "/maintain \"%1\"" when extension != ".iso" => ExplorerDefaultAction.Maintain,
                _ => null,
            };
        }

        // A per-user "Open with VHD Studio" association can bypass Windows.VhdFile and Windows.IsoFile.
        // Only this registered handler follows the preference. Explicit Open and bare CLI paths remain Open.
        internal static ExplorerDefaultAction ResolveLaunch(string[] args, ExplorerDefaultAction vhd, ExplorerDefaultAction iso) {
            if (args.Length != 3 || !args[1].Equals("/explorer", StringComparison.OrdinalIgnoreCase)
                || !Path.IsPathFullyQualified(args[2])) { return ExplorerDefaultAction.Open; }
            var extension = Path.GetExtension(args[2]).ToLowerInvariant();
            return ResolveHandler(extension, extension == ".iso" ? iso : vhd);
        }

        // The shared Open With handler always opens the main window if no action applies.
        private static ExplorerDefaultAction ResolveHandler(string extension, ExplorerDefaultAction saved) => extension switch {
            ".vhd" or ".vhdx" when saved != ExplorerDefaultAction.WindowsDefault => saved,
            ".iso" when saved == ExplorerDefaultAction.AttachReadOnly => saved,
            _ => ExplorerDefaultAction.Open,
        };

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int AssocQueryStringW(uint flags, uint type, string association, string verb, StringBuilder output, ref uint length);
    }
}
