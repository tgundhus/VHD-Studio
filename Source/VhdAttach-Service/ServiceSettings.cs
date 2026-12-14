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


        public static FileWithOptions[] AutoAttachVhdList {
            get {
                var lines = new List<string>();
                foreach (var subkeyPath in new[] { RootSubkeyPath, Branding.LegacySettingsSubkeyPath }) { //falls back to VHD Attach 4.x list until first save
                    using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(subkeyPath, false)) {
                        var fileArray = rk?.GetValue("AutoAttachVhdList", null) as string[];
                        if (fileArray != null) { lines.AddRange(fileArray); break; }
                    }
                }
                var files = new List<FileWithOptions>();
                foreach (var line in lines) {
                    if (!string.IsNullOrEmpty(line.Trim())) {
                        files.Add(new FileWithOptions(line));
                    }
                }
                return files.ToArray();
            }
            set {
                var lines = new List<string>();
                foreach (var file in value) {
                    lines.Add(file.ToString());
                }
                using (RegistryKey rk = RootRegistryKey.CreateSubKey(RootSubkeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree)) {
                    if (rk != null) {
                        rk.SetValue("AutoAttachVhdList", lines.ToArray(), RegistryValueKind.MultiString);
                    }
                }
            }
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
