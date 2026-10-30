using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace VhdAttachCommon {
    internal enum ExplorerDefaultAction { WindowsDefault, Open, Attach, AttachReadOnly, Maintain }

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

        /// <summary>
        /// Returns true if VHD Studio is handling extension.
        /// </summary>
        public static bool ContextMenuVhd {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@".vhd\OpenWithProgids", RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadKey)) {
                    if (rk != null) {
                        var text = rk.GetValue("Windows.VhdFile", null) as string;
                        if (text != null) { return true; }
                    }
                    return false;
                }
            }
            set {
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@".vhd", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.CreateSubKey)) {
                        RegistryKey subKey = null;
                        try {
                            subKey = Registry.ClassesRoot.OpenSubKey(@".vhd\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.CreateSubKey);
                            if (subKey == null) { subKey = Registry.ClassesRoot.CreateSubKey(@".vhd\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree); }
                            subKey.SetValue("Windows.VhdFile", "", RegistryValueKind.String);
                        } finally {
                            if (subKey != null) { subKey.Close(); }
                        }
                    }

                    using (var rk = Registry.ClassesRoot.OpenSubKey(@".vhdx", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.CreateSubKey)) {
                        RegistryKey subKey = null;
                        try {
                            subKey = Registry.ClassesRoot.OpenSubKey(@".vhdx\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.CreateSubKey);
                            if (subKey == null) { subKey = Registry.ClassesRoot.CreateSubKey(@".vhdx\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree); }
                            subKey.SetValue("Windows.VhdFile", "", RegistryValueKind.String);
                        } finally {
                            if (subKey != null) { subKey.Close(); }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Returns true if VHD Studio is handling extension.
        /// </summary>
        public static bool ContextMenuIso {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@".iso\OpenWithProgids", RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadKey)) {
                    if (rk != null) {
                        var text = rk.GetValue("Windows.IsoFile", null) as string;
                        if (text != null) { return true; }
                    }
                    return false;
                }
            }
            set {
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@".iso\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.CreateSubKey | RegistryRights.SetValue)) {
                        RegistryKey subKey = null;
                        try {
                            subKey = Registry.ClassesRoot.OpenSubKey(@".iso\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.CreateSubKey);
                            if (subKey == null) { subKey = Registry.ClassesRoot.CreateSubKey(@".iso\OpenWithProgids", RegistryKeyPermissionCheck.ReadWriteSubTree); }
                            subKey.SetValue("Windows.IsoFile", "", RegistryValueKind.String);
                        } finally {
                            if (subKey != null) { subKey.Close(); }
                        }
                    }
                }
            }
        }


        public static bool ContextMenuVhdOpen {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell\VhdAttach-Open", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-Open")) {
                            keyMain.SetValue("", "Open in " + Branding.ProductName, RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" ""%1""", pathToVhdAttach), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-Open");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static bool ContextMenuVhdAttach {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell\VhdAttach-Attach", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-Attach")) {
                            keyMain.SetValue("", "Attach", RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" {1} ""%1""", pathToVhdAttach, "/attach"), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-Attach");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static bool ContextMenuVhdMaintain {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell\VhdStudio-Maintain")) {
                    return rk != null;
                }
            }
            set {
                using (var shell = Registry.ClassesRoot.CreateSubKey(@"Windows.VhdFile\shell")) {
                    if (value) {
                        using (var verb = shell.CreateSubKey("VhdStudio-Maintain")) {
                            verb.SetValue("", "Maintenance...");
                            verb.SetValue("Icon", "\"" + pathToVhdAttach + "\"");
                            verb.SetValue("MultiSelectModel", "Single");
                            using (var command = verb.CreateSubKey("command")) {
                                command.SetValue("", "\"" + pathToVhdAttach + "\" /maintain \"%1\"");
                            }
                        }
                    } else {
                        shell.DeleteSubKeyTree("VhdStudio-Maintain", false);
                    }
                }
            }
        }

        public static bool ContextMenuVhdAttachReadOnly {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell\VhdAttach-AttachReadOnly", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-AttachReadOnly")) {
                            keyMain.SetValue("", "Attach (read-only)", RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" {1} ""%1""", pathToVhdAttach, "/readonly /attach"), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-AttachReadOnly");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static bool ContextMenuVhdDetach {
            get {
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell\VhdAttach-Detach", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-Detach")) {
                            keyMain.SetValue("", "Detach", RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" {1} ""%1""", pathToVhdAttach, "/detach"), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-Detach");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static bool ContextMenuVhdDetachDrive {
            get {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) >= 6000002) { return false; } //if Windows 8 or higher, ignore
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Drive\shell\VhdAttach-DetachDrive", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) >= 6000002) { return; } //if Windows 8 or higher, ignore
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Drive\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-DetachDrive")) {
                            keyMain.SetValue("", "Detach drive", RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" {1} ""%1""", pathToVhdAttach, "/detachdrive"), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Drive\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-DetachDrive");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }


        public static bool ContextMenuIsoOpen {
            get {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) < 6000002) { return false; } //if lower than Windows 8, ignore
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell\VhdAttach-Open", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) < 6000002) { return; } //if lower than Windows 8, ignore
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-Open")) {
                            keyMain.SetValue("", "Open in " + Branding.ProductName, RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" ""%1""", pathToVhdAttach), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-Open");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static bool ContextMenuIsoAttachReadOnly {
            get {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) < 6000002) { return false; } //if lower than Windows 8, ignore
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell\VhdAttach-AttachReadOnly", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) < 6000002) { return; } //if lower than Windows 8, ignore
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-AttachReadOnly")) {
                            keyMain.SetValue("", "Attach", RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" {1} ""%1""", pathToVhdAttach, "/readonly /attach"), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-AttachReadOnly");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static bool ContextMenuIsoDetach {
            get {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) < 6000002) { return false; } //if lower than Windows 8, ignore
                using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell\VhdAttach-Detach", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey)) {
                    return (rk != null);
                }
            }
            set {
                if ((Environment.OSVersion.Version.Major * 1000000 + Environment.OSVersion.Version.Minor) < 6000002) { return; } //if lower than Windows 8, ignore
                if (value == true) {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        using (var keyMain = rk.CreateSubKey("VhdAttach-Detach")) {
                            keyMain.SetValue("", "Detach", RegistryValueKind.String);
                            keyMain.SetValue("Icon", @"""" + pathToVhdAttach + @"""", RegistryValueKind.String);
                            keyMain.SetValue("MultiSelectModel", "Document", RegistryValueKind.String);
                            using (var keyCommand = keyMain.CreateSubKey("command")) {
                                keyCommand.SetValue(null, string.Format(CultureInfo.InvariantCulture, @"""{0}"" {1} ""%1""", pathToVhdAttach, "/detach"), RegistryValueKind.String);
                            }
                        }
                    }
                } else {
                    using (var rk = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)) {
                        try {
                            rk.DeleteSubKeyTree("VhdAttach-Detach");
                        } catch (ArgumentException) { } //for cases when there is no such subkey.
                    }
                }
            }
        }

        public static ExplorerDefaultAction DefaultVhdAction {
            get {
                using (var shell = Registry.ClassesRoot.OpenSubKey(@"Windows.VhdFile\shell")) {
                    return ReadDefaultExplorerAction(shell);
                }
            }
            set {
                using (var shell = Registry.ClassesRoot.CreateSubKey(@"Windows.VhdFile\shell")) {
                    WriteDefaultExplorerAction(shell, value, iso: false);
                }
            }
        }

        public static ExplorerDefaultAction DefaultIsoAction {
            get {
                using (var shell = Registry.ClassesRoot.OpenSubKey(@"Windows.IsoFile\shell")) {
                    return ReadDefaultExplorerAction(shell);
                }
            }
            set {
                using (var shell = Registry.ClassesRoot.CreateSubKey(@"Windows.IsoFile\shell")) {
                    WriteDefaultExplorerAction(shell, value, iso: true);
                }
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
