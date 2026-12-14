using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachCommon;

namespace VhdAttachTest {

    [TestClass]
    public class MaintenanceLogBackupTest {
        private string Folder;

        [TestInitialize]
        public void Initialize() {
            this.Folder = PathGuard.GetLongPath(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "VhdStudioReplayBackup-" + Guid.NewGuid().ToString("N"))).FullName);
        }

        [TestCleanup]
        public void Cleanup() {
            if (this.Folder == null || !Directory.Exists(this.Folder)) { return; }
            foreach (var file in Directory.GetFiles(this.Folder)) { File.Delete(file); }
            Directory.Delete(this.Folder); // Only the uniquely created flat directory of disposable fixtures.
        }

        private string PendingImage(bool native = false, bool validLog = true) {
            var fixture = VsuxRecoveryTest.CreatePendingImageAt(this.Folder, masked: false, validLog: validLog, native: native);
            var path = Path.ChangeExtension(fixture.Path, ".vhdx");
            File.Move(fixture.Path, path, overwrite: false);
            return path;
        }

        [TestMethod]
        public void Maintenance_PendingLogOffersReplayWithoutOtherRepairs() {
            var source = this.PendingImage();
            var original = ScratchDisk.HashFile(source);
            using var guard = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            VsuxCreationTest.RunSta(() => {
                using var form = new VhdAttach.MaintenanceForm(source);
                var tasks = VsuxCreationTest.Descendants(form).OfType<ListBox>().Single();
                tasks.SelectedItem = "Repair";
                var buttons = VsuxCreationTest.Descendants(form).OfType<Button>().ToList();
                Assert.IsTrue(buttons.Any(b => b.Enabled && b.Text.Trim() == "Replay log"));
                Assert.IsFalse(buttons.Any(b => b.Text.Contains("parent") || b.Text.Contains("Reset identifier")));
                Assert.IsTrue(VsuxCreationTest.Descendants(form).OfType<Label>().Any(l => l.Text.Contains("pending log")));
                tasks.SelectedItem = "Resize";
                Assert.IsFalse(VsuxCreationTest.Descendants(form).OfType<Button>().Any(b => b.Text.Contains("Resize now")));
            });
            Assert.AreEqual(original, ScratchDisk.HashFile(source));
        }

        [TestMethod]
        public void ReplayBackup_PreservesExactPendingBytesAndBlocksWritersUntilDisposed() {
            var source = this.PendingImage();
            var original = ScratchDisk.HashFile(source);
            var backup = VirtualDiskBackup.GetDefaultBackupPath(source);
            using (var selection = new VirtualDiskBackup.PendingLogReplay(source)) {
                selection.CreateBackup(backup, null, CancellationToken.None);
                Assert.IsTrue(VhdxHeader.NeedsLogReplay(backup));
                Assert.IsNull(PlainFile.GetProblem(backup));
                foreach (var path in new[] { source, backup }) {
                    Assert.ThrowsExactly<IOException>(() => File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
                }
            }
            Assert.AreEqual(original, ScratchDisk.HashFile(source));
            Assert.AreEqual(original, ScratchDisk.HashFile(backup));
        }

        [TestMethod]
        public void OrdinaryBackup_PreservesPendingCopyButStopsUnrelatedOperations() {
            var source = this.PendingImage();
            var backup = VirtualDiskBackup.GetDefaultBackupPath(source);
            var error = Assert.ThrowsExactly<IOException>(() => VirtualDiskBackup.Create(source, backup, null, CancellationToken.None));
            StringAssert.Contains(error.Message, backup);
            StringAssert.Contains(error.Message, "pending");
            Assert.AreEqual(ScratchDisk.HashFile(source), ScratchDisk.HashFile(backup));
        }

        [TestMethod]
        public void OrdinaryBackup_ReportsAndRetainsVerifiedBytesIfWindowsCannotOpenThem() {
            var source = Path.Combine(this.Folder, "unreadable.vhdx");
            File.WriteAllBytes(source, new byte[256 * 1024]);
            var backup = VirtualDiskBackup.GetDefaultBackupPath(source);
            var error = Assert.ThrowsExactly<IOException>(() => VirtualDiskBackup.Create(source, backup, null, CancellationToken.None));
            StringAssert.Contains(error.Message, backup);
            Assert.AreEqual(ScratchDisk.HashFile(source), ScratchDisk.HashFile(backup));
        }

        [TestMethod]
        public void ReplayBackup_RequiresAValidPendingHeaderAndAnIdleSource() {
            var clean = Path.Combine(this.Folder, "clean.vhdx");
            File.WriteAllBytes(clean, VsuxRecoveryTest.CreateStructuralFixture());
            Assert.ThrowsExactly<InvalidDataException>(() => new VirtualDiskBackup.PendingLogReplay(clean).Dispose());
            var pending = this.PendingImage();
            using (File.OpenHandle(pending, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
                Assert.ThrowsExactly<IOException>(() => new VirtualDiskBackup.PendingLogReplay(pending).Dispose());
            }
        }

        [TestMethod]
        public void ReplayBackup_FailedBackupNeverAllowsReplayOrOverwritesDestination() {
            var source = this.PendingImage();
            var original = ScratchDisk.HashFile(source);
            var backup = VirtualDiskBackup.GetDefaultBackupPath(source);
            File.WriteAllText(backup, "existing");
            using var selection = new VirtualDiskBackup.PendingLogReplay(source);
            Assert.ThrowsExactly<IOException>(() => selection.CreateBackup(backup, null, CancellationToken.None));
            Assert.ThrowsExactly<IOException>(selection.Replay);
            Assert.AreEqual("existing", File.ReadAllText(backup));
            Assert.AreEqual(original, ScratchDisk.HashFile(source));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DataRow(true)]
        [DataRow(false)]
        public void ReplayBackup_WindowsReplaysOnlyTheOriginalAndAlwaysKeepsTheVerifiedCopy(bool validLog) {
            ScratchDisk.RequireElevation();
            var source = this.PendingImage(native: true, validLog: validLog);
            var original = ScratchDisk.HashFile(source);
            var backup = VirtualDiskBackup.GetDefaultBackupPath(source);
            using (var selection = new VirtualDiskBackup.PendingLogReplay(source)) {
                selection.CreateBackup(backup, null, CancellationToken.None);
                Assert.AreEqual(original, ScratchDisk.HashFile(source));
                Assert.AreEqual(original, ScratchDisk.HashFile(backup));
                if (validLog) {
                    selection.Replay();
                    Assert.IsFalse(VhdxHeader.Read(source).HasPendingLog);
                    Assert.ThrowsExactly<IOException>(selection.Replay);
                } else {
                    var error = Assert.Throws<Exception>(selection.Replay, "Windows must refuse a log with no valid sequence.");
                    Assert.IsTrue(error is IOException or InvalidDataException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or NotSupportedException, error.ToString());
                }
            }
            Assert.IsTrue(VhdxHeader.NeedsLogReplay(backup));
            Assert.AreEqual(original, ScratchDisk.HashFile(backup));
        }
    }
}
