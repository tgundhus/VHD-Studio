using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttach.Storage;
using VhdAttachCommon;

namespace VhdAttachTest {
    // Synthetic drive snapshots only. These tests never call discovery or PnP.
    [TestClass]
    public sealed class ExternalDriveTest {
        private const string First = @"X:\A.vhdx";
        private const string Second = @"Y:\B.vsux";
        private const string Volume = @"\\?\Volume{643b735a-02a8-4c15-84a3-8698c66dce8f}\";
        private static readonly ExternalDrive.Disk Disk = new(7, "USB device", "Disk path", Guid.NewGuid(), "Serial", "Unique", 1000);
        private static PathGuard.FileIdentity Id(string path) => new(13, path == First ? 33UL : 41UL, 0);

        private static ExternalDrive Drive(params string[] paths) {
            var ids = new Dictionary<string, PathGuard.FileIdentity>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths) { ids.Add(path, Id(path)); }
            return new ExternalDrive(Disk, "USB", [Volume, @"X:\", @"Y:\", @"C:\Mount\USB\"], ids);
        }

        [TestMethod]
        public void AllDriveLettersAndMountFoldersUseFullPathBoundaries() {
            var drive = Drive();
            Assert.IsTrue(drive.ContainsImage(First));
            Assert.IsTrue(drive.ContainsImage(Second));
            Assert.IsTrue(drive.ContainsImage(@"C:\MOUNT\usb\folder\disk.vhdx"));
            Assert.IsFalse(drive.ContainsImage(@"C:\Mount\USB2\disk.vhdx"));
            Assert.IsFalse(drive.ContainsImage(@"C:\Mount\USB\..\other.vsux"));
            Assert.IsFalse(drive.ContainsImage(@"\\server\share\disk.vhdx"));
            Assert.IsFalse(drive.ContainsImage("X:relative.vhd"));
        }

        [TestMethod]
        public void ReusedDiskNumberAndChangedMountsInvalidateThePlan() {
            var drive = Drive();
            foreach (var different in new[] {
                Disk with { Id = "different device" }, Disk with { Serial = "other" }, Disk with { Container = Guid.NewGuid() },
                Disk with { Size = 8192 }, Disk with { Number = 8 }, Disk with { DevicePath = "different disk path" },
            }) {
                var replacement = new ExternalDrive(different, "USB", drive.Volumes, new());
                Assert.ThrowsExactly<IOException>(() => drive.Validate([replacement], 0, Id));
            }
            var moved = new ExternalDrive(Disk, "USB", [Volume, @"Z:\"], new());
            Assert.ThrowsExactly<IOException>(() => drive.Validate([moved], 0, Id));
            Assert.ThrowsExactly<IOException>(() => drive.Validate([], 0, Id));
        }

        [TestMethod]
        public void CheckFirstImageSecondImageAndFinalEjectIndependently() {
            var drive = Drive(Second, First);
            drive.Validate([Drive(First, Second)], 0, Id);
            drive.Validate([Drive(Second)], 1, Id);
            drive.Validate([Drive()], 2, Id);
            Assert.ThrowsExactly<IOException>(() => drive.Validate([Drive(First, Second)], 1, Id));
            Assert.ThrowsExactly<IOException>(() => drive.Validate([Drive(First)], 1, Id));
            Assert.ThrowsExactly<IOException>(() => drive.Validate([Drive(@"X:\new.iso")], 2, Id));
            Assert.ThrowsExactly<IOException>(() => drive.GetImageIdentity(@"X:\new.iso"));
        }

        [TestMethod]
        public void FileIdentityIsRequiredEvenAfterDetaching() {
            var drive = Drive(First);
            var replacement = Id(First) with { IdHigh = 81 };
            Assert.ThrowsExactly<IOException>(() => drive.Validate([Drive()], 1, _ => replacement));
            var mounted = new ExternalDrive(Disk, "USB", drive.Volumes, new() { { First, replacement } });
            Assert.ThrowsExactly<IOException>(() => drive.Validate([mounted], 0, Id));
        }

        [TestMethod]
        [DataRow(@"\\.\PHYSICALDRIVE8", @"USBSTOR\DISK\SECOND")]
        [DataRow(@"\\.\PHYSICALDRIVE8", @"SCSI\DISK\UAS")]
        [DataRow(@"SCSI\CDROM\UNKNOWN", null)]
        [DataRow(null, null)]
        public void UnidentifiedHardwareCouldShareAUsbEnclosure(string device, string pnp) {
            var disk = new ExternalDrive.Device(@"\\.\PHYSICALDRIVE7", "USB disk", Disk.Container);
            var unknown = new ExternalDrive.Device(device, pnp, Guid.Empty);
            var error = Assert.ThrowsExactly<IOException>(() => ExternalDrive.RequireCompleteInventory([disk, unknown], new()));
            StringAssert.Contains(error.Message, "Safely Remove Hardware");
        }

        [TestMethod]
        public void IndependentVirtualDiskIdentificationExcludesUnrelatedVirtualDevices() {
            var disk = new ExternalDrive.Device(@"\\.\PHYSICALDRIVE7", "USB disk", Disk.Container);
            var virtualDisk = new ExternalDrive.Device(@"\\.\PHYSICALDRIVE8", null, Guid.Empty);
            ExternalDrive.RequireCompleteInventory([disk, virtualDisk], new() { virtualDisk.DevicePath });
            Assert.ThrowsExactly<IOException>(() => ExternalDrive.RequireCompleteInventory([disk, virtualDisk], new() { disk.DevicePath }));
        }

        [TestMethod]
        public void AnUnavailableDeviceDoesNotAuthorizeOrBlockADifferentOne() {
            var drive = Drive(First);
            var other = new ExternalDrive(Disk with { Id = "other" }, "USB", drive.Volumes, new());
            var current = ExternalDrive.InspectCandidates(new[] { 1, 2, 3, 4 }, n => n switch {
                1 => throw new UnauthorizedAccessException(),
                2 => null,
                3 => other,
                _ => throw new IOException("Unsupported dependency"),
            });
            Assert.AreEqual(1, current.Length);
            Assert.AreSame(other, current[0]);
            Assert.ThrowsExactly<IOException>(() => drive.Validate(current, 0, Id));
        }

        [TestMethod]
        public void WhenNoDeviceCanBeInspectedTheFailureRemainsVisible() {
            var error = Assert.ThrowsExactly<IOException>(() => ExternalDrive.InspectCandidates(
                new[] { 1, 2 }, n => n == 1 ? null : throw new IOException("USB volume unreadable")));
            StringAssert.Contains(error.Message, "USB volume unreadable");
            StringAssert.Contains(error.Message, "Keep the drive connected");
            Assert.AreEqual(0, ExternalDrive.InspectCandidates(Array.Empty<int>(), _ => Drive()).Length);
        }

        [TestMethod]
        public void AdditionalStorageProviderAttachmentBlocksRemovalEvenWhenTheNativeListIsEmpty() {
            var drive = Drive(First);
            drive.ConfirmReportedImages([null, @"C:\Other\unrelated.vhdx", @"C:\Mount\USB\A.vhdx"], path => {
                Assert.AreEqual(@"C:\Mount\USB\A.vhdx", path);
                return Id(First);
            });
            Assert.ThrowsExactly<IOException>(() => Drive().ConfirmReportedImages([First], Id));
            Assert.ThrowsExactly<IOException>(() => drive.ConfirmReportedImages([Second], Id));
        }

        [TestMethod]
        [DataRow(@"disk.vhd")]
        [DataRow(@"files\one.avhdx")]
        [DataRow(@"install.iso")]
        [DataRow(@"private.VSUX")]
        public void DependenciesResolveAgainstTheirOwnPartition(string relative) {
            var partition = new PartitionInfo { AccessPaths = [Volume, @"C:\Mount\USB\", @"Y:\"] };
            Assert.AreEqual(@"Y:\" + relative, ExternalDriveImages.ResolvePath(partition, relative));
            partition.AccessPaths = [Volume, @"C:\Mount\USB\"];
            Assert.ThrowsExactly<IOException>(() => ExternalDriveImages.ResolvePath(partition, relative));
        }

        [TestMethod]
        [DataRow(@"..\disk.vhdx")]
        [DataRow(@"other:stream.iso")]
        [DataRow(@"X:\wrong.vsux")]
        [DataRow(@"\\server\share\wrong.vhdx")]
        [DataRow(@"metadata.json")]
        public void AmbiguousImagePathCannotBecomeADetachTarget(string relative) {
            var partition = new PartitionInfo { AccessPaths = [Volume, @"Y:\"] };
            Assert.ThrowsExactly<IOException>(() => ExternalDriveImages.ResolvePath(partition, relative));
        }

        [TestMethod]
        public void WindowsMustConfirmRemovalAndVetoesRemainVisible() {
            Assert.IsTrue(ExternalDrive.HeldForRemoval(0x400, 47));
            Assert.IsFalse(ExternalDrive.HeldForRemoval(0x408, 47));
            Assert.IsFalse(ExternalDrive.HeldForRemoval(0x400, 22));
            Assert.IsFalse(ExternalDrive.HeldForRemoval(0, 0));
            var veto = ExternalDrive.VetoMessage(0x17, 3, "Editor");
            StringAssert.Contains(veto, "Editor");
            StringAssert.Contains(veto, "Keep the drive connected");
        }
    }
}
