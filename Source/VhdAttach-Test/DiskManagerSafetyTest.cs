using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttach.Storage;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class DiskManagerSafetyTest {
        [TestMethod]
        public void ExplicitSelectionNeverFallsBackToAnotherDiskOrAReusedNumber() {
            var physical = new DiskInfo { Number = 0 };
            var image = new DiskInfo { Number = 7, IsVirtual = true, Location = @"D:\work.vhdx" };
            DiskInfo[] disks = [physical, image];
            Assert.AreSame(image, DiskManagerForm.FindSelection(disks, null, null));
            Assert.AreSame(physical, DiskManagerForm.FindSelection(disks, 0, null));
            Assert.AreSame(image, DiskManagerForm.FindSelection(disks, 7, @"D:\WORK.vhdx"));
            Assert.IsNull(DiskManagerForm.FindSelection(disks, 9, null));
            Assert.IsNull(DiskManagerForm.FindSelection(disks, 0, image.Location));
            Assert.IsNull(DiskManagerForm.FindSelection(disks, 7, @"D:\removed.vhdx"));
        }

        [TestMethod]
        public void RepairMethodFailureCannotBecomeAFilesystemResult() {
            var unsupported = Assert.ThrowsExactly<InvalidOperationException>(() => StorageManager.CheckMethodResult(1u));
            StringAssert.Contains(unsupported.Message, "not supported");
            Assert.ThrowsExactly<InvalidOperationException>(() => StorageManager.CheckMethodResult(2u));
            Assert.ThrowsExactly<InvalidOperationException>(() => StorageManager.CheckMethodResult(null));
        }

        [TestMethod]
        public void RepairReportsOutputOnlyAfterProviderSuccess() {
            StorageManager.CheckMethodResult(0u);
            Assert.AreEqual("No errors found.", StorageManager.RepairStatus(4u));
            StringAssert.Contains(StorageManager.RepairStatus(1u), "fixed");
            StringAssert.Contains(StorageManager.RepairStatus(6u), "spot fix");
            StringAssert.Contains(StorageManager.RepairStatus(7u), "spot fix");
            StringAssert.Contains(StorageManager.RepairStatus(13u), "offline");
            foreach (var output in new object[] { null, 3u, 9u, uint.MaxValue }) {
                Assert.ThrowsExactly<InvalidOperationException>(() => StorageManager.RepairStatus(output));
            }
        }

        [TestMethod]
        [DataRow("Clean", "Clear-Disk", "Disk 12")]
        [DataRow("Delete", "Remove-Partition", "Partition 3")]
        [DataRow("Format", "Format-Volume", "Format")]
        public void DestructiveActionsIdentifyTheDiskAndRequireTyping(string operation, string command, string virtualToken) {
            var disk = new DiskInfo { Number = 12, Model = "Model ABC", SerialNumber = "SN987", Size = 1L << 36 };
            var partition = new PartitionInfo { PartitionNumber = 3 };
            var args = operation == "Format" ? DiskManagerForm.FormatArguments("NTFS", "Joe's", quick: false) : null;
            var prompt = DiskManagerForm.Confirmation(disk, "Erase", operation, partition, args);
            Assert.AreEqual("Disk 12", prompt.Required);
            foreach (var value in new[] { "Disk 12", disk.Model, disk.SerialNumber, Ui.FormatSize(disk.Size) }) {
                StringAssert.Contains(prompt.Message, value);
            }
            StringAssert.Contains(prompt.Command, command);
            if (operation == "Format") { StringAssert.Contains(prompt.Command, "-FileSystem NTFS -NewFileSystemLabel 'Joe''s' -Full"); }
            disk.IsVirtual = true;
            Assert.AreEqual(virtualToken, DiskManagerForm.Confirmation(disk, "Erase", operation, partition, args).Required);
        }

        [TestMethod]
        public void RetrimAndSpotFixRequirePhysicalUnlock() {
            var disk = new DiskInfo();
            foreach (string command in new[] { "Retrim", "SpotFix", "Clean", "Delete", "Format" }) {
                Assert.IsFalse(DiskManagerForm.AllowsOperation(disk, command, physicalUnlocked: false));
                Assert.IsTrue(DiskManagerForm.AllowsOperation(disk, command, physicalUnlocked: true));
            }
            Assert.IsTrue(DiskManagerForm.AllowsOperation(disk, "Scan", physicalUnlocked: false));
        }

        [TestMethod]
        public void VolumeActionsRejectChangedTargetsAndNewProtections() {
            var disk = new DiskInfo { IsVirtual = true };
            var selected = new PartitionInfo { VolumeObjectPath = "volume A" };
            var fresh = new PartitionInfo { VolumeObjectPath = "volume B" };
            string Change() => StorageManager.ConfirmVolume(disk, selected, fresh, forChange: true);
            Assert.ThrowsExactly<InvalidOperationException>(() => Change());
            fresh.VolumeObjectPath = selected.VolumeObjectPath;
            Assert.AreEqual("volume A", Change());
            fresh.IsReadOnly = true;
            Assert.ThrowsExactly<InvalidOperationException>(() => Change());
            fresh.IsReadOnly = false;
            fresh.ProtectedReason = "holds a page file";
            Assert.ThrowsExactly<InvalidOperationException>(() => Change());
            fresh.ProtectedReason = null;
            disk.IsBoot = true;
            Assert.ThrowsExactly<InvalidOperationException>(() => Change());
            disk.IsBoot = false;
            fresh.AccessPaths.Add(@"\\?\Volume{D33372CB-0FBA-4B58-9EB4-7B0296972D0B}\");
            Assert.ThrowsExactly<InvalidOperationException>(() => Change());
        }
    }
}
