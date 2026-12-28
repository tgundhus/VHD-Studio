using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [DoNotParallelize]
    public class MainFormLogRecoveryTest {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [TestMethod]
        [DataRow(".vhdx", true)]
        [DataRow(".AVHDX", false)]
        public void PendingLog_LeavesOnlySupportedRecoveryCommandsAvailable(string extension, bool canUseAttach) {
            // Use a structural fixture only. Selecting or refreshing it must not require a provider open.
            var path = ScratchDisk.NewPath(extension);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) {
                stream.Write(VsuxRecoveryTest.CreateStructuralFixture());
            }
            var previous = Medo.Configuration.RecentFiles.NoRegistryWrites;
            try {
                Medo.Configuration.RecentFiles.NoRegistryWrites = true;
                VsuxRecoveryTest.AddPendingLog(path, masked: false, keepVhdx: true);
                var hash = ScratchDisk.HashFile(path);
                using var guard = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                Assert.IsTrue(VhdxHeader.NeedsLogReplay(path));
                VsuxCreationTest.RunSta(() => {
                    using var form = new MainForm();
                    // Simulate switching from an image with ordinary disk operations enabled.
                    foreach (var command in new[] { "mnuAutomount", "mnuDrive", "mnuDetach", "mnuProtectVsux" }) {
                        Field<ToolStripItem>(form, command).Enabled = true;
                    }
                    Invoke(form, "SelectImage", new FileInfo(path));
                    AssertPendingCommands(form, path, canUseAttach);
                    Invoke(form, "tmrUpdateMenu_Tick", null, EventArgs.Empty);
                    AssertPendingCommands(form, path, canUseAttach);
                    Invoke(form, "UpdateData", path);
                    AssertPendingCommands(form, path, canUseAttach);

                    // Use an in-memory startup list. No service command or real registration is needed.
                    foreach (var readOnly in new[] { true, false }) {
                        Invoke(form, "UpdateAutoMountMenu", new FileWithOptions(path) { ReadOnly = readOnly }, null);
                        Assert.IsTrue(Field<ToolStripItem>(form, "mnuAutomount").Enabled);
                        Assert.AreEqual(true, Field<ToolStripItem>(form, "mnuAutomount").Tag);
                        Assert.IsTrue(Field<ToolStripItem>(form, "mnuAutomountDisable").Enabled);
                        Assert.IsFalse(Field<ToolStripItem>(form, "mnuAutomountNormal").Enabled);
                        Assert.IsFalse(Field<ToolStripItem>(form, "mnuAutomountReadonly").Enabled);
                    }
                    Invoke(form, "UpdateAutoMountMenu", null, null);
                    Assert.IsFalse(Field<ToolStripItem>(form, "mnuAutomount").Enabled);
                    Assert.IsNull(Field<ToolStripItem>(form, "mnuAutomount").Tag);

                    typeof(MainForm).GetField("VhdFileName", PrivateInstance).SetValue(form, null);
                    Invoke(form, "UpdateData", (object)null);
                    Assert.IsFalse(Field<ToolStripItem>(form, "mnuAttach").Enabled);
                    Assert.IsFalse(Field<ToolStripItem>(form, "mnuMaintenance").Enabled);
                    Assert.IsTrue(Field<ToolStripItem>(form, "mnuProtectVsux").Available, "The recovery-only menu must reset with the selection.");
                });
                Assert.AreEqual(hash, ScratchDisk.HashFile(path));
            } finally {
                Medo.Configuration.RecentFiles.NoRegistryWrites = previous;
                File.Delete(path); // Only this test's newly created, unmounted fixture.
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void PendingVsux_ReportsRecoveryWithoutCompanionAndTracksWriters(bool masked) {
            var folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("VhdStudioPendingVsux-").FullName);
            var path = VsuxRecoveryTest.CreatePendingImageAt(folder, masked).Path;
            try {
                var hash = ScratchDisk.HashFile(path);
                Assert.IsFalse(File.Exists(path + ".json"));
                VsuxCreationTest.RunSta(() => {
                    using var form = new MainForm();
                    // Avoid SelectImage entirely so this test cannot write Recent Files.
                    typeof(MainForm).GetField("VhdFileName", PrivateInstance).SetValue(form, path);
                    Invoke(form, "UpdateData", path);
                    AssertVsuxState(form, pending: true);
                    using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
                        Invoke(form, "tmrUpdateMenu_Tick", null, EventArgs.Empty);
                        AssertVsuxState(form, pending: false);
                    }
                    Invoke(form, "tmrUpdateMenu_Tick", null, EventArgs.Empty);
                    AssertVsuxState(form, pending: true);
                });
                Assert.AreEqual(hash, ScratchDisk.HashFile(path));
            } finally {
                File.Delete(path);
                Directory.Delete(folder);
            }
        }

        private static void AssertVsuxState(MainForm form, bool pending) {
            var status = Field<ListView>(form, "list").Items.Cast<ListViewItem>().Single(item => item.Text == "Status").SubItems[1].Text;
            StringAssert.Contains(status, pending ? "Pending VHDX log" : "image is in use");
            Assert.AreEqual(pending, Field<ToolStripItem>(form, "mnuAttach").Enabled);
            Assert.AreEqual(pending && !StrictSafety.Enabled, Field<ToolStripItem>(form, "mnuVsuxRepair").Available);
            Assert.AreEqual(pending, Field<ToolStripItem>(form, "mnuVsuxRecover").Available);
            foreach (var name in new[] { "mnuDetach", "mnuDrive", "mnuAutomount", "mnuVsuxConvert", "mnuVsuxBackup", "mnuVsuxPortable" }) {
                Assert.IsFalse(Field<ToolStripItem>(form, name).Enabled, name);
            }
        }

        private static void AssertPendingCommands(MainForm form, string path, bool canUseAttach) {
            Assert.AreEqual(path, Field<string>(form, "VhdFileName"));
            StringAssert.Contains(form.Text, Path.GetFileName(path));
            Assert.IsTrue(Field<ListView>(form, "list").Items.Cast<ListViewItem>()
                .Any(item => item.SubItems[1].Text.Contains("Pending VHDX log")));
            Assert.AreEqual(canUseAttach, Field<ToolStripItem>(form, "mnuAttach").Enabled);
            Assert.IsTrue(Field<ToolStripItem>(form, "mnuRefresh").Enabled);
            var maintenance = Field<ToolStripSplitButton>(form, "mnuMaintenance");
            Assert.IsTrue(maintenance.Enabled);
            var repair = maintenance.DropDownItems.Cast<ToolStripItem>().Single(item => item.Available);
            StringAssert.StartsWith(repair.Text, "Repair");
            foreach (var command in new[] { "mnuAutomount", "mnuDrive", "mnuDetach", "mnuProtectVsux" }) {
                Assert.IsFalse(Field<ToolStripItem>(form, command).Enabled, command + " must stay disabled.");
            }
        }

        private static T Field<T>(MainForm form, string name) => (T)typeof(MainForm).GetField(name, PrivateInstance).GetValue(form);
        private static void Invoke(MainForm form, string name, params object[] arguments) {
            var result = typeof(MainForm).GetMethod(name, PrivateInstance).Invoke(form, arguments);
            MainFormRefreshTest.Wait(result as System.Threading.Tasks.Task ?? form.RefreshTask);
        }
    }
}
