using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public class ExplorerDefaultActionTest {
        private static readonly string AppCommand = "\"" + Path.Combine(AppContext.BaseDirectory, Branding.ApplicationExe) + "\" ";
        private static readonly ExplorerMenu Vhd = new(ExplorerDefaultAction.Attach, true, false, true, Attach: true);
        private static readonly ExplorerMenu Iso = new(ExplorerDefaultAction.AttachReadOnly, true, true, true);

        [TestMethod]
        public void EffectiveCommandsAreCheckedSeparatelyAndIncludeTheSwitches() {
            var settings = new ExplorerSettings(Vhd, Iso);
            var warning = settings.CheckDefaults(extension => extension switch {
                ".vhd" => AppCommand + "/attach \"%1\"",
                ".vhdx" => AppCommand + "\"%1\"",
                ".iso" => AppCommand + "/attach \"%1\"",
                _ => throw new InvalidOperationException(),
            });
            StringAssert.Contains(warning, ".vhdx —");
            StringAssert.Contains(warning, ".iso —");
            Assert.IsFalse(warning.Contains(".vhd —"));
            Assert.AreEqual("", settings.CheckDefaults(ext => AppCommand + (ext == ".iso" ? "/readonly " : "") + "/attach \"%1\""));
            Assert.AreEqual("", settings.CheckDefaults(_ => AppCommand + "/explorer \"%1\""));
            StringAssert.Contains(settings.CheckDefaults(_ => null), ".vhdx");
            StringAssert.Contains(settings.CheckDefaults(_ => "\"SomeOtherProgram.exe\" /attach \"%1\""), ".vhd");
        }

        [TestMethod]
        public void SharedExplorerCommandDoesNotMaskAChangedAction() {
            var selected = new ExplorerSettings(Vhd, Iso);
            var saved = selected with { Vhd = Vhd with { Action = ExplorerDefaultAction.Open } };
            var warning = selected.CheckDefaults(_ => AppCommand + "/explorer \"%1\"", saved);
            StringAssert.Contains(warning, ".vhd —");
            StringAssert.Contains(warning, ".vhdx —");
            Assert.IsFalse(warning.Contains(".iso —"));
        }

        [TestMethod]
        public void DiagnosticsQueryEachExtensionAndExplainTheEffectiveAction() {
            var settings = new ExplorerSettings(Vhd, Iso);
            var queried = new List<string>();
            var rows = settings.Diagnose(extension => {
                queried.Add(extension);
                return extension switch {
                    ".vhd" => AppCommand + "/ATTACH \"%1\"",
                    ".vhdx" => AppCommand + "\"%1\"",
                    ".iso" => AppCommand + "/explorer \"%1\"",
                    _ => throw new AssertFailedException("Unexpected extension."),
                };
            });
            CollectionAssert.AreEqual(new[] { ".vhd", ".vhdx", ".iso" }, queried);
            Assert.IsTrue(rows[0].Matches);
            Assert.AreEqual(ExplorerDefaultAction.Attach, rows[1].Configured);
            Assert.AreEqual("Open in VHD Studio", rows[1].ResolvedText);
            Assert.AreEqual("Mismatch", rows[1].Status);
            Assert.AreEqual(AppCommand + "\"%1\"", rows[1].Command);
            Assert.AreEqual("Attach (read-only)", rows[2].ResolvedText);
            Assert.IsTrue(rows[2].Matches);
        }

        [TestMethod]
        public void DiagnosticsDistinguishStaleSharedHandlersFromWindowsDefaults() {
            var settings = new ExplorerSettings(Vhd with { Action = ExplorerDefaultAction.WindowsDefault });
            var launch = ExplorerSettings.ResolveLaunch(new[] { Branding.ApplicationExe, "/explorer", @"C:\test.vhdx" },
                settings.Vhd.Action, Iso.Action);
            var rows = settings.Diagnose(_ => AppCommand + "/explorer \"%1\"");
            Assert.AreEqual(ExplorerDefaultAction.Open, launch);
            Assert.AreEqual(launch, rows[1].Resolved.Value);
            Assert.IsFalse(rows[1].Matches);
            var stale = settings.Diagnose(_ => "\"C:\\Old install\\VhdStudio.exe\" /attach \"%1\"");
            Assert.AreEqual("Unconfirmed", stale[0].Status);
            Assert.IsTrue(settings.Diagnose(_ => "\"Other.exe\" \"%1\"")[0].Matches);
            StringAssert.Contains(settings.CheckDefaults(_ => stale[0].Command), ".vhdx");
        }

        [TestMethod]
        public void DiagnosticsDoNotConfirmMissingOrUnexpectedCommands() {
            var settings = new ExplorerSettings(Vhd, Iso);
            var rows = settings.Diagnose(extension => extension switch {
                ".vhd" => "  ",
                ".vhdx" => AppCommand + "/attach \"%1\" /detach",
                _ => AppCommand + "/attach \"%1\"",
            });
            Assert.IsNull(rows[0].Command);
            foreach (var row in rows) {
                Assert.IsFalse(row.Matches);
                Assert.AreEqual("Unconfirmed", row.Status);
            }
        }

        [TestMethod]
        public void DiagnosticsRefreshReplacesResultsAndClearsStaleCommandsOnFailure() {
            VsuxCreationTest.RunSta(() => {
                using var dialog = new ExplorerDiagnosticsForm();
                var settings = new ExplorerSettings(Vhd, Iso);
                dialog.CheckAssociations(() => settings, _ => AppCommand + "/explorer \"%1\"");
                var table = dialog.Controls.OfType<TableLayoutPanel>().Single();
                var command = table.Controls.OfType<TextBox>().Single(item => item.AccessibleName == ".vhdx command");
                var status = table.Controls.OfType<Label>().Single(item => item.AccessibleName == ".vhdx status");
                Assert.IsTrue(command.ReadOnly);
                Assert.AreEqual("Matches", status.Text);
                dialog.CheckAssociations(() => settings, _ => AppCommand + "\"%1\"");
                Assert.AreEqual("Mismatch", status.Text);
                Assert.AreEqual(AppCommand + "\"%1\"", command.Text);
                dialog.CheckAssociations(() => throw new IOException("Unavailable"), _ => throw new AssertFailedException("Query should not run."));
                Assert.AreEqual("", command.Text);
                Assert.AreEqual("", status.Text);
            });
        }

        [TestMethod]
        public void FailedRegistryUpdateRestoresCommandsAndLeavesUnrelatedValuesAlone() {
            WithScratchKey(classes => {
                const string verb = @"Windows.VhdFile\shell\VhdAttach-Open";
                const string app = @"Applications\VhdStudio.exe\shell\open\command";
                using (var key = classes.CreateSubKey(verb)) {
                    key.SetValue("", "Open");
                    key.SetValue("OtherValue", 9);
                }
                using (var command = classes.CreateSubKey(verb + @"\command")) {
                    command.SetValue("", @"%ProgramFiles%\Old.exe", RegistryValueKind.ExpandString);
                }
                var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                    ServiceSettings.RegistryChanges.Apply(classes, changes => {
                        changes.Set(app, "", "new.exe");
                        changes.RemoveVerb(verb);
                        throw new IOException("Simulated write failure.");
                    }));
                StringAssert.Contains(error.Message, "previous settings were restored");
                using var restored = classes.OpenSubKey(verb);
                Assert.AreEqual("Open", restored.GetValue(""));
                Assert.AreEqual(9, restored.GetValue("OtherValue"));
                using var original = restored.OpenSubKey("command");
                Assert.AreEqual(RegistryValueKind.ExpandString, original.GetValueKind(""));
                Assert.AreEqual(@"%ProgramFiles%\Old.exe", original.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                using var created = classes.OpenSubKey(app);
                Assert.IsNull(created);
            });
        }

        [TestMethod]
        public void RestoreWindowsAcceptsOtherHandlersAndReportsStaleAttach() {
            var settings = new ExplorerSettings(Vhd with { Action = ExplorerDefaultAction.WindowsDefault });
            Assert.AreEqual("", settings.CheckDefaults(_ => @"C:\Windows\Explorer.exe"));
            StringAssert.Contains(settings.CheckDefaults(_ => AppCommand + "/attach \"%1\""), ".vhdx");
        }

        [TestMethod]
        [DataRow("test.vhd", ExplorerDefaultAction.Attach, ExplorerDefaultAction.Attach)]
        [DataRow("my disk.VHDX", ExplorerDefaultAction.AttachReadOnly, ExplorerDefaultAction.AttachReadOnly)]
        [DataRow("test.vhdx", ExplorerDefaultAction.Maintain, ExplorerDefaultAction.Maintain)]
        [DataRow("test.vhdx", ExplorerDefaultAction.Open, ExplorerDefaultAction.Open)]
        [DataRow("installer.ISO", ExplorerDefaultAction.Attach, ExplorerDefaultAction.AttachReadOnly)]
        [DataRow("protected.vsux", ExplorerDefaultAction.Attach, ExplorerDefaultAction.Open)]
        [DataRow("other.txt", ExplorerDefaultAction.Attach, ExplorerDefaultAction.Open)]
        public void ExplorerHandlerHonorsOnlyTheSelectedFileType(string name, object action, object expected) {
            var path = @"C:\Images\" + name;
            var args = new[] { Branding.ApplicationExe, "/explorer", path };
            Assert.AreEqual((ExplorerDefaultAction)expected, ExplorerSettings.ResolveLaunch(args, (ExplorerDefaultAction)action, Iso.Action));
            Assert.AreEqual(ExplorerDefaultAction.Open, ExplorerSettings.ResolveLaunch(new[] { args[0], path }, Vhd.Action, Iso.Action));
            Assert.AreEqual(ExplorerDefaultAction.Open, ExplorerSettings.ResolveLaunch(new[] { args[0], "/OpenOrExit", path }, Vhd.Action, Iso.Action));
            Assert.AreEqual(ExplorerDefaultAction.Open, ExplorerSettings.ResolveLaunch(new[] { args[0], "/explorer", path, path }, Vhd.Action, Iso.Action));
        }

        [TestMethod]
        public void OnlyChangedMenusRequireElevationAndNoDiskPathsArePassed() {
            var saved = new ExplorerSettings(Vhd, Iso);
            Assert.IsFalse(saved.ChangesSince(saved).HasChanges);
            var changed = (saved with { Vhd = Vhd with { Action = ExplorerDefaultAction.Maintain, Maintain = true } }).ChangesSince(saved);
            Assert.IsNull(changed.Iso);
            Assert.IsTrue(changed.HasChanges);
            var start = changed.ElevationRequest();
            Assert.AreEqual("runas", start.Verb);
            Assert.AreEqual(2, start.ArgumentList.Count);
            Assert.AreEqual(ExplorerSettings.Switch, start.ArgumentList[0]);
            Assert.AreEqual(changed, JsonSerializer.Deserialize<ExplorerSettings>(start.ArgumentList[1]));
            Assert.IsTrue(new ExplorerSettings(Repair: true).HasChanges);
        }

        [TestMethod]
        public void DefaultChangesKeepExplicitOpenCommandAndRejectMissingCommands() {
            WithScratchKey(shell => {
                const string openCommand = "\"C:\\Program Files\\VHD Studio\\VhdStudio.exe\" \"%1\"";
                using (var command = shell.CreateSubKey(@"VhdAttach-Open\command")) { command.SetValue("", openCommand); }
                using (var command = shell.CreateSubKey(@"VhdAttach-Attach\command")) { command.SetValue("", "VhdStudio.exe /attach \"%1\""); }
                using (var command = shell.CreateSubKey(@"VhdAttach-AttachReadOnly\command")) {
                    command.SetValue("", "\"C:\\Program Files\\VHD Studio\\VhdStudio.exe\" /readonly /attach \"%1\"");
                }
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.Open, iso: false);
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.Attach, iso: false);
                Assert.AreEqual("VhdAttach-Attach", shell.GetValue(""));
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.AttachReadOnly, iso: false);
                Assert.AreEqual("VhdAttach-AttachReadOnly", shell.GetValue(""));
                Assert.AreEqual(ExplorerDefaultAction.AttachReadOnly, ServiceSettings.ReadDefaultExplorerAction(shell));
                using (var command = shell.OpenSubKey(@"VhdAttach-Open\command")) {
                    Assert.AreEqual(openCommand, command.GetValue(""), "An explicit Open must still open the application.");
                }
                Assert.ThrowsExactly<InvalidOperationException>(() => ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.Maintain, iso: false));
                Assert.AreEqual("VhdAttach-AttachReadOnly", shell.GetValue(""), "A missing command must not replace a working default.");
                using (var command = shell.CreateSubKey(@"VhdStudio-Maintain\command")) { command.SetValue("", "VhdStudio.exe /maintain \"%1\""); }
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.Maintain, iso: false);
                Assert.AreEqual("VhdStudio-Maintain", shell.GetValue(""));
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.WindowsDefault, iso: false);
                Assert.AreEqual("mount", shell.GetValue(""));
                Assert.AreEqual(ExplorerDefaultAction.WindowsDefault, ServiceSettings.ReadDefaultExplorerAction(shell));
            });
        }

        [TestMethod]
        public void WindowsDefaultPreservesAnotherApplicationsVerb() {
            WithScratchKey(shell => {
                shell.SetValue("", "OtherApplication-Open");
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.WindowsDefault, iso: false);
                Assert.AreEqual("OtherApplication-Open", shell.GetValue(""));
            });
        }

        [TestMethod]
        public void IsoDefaultsRejectWritableAttachMaintenanceAndInvalidValues() {
            WithScratchKey(shell => {
                shell.SetValue("", "mount");
                Assert.ThrowsExactly<ArgumentException>(() => ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.Attach, iso: true));
                Assert.ThrowsExactly<ArgumentException>(() => ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.Maintain, iso: true));
                Assert.ThrowsExactly<ArgumentException>(() => ServiceSettings.ParseDefaultExplorerAction("999", iso: false));
                Assert.ThrowsExactly<ArgumentException>(() => ServiceSettings.ParseDefaultExplorerAction("OtherApplication-Open", iso: false));
                Assert.AreEqual("mount", shell.GetValue(""));
                using (var command = shell.CreateSubKey(@"VhdAttach-AttachReadOnly\command")) { command.SetValue("", "VhdStudio.exe /readonly /attach \"%1\""); }
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.AttachReadOnly, iso: true);
                Assert.AreEqual(ExplorerDefaultAction.AttachReadOnly, ServiceSettings.ReadDefaultExplorerAction(shell));
                ServiceSettings.WriteDefaultExplorerAction(shell, ExplorerDefaultAction.WindowsDefault, iso: true);
                Assert.AreEqual("mount", shell.GetValue(""));
            });
        }

        [TestMethod]
        public void RepairRecreatesSelectedVerbAndRefreshesStaleCommandsWithoutTakingAssociations() {
            WithScratchKey(classes => {
                using var vhd = classes.CreateSubKey(@"Windows.VhdFile\shell");
                vhd.SetValue("", "VhdAttach-Attach");
                using (var stale = vhd.CreateSubKey(@"VhdAttach-Open\command")) { stale.SetValue("", "old.exe"); }
                using var iso = classes.CreateSubKey(@"Windows.IsoFile\shell");
                iso.SetValue("", "OtherApp-Open");
                using (var other = iso.CreateSubKey(@"OtherApp-Open\command")) { other.SetValue("", "other.exe"); }
                using var ext = classes.CreateSubKey(".vhdx");
                ext.SetValue("", "OtherApp.File");
                ServiceSettings.RepairExplorer(classes);
                ServiceSettings.RepairExplorer(classes);
                Assert.AreEqual("VhdAttach-Attach", vhd.GetValue(""));
                Assert.AreEqual("OtherApp-Open", iso.GetValue(""));
                Assert.AreEqual("OtherApp.File", ext.GetValue(""));
                Check(vhd, @"VhdAttach-Attach\command", AppCommand + "/attach \"%1\"");
                Check(vhd, @"VhdAttach-Open\command", AppCommand + "\"%1\"");
                Check(iso, @"OtherApp-Open\command", "other.exe");
                Check(classes, @"Applications\VhdStudio.exe\shell\open\command", AppCommand + "/explorer \"%1\"");
                foreach (var extension in new[] { ".vhd", ".vhdx", ".iso" }) {
                    using var handlers = classes.OpenSubKey(extension + @"\OpenWithProgids");
                    Assert.IsNotNull(handlers.GetValue(extension == ".iso" ? "Windows.IsoFile" : "Windows.VhdFile"));
                }
            });

            static void Check(RegistryKey root, string path, string expected) {
                using var key = root.OpenSubKey(path);
                Assert.AreEqual(expected, key?.GetValue(""), path);
            }
        }

        [TestMethod]
        public void InvalidIsoSelectionCannotCommitTheVhdChange() {
            WithScratchKey(classes => {
                ServiceSettings.WriteMenus(classes, Vhd, Iso);
                var newVhd = Vhd with { Action = ExplorerDefaultAction.Maintain, Maintain = true, Attach = false };
                Assert.ThrowsExactly<ArgumentException>(() => ServiceSettings.WriteMenus(classes, newVhd, Iso with { Action = ExplorerDefaultAction.Attach }));
                Assert.AreEqual(Vhd, ServiceSettings.ReadMenu(classes, iso: false));
                Assert.AreEqual(Iso, ServiceSettings.ReadMenu(classes, iso: true));
                ServiceSettings.WriteMenus(classes, newVhd, null);
                Assert.AreEqual(newVhd, ServiceSettings.ReadMenu(classes, iso: false));
                using var stale = classes.OpenSubKey(@"Windows.VhdFile\shell\VhdAttach-Attach");
                Assert.IsNull(stale);
                Assert.AreEqual(Iso, ServiceSettings.ReadMenu(classes, iso: true));
            });
        }

        [TestMethod]
        public void MixedOptionsPreflightAndUacCancellationDoNotSaveChanges() {
            var changes = new ExplorerSettings(Vhd, Iso);
            var entries = new[] { "sample.vhdx" };
            string message = null;
            Assert.IsFalse(changes.SaveOptions(entries, _ => new PipeResponse(true, "denied"),
                () => throw new AssertFailedException("Unexpected elevation"),
                _ => throw new AssertFailedException("Unexpected write"), error => message = error));
            StringAssert.Contains(message, "No changes were saved");
            Assert.IsFalse(changes.SaveOptions(entries, _ => new PipeResponse(false, ""), () => false,
                _ => throw new AssertFailedException("Unexpected write"), _ => Assert.Fail("UAC cancellation should keep Options open.")));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void LateAutoMountFailureIdentifiesExactlyWhichExplorerChangesWereSaved(bool disconnected) {
            string message = null;
            var changes = new ExplorerSettings(Vhd);
            var ok = changes.SaveOptions(Array.Empty<string>(), _ => new PipeResponse(false, ""), () => true,
                _ => disconnected ? throw new IOException("disconnected") : new PipeResponse(true, "denied"),
                error => message = error);
            Assert.IsFalse(ok);
            StringAssert.Contains(message, "saved for VHD and VHDX");
            StringAssert.Contains(message, "auto-mount");
            Assert.IsFalse(message.Contains("ISO"));
        }

        [TestMethod]
        public void AutoMountOnlyDoesNotElevateAndRetainsMountFolder() {
            var file = new FileWithOptions(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vhdx")) {
                MountFolder = Path.Combine(Path.GetTempPath(), "mount folder"), NoDriveLetter = true,
            };
            var row = new ListViewVhdItem(file) { IsReadOnly = true };
            file.ReadOnly = true;
            Assert.AreEqual(file.ToString(), row.GetSettingFileName());
            var saved = new ExplorerSettings().SaveOptions(new[] { row.GetSettingFileName() },
                _ => throw new AssertFailedException("No separate validation required."), () => throw new AssertFailedException("Unexpected elevation"),
                entries => { Assert.AreEqual(file.ToString(), entries[0]); return new PipeResponse(false, ""); }, _ => Assert.Fail());
            Assert.IsTrue(saved);
        }

        private static void WithScratchKey(Action<RegistryKey> check) {
            var path = @"Software\VhdStudioTests\" + Guid.NewGuid().ToString("N");
            try {
                using (var shell = Registry.CurrentUser.CreateSubKey(path)) { check(shell); }
            } finally {
                Registry.CurrentUser.DeleteSubKeyTree(path, false);
            }
        }
    }
}
