using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttachTest {
    [TestClass]
    public class LogRecoveryPromptTest {
        [STATestMethod]
        [TestCategory("Quick")]
        [DataRow(false)]
        [DataRow(true)]
        public void PendingImageDefaultsToCopyAndStrictModeExcludesMetadataReplay(bool strict) {
            using var prompt = LogRecoveryPrompt.CreateRecoveryChoice(strict);
            var methods = VsuxCreationTest.Descendants(prompt).OfType<ComboBox>().Single();
            Assert.AreEqual("Recover a VHDX copy…", methods.SelectedItem);
            CollectionAssert.AreEqual(new[] {
                "Recover a VHDX copy…", strict ? "Open Maintenance → Repair…" : "Repair original with metadata backup"
            }, methods.Items.Cast<string>().ToArray());
        }

        [TestMethod]
        public void Inspection_PumpsUiMessagesWhileWorkerReadsMetadata() {
            VsuxCreationTest.RunSta(() => {
                using var owner = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
                owner.Show();
                var uiThread = Environment.CurrentManagedThreadId;
                var workerThread = 0;
                var responsive = false;
                using var processed = new ManualResetEventSlim();
                var expected = new MetadataRecoveryInfo("example.vhdx", true, false, 8388608, 4194304);
                var info = LogRecoveryPrompt.InspectMetadata(owner, () => {
                    workerThread = Environment.CurrentManagedThreadId;
                    owner.BeginInvoke((Action)processed.Set);
                    responsive = processed.Wait(TimeSpan.FromSeconds(5));
                    return expected;
                });
                Assert.AreSame(expected, info);
                Assert.AreNotEqual(uiThread, workerThread);
                Assert.IsTrue(responsive, "The inspection blocked the UI thread.");
            });
        }

        [TestMethod]
        [DataRow(DialogResult.OK)]
        [DataRow(DialogResult.Cancel)]
        [DataRow(DialogResult.Abort)]
        public void RecoveryResult_OnlySuccessAllowsAttachment(DialogResult status) {
            var result = RecoveryResult.FromOperation(status, "example.vhdx");
            Assert.AreEqual(status, result.Status);
            Assert.AreEqual(status == DialogResult.OK ? "example.vhdx" : null, result.FileName);
        }

        [TestMethod]
        [DataRow(false, false, true, false, true, "unlocked and detached")]
        [DataRow(false, true, true, false, true, "unlocked and attached")]
        [DataRow(false, false, false, true, true, "unlocked and detached")]
        [DataRow(false, false, false, false, false, "original recovery file")]
        [DataRow(true, false, true, false, false, "image is locked")]
        public void InterruptedReadOnlyAttach_OffersLockOnlyWhenAvailable(bool locked, bool attached, bool embedded,
            bool companion, bool canLock, string expectedState) {
            var info = new VsuxInfo(locked, attached, null, Guid.NewGuid(), 4096) { HasEmbeddedPassword = embedded };
            var notice = LogRecoveryPrompt.AfterInterruptedAttach(info, companion);
            StringAssert.Contains(notice.State, expectedState);
            Assert.AreEqual(canLock, notice.CanLock);
        }

        [TestMethod]
        public void InterruptedReadOnlyAttach_UnknownStatusDoesNotOfferLock() {
            var notice = LogRecoveryPrompt.InspectAfterInterruptedAttach(ScratchDisk.NewPath(".vsux"));
            StringAssert.Contains(notice.State, "may still be unlocked");
            Assert.IsFalse(notice.CanLock);
        }

        [TestMethod]
        public void Maintenance_DisablesRecoveryWhileAnotherWriterHoldsTheImage() {
            var folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("VhdStudioBusyImage-").FullName);
            var path = VsuxRecoveryTest.CreatePendingImageAt(folder, masked: true).Path;
            try {
                var hash = ScratchDisk.HashFile(path);
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
                    var notice = LogRecoveryPrompt.InspectAfterInterruptedAttach(path);
                    StringAssert.Contains(notice.State, "image is in use");
                    Assert.IsFalse(notice.CanLock);
                    VsuxCreationTest.RunSta(() => {
                        using var form = new VsuxToolsForm(path) { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
                        form.Show();
                        var controls = VsuxCreationTest.Descendants(form).ToList();
                        Assert.IsFalse(controls.Single(c => c.Name == "RepairVsuxLogButton").Enabled);
                        Assert.IsFalse(controls.Single(c => c.Name == "RecoverVsuxButton").Enabled);
                        var text = string.Join("\n", controls.Select(control => control.Text));
                        StringAssert.Contains(text, "The image is in use");
                        Assert.IsFalse(text.Contains("VsuRecover.exe", StringComparison.Ordinal));
                    });
                }
                Assert.AreEqual(hash, ScratchDisk.HashFile(path));
            } finally {
                File.Delete(path);
                Directory.Delete(folder);
            }
        }
    }
}
