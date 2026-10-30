using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public class ExplorerDefaultActionTest {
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
