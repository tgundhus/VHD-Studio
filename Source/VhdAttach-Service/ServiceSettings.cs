using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace VhdAttachCommon {
    internal enum ExplorerDefaultAction { WindowsDefault, Open, Attach, AttachReadOnly, Maintain }

    internal sealed record ExplorerMenu(ExplorerDefaultAction Action, bool Open, bool AttachReadOnly, bool Detach,
        bool Attach = false, bool Maintain = false, bool DetachDrive = false) {
        internal void Validate(bool iso) {
            ServiceSettings.ParseDefaultExplorerAction(Action.ToString(), iso);
            if (iso && (Attach || Maintain || DetachDrive)) { throw new ArgumentException("Invalid ISO menu options."); }
        }
    }

    internal static class ServiceSettings {

        private static readonly string RootSubkeyPath = Branding.SettingsSubkeyPath;
        private static readonly RegistryKey RootRegistryKey = Registry.LocalMachine;
        private static readonly string pathToVhdAttach = Path.Combine(AppContext.BaseDirectory, Branding.ApplicationExe);

        // Serialize a saved-list change with the final startup check and provider attach.
        internal static readonly object AutoAttachSync = new();

        // Inspection and startup can use the readable entries. Editing the list or
        // excluding a disk from dependency checks requires the entire list.
        internal sealed record AutoAttachSettings(FileWithOptions[] Entries, string Error) {
            internal FileWithOptions[] RequireComplete() => Error == null ? Entries : throw new IOException(Error);
        }

        internal static AutoAttachSettings ReadAutoAttachSettings() => ReadAutoAttachSettings(() => {
            foreach (var path in new[] { RootSubkeyPath, Branding.LegacySettingsSubkeyPath }) {
                using var key = RootRegistryKey.OpenSubKey(path);
                var value = key?.GetValue("AutoAttachVhdList");
                if (value == null) { continue; } // Fall back to VHD Attach 4.x only until first save.
                return value as string[] ?? throw new IOException("AutoAttachVhdList must be a multi-string value.");
            }
            return [];
        });

        internal static AutoAttachSettings ReadAutoAttachSettings(Func<string[]> readLines) {
            string[] lines;
            try { lines = readLines(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
                return new([], "Could not read the auto-mount list. " + ex.Message);
            }
            var files = new List<FileWithOptions>();
            string error = null;
            for (int i = 0; i < lines.Length; i++) {
                if (string.IsNullOrWhiteSpace(lines[i])) { continue; }
                try {
                    var file = new FileWithOptions(lines[i]);
                    if (string.IsNullOrWhiteSpace(file.FileName)) { throw new ArgumentException("Missing image path."); }
                    files.Add(file);
                } catch (Exception ex) when (ex is ArgumentException or FormatException) {
                    error ??= $"Invalid auto-mount entry {i + 1}. {ex.Message} Windows startup skips invalid entries.";
                }
            }
            return new(files.ToArray(), error);
        }

        public static FileWithOptions[] AutoAttachVhdList {
            get => ReadAutoAttachSettings().RequireComplete();
            set {
                var lines = new List<string>();
                foreach (var file in value) {
                    lines.Add(file.ToString());
                }
                lock (AutoAttachSync) {
                    // File and share checks can take time. Do not overwrite a list
                    // that became unreadable while the service was validating it.
                    ReadAutoAttachSettings().RequireComplete();
                    using var rk = RootRegistryKey.CreateSubKey(RootSubkeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree);
                    rk.SetValue("AutoAttachVhdList", lines.ToArray(), RegistryValueKind.MultiString);
                }
            }
        }

        // One bounded snapshot for this boot. Status is informational only, never authorization.
        internal static void SaveAutoAttachResults(IReadOnlyDictionary<string, string> results) {
            try {
                var lines = new List<string>();
                foreach (var (file, result) in results) { lines.Add(file + "|" + result); }
                using var rk = RootRegistryKey.CreateSubKey(RootSubkeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree);
                rk.SetValue("AutoAttachResults", lines.ToArray(), RegistryValueKind.MultiString);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) {
                AuditLog.Failed("Save auto-mount results", Environment.MachineName, error);
            }
        }

        internal static string[] GetAutoAttachResults() {
            try {
                using var rk = RootRegistryKey.OpenSubKey(RootSubkeyPath);
                return rk?.GetValue("AutoAttachResults") as string[] ?? [];
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
                return [];
            }
        }

        internal static string FindAutoAttachResult(string[] lines, string fileName) {
            if (lines == null) { return null; }
            var prefix = fileName + "|";
            foreach (var line in lines) {
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { return line[prefix.Length..]; }
            }
            return null;
        }


        /// <summary>
        /// Boot time (UTC) of the last auto-attach run, so a service restart within the same boot does not repeat it.
        /// </summary>
        public static DateTime? LastAutoAttachBoot {
            get {
                using (var rk = Registry.LocalMachine.OpenSubKey(RootSubkeyPath, false)) {
                    if ((rk?.GetValue("LastAutoAttachBoot", null) is long ticks) && (ticks > 0)) { return new DateTime(ticks, DateTimeKind.Utc); }
                    return null;
                }
            }
            set {
                using (var rk = RootRegistryKey.CreateSubKey(RootSubkeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree)) {
                    rk?.SetValue("LastAutoAttachBoot", value?.Ticks ?? 0L, RegistryValueKind.QWord);
                }
            }
        }

        internal const string Classes = @"Software\Classes";
        private const string VhdShell = @"Windows.VhdFile\shell";
        private const string IsoShell = @"Windows.IsoFile\shell";
        private const string OpenVerb = "VhdAttach-Open";
        private const string AttachVerb = "VhdAttach-Attach";
        private const string ReadOnlyVerb = "VhdAttach-AttachReadOnly";
        private const string DetachVerb = "VhdAttach-Detach";
        private const string MaintainVerb = "VhdStudio-Maintain";

        public static bool ContextMenuVhd {
            get {
                using var vhd = Registry.LocalMachine.OpenSubKey(Classes + @"\.vhd\OpenWithProgids");
                using var vhdx = Registry.LocalMachine.OpenSubKey(Classes + @"\.vhdx\OpenWithProgids");
                return vhd?.GetValue("Windows.VhdFile") != null && vhdx?.GetValue("Windows.VhdFile") != null;
            }
        }

        public static ExplorerDefaultAction DefaultVhdAction => DefaultAction(VhdShell);
        public static ExplorerDefaultAction DefaultIsoAction => DefaultAction(IsoShell);

        private static ExplorerDefaultAction DefaultAction(string path) {
            using var shell = Registry.LocalMachine.OpenSubKey(Classes + @"\" + path);
            return ReadDefaultExplorerAction(shell);
        }

        internal static ExplorerMenu ReadMenu(RegistryKey classes, bool iso) {
            using var shell = classes.OpenSubKey(iso ? IsoShell : VhdShell);
            var action = ReadDefaultExplorerAction(shell);
            // Even if the selected command is missing, a repair must recreate it.
            return new ExplorerMenu(action, Exists(OpenVerb) || action == ExplorerDefaultAction.Open,
                Exists(ReadOnlyVerb) || action == ExplorerDefaultAction.AttachReadOnly, Exists(DetachVerb),
                !iso && (Exists(AttachVerb) || action == ExplorerDefaultAction.Attach),
                !iso && (Exists(MaintainVerb) || action == ExplorerDefaultAction.Maintain));

            bool Exists(string verb) {
                using var key = shell?.OpenSubKey(verb);
                return key != null;
            }
        }

        internal static void RegisterExtensions(RegistryKey classes, bool iso) =>
            RegistryChanges.Apply(classes, changes => RegisterExtensions(changes, iso));

        private static void RegisterExtensions(RegistryChanges changes, bool iso) {
            foreach (var extension in iso ? new[] { ".iso" } : new[] { ".vhd", ".vhdx" }) {
                changes.Set(extension + @"\OpenWithProgids", iso ? "Windows.IsoFile" : "Windows.VhdFile", "", onlyIfMissing: true);
            }
        }

        // Repair only uses saved machine settings and the service's own installation path.
        internal static void RepairExplorer(RegistryKey classes) =>
            WriteMenus(classes, ReadMenu(classes, iso: false), ReadMenu(classes, iso: true), repair: true);

        private static void RefreshRegistration(RegistryChanges changes) {
            RegisterExtensions(changes, iso: false);
            RegisterExtensions(changes, iso: true);
            var app = @"Applications\" + Branding.ApplicationExe;
            changes.Set(app, "FriendlyAppName", Branding.ProductName);
            foreach (var extension in new[] { ".vhd", ".vhdx", ".iso", ".vsux" }) {
                changes.Set(app + @"\SupportedTypes", extension, "");
            }
            changes.Set(app + @"\shell\open\command", "", Command("/explorer "));
        }

        private static string Command(string arguments) => $"\"{pathToVhdAttach}\" {arguments}\"%1\"";

        internal static void WriteMenus(RegistryKey classes, ExplorerMenu vhd, ExplorerMenu iso, bool repair = false) {
            vhd?.Validate(iso: false);
            iso?.Validate(iso: true);
            RegistryChanges.Apply(classes, changes => {
                var remove = new List<string>();
                // Stage both sets of commands before changing either default. Remove old commands last.
                if (vhd != null) { Stage(VhdShell, vhd); }
                if (iso != null) { Stage(IsoShell, iso); }
                if (repair) { RefreshRegistration(changes); }
                if (vhd != null) { Switch(VhdShell, vhd.Action, false); }
                if (iso != null) { Switch(IsoShell, iso.Action, true); }
                foreach (var path in remove) { changes.RemoveVerb(path); }

                void Stage(string shell, ExplorerMenu menu) {
                    bool disk = shell == VhdShell;
                    Verb(OpenVerb, menu.Open || menu.Action == ExplorerDefaultAction.Open, "Open in " + Branding.ProductName, "");
                    Verb(ReadOnlyVerb, menu.AttachReadOnly || menu.Action == ExplorerDefaultAction.AttachReadOnly,
                        disk ? "Attach (read-only)" : "Attach", "/readonly /attach ");
                    Verb(DetachVerb, menu.Detach, "Detach", "/detach ");
                    if (disk) {
                        Verb(AttachVerb, menu.Attach || menu.Action == ExplorerDefaultAction.Attach, "Attach", "/attach ");
                        Verb(MaintainVerb, menu.Maintain || menu.Action == ExplorerDefaultAction.Maintain, "Maintenance...", "/maintain ");
                    }

                    void Verb(string name, bool enabled, string label, string arguments) {
                        var path = shell + @"\" + name;
                        if (!enabled) { remove.Add(path); return; }
                        changes.Set(path, "", label);
                        changes.Set(path, "Icon", "\"" + pathToVhdAttach + "\"");
                        changes.Set(path, "MultiSelectModel", name == MaintainVerb ? "Single" : "Document");
                        changes.Set(path + @"\command", "", Command(arguments));
                    }
                }

                void Switch(string path, ExplorerDefaultAction action, bool isIso) {
                    using var shell = classes.CreateSubKey(path);
                    changes.Remember(path, shell, "");
                    WriteDefaultExplorerAction(shell, action, isIso);
                }
            });
        }

        // Only the values owned by this application participate. Never restore an entire shell key
        // over changes made by other applications, or delete an unrelated verb or value.
        internal sealed class RegistryChanges(RegistryKey classes) {
            private readonly Stack<Action> Undo = new();

            internal static void Apply(RegistryKey classes, Action<RegistryChanges> apply) {
                var changes = new RegistryChanges(classes);
                try {
                    apply(changes);
                } catch (Exception error) {
                    var restored = changes.RollBack();
                    throw new InvalidOperationException(restored
                        ? "Explorer settings could not be saved. The previous settings were restored."
                        : "Some Explorer settings could not be restored. Reopen Options to check the VHD, VHDX and ISO commands before using them.", error);
                }
            }

            public void Remember(string path, RegistryKey key, string name) {
                var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                var kind = value == null ? RegistryValueKind.None : key.GetValueKind(name);
                Undo.Push(() => {
                    using var original = classes.CreateSubKey(path);
                    if (value == null) { original.DeleteValue(name, false); }
                    else { original.SetValue(name, value, kind); }
                });
            }

            public void Set(string path, string name, string value, bool onlyIfMissing = false) {
                var existing = classes.OpenSubKey(path, writable: true);
                if (existing == null) { Undo.Push(() => DeleteEmpty(path)); }
                using var key = existing ?? classes.CreateSubKey(path);
                if (onlyIfMissing && key.GetValue(name) != null) { return; }
                Remember(path, key, name);
                key.SetValue(name, value, RegistryValueKind.String);
            }

            public void RemoveVerb(string path) {
                var command = path + @"\command";
                Clear(command, "");
                Clear(path, "", "Icon", "MultiSelectModel");
            }

            private void Clear(string path, params string[] names) {
                using var key = classes.OpenSubKey(path, writable: true);
                if (key == null) { return; }
                foreach (var name in names) {
                    if (key.GetValue(name) == null) { continue; }
                    Remember(path, key, name);
                    key.DeleteValue(name, false);
                }
                DeleteEmpty(path);
            }

            private void DeleteEmpty(string path) {
                using var key = classes.OpenSubKey(path);
                if (key is { SubKeyCount: 0, ValueCount: 0 }) { classes.DeleteSubKey(path, false); }
            }

            private bool RollBack() {
                bool complete = true;
                while (Undo.TryPop(out var undo)) {
                    try { undo(); }
                    catch (Exception) { complete = false; }
                }
                return complete;
            }
        }

        internal static ExplorerDefaultAction ReadDefaultExplorerAction(RegistryKey shell) {
            var verb = shell?.GetValue("") as string;
            if (string.Equals(verb, "VhdAttach-Open", StringComparison.OrdinalIgnoreCase)) { return ExplorerDefaultAction.Open; }
            if (string.Equals(verb, "VhdAttach-Attach", StringComparison.OrdinalIgnoreCase)) { return ExplorerDefaultAction.Attach; }
            if (string.Equals(verb, "VhdAttach-AttachReadOnly", StringComparison.OrdinalIgnoreCase)) { return ExplorerDefaultAction.AttachReadOnly; }
            if (string.Equals(verb, "VhdStudio-Maintain", StringComparison.OrdinalIgnoreCase)) { return ExplorerDefaultAction.Maintain; }
            return ExplorerDefaultAction.WindowsDefault;
        }

        internal static ExplorerDefaultAction ParseDefaultExplorerAction(string value, bool iso) {
            if (!Enum.TryParse<ExplorerDefaultAction>(value, out var action) || !Enum.IsDefined(action)
                || (iso && (action == ExplorerDefaultAction.Attach || action == ExplorerDefaultAction.Maintain))) {
                throw new ArgumentException("Invalid default Explorer action.");
            }
            return action;
        }

        internal static void WriteDefaultExplorerAction(RegistryKey shell, ExplorerDefaultAction action, bool iso) {
            ParseDefaultExplorerAction(action.ToString(), iso);
            if (action == ExplorerDefaultAction.WindowsDefault) {
                // Preserve another application's default. Only reset a verb owned by VHD Studio.
                if (ReadDefaultExplorerAction(shell) != ExplorerDefaultAction.WindowsDefault) {
                    shell.SetValue("", "mount");
                }
                return;
            }
            var verb = action == ExplorerDefaultAction.Maintain ? "VhdStudio-Maintain" : "VhdAttach-" + action;
            using (var command = shell.OpenSubKey(verb + @"\command")) {
                if (string.IsNullOrEmpty(command?.GetValue("") as string)) {
                    throw new InvalidOperationException("The default Explorer action must have a registered command.");
                }
            }
            shell.SetValue("", verb);
        }

    }
}
