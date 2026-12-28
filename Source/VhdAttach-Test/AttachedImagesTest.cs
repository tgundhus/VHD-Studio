using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class AttachedImagesTest {
        private static readonly PathGuard.FileIdentity Original = new(1, 2, 3);
        private static readonly PathGuard.FileIdentity Replacement = new(1, 4, 5);
        private const string Device = @"\\.\PhysicalDrive12";

        [TestMethod]
        public void DashboardNeverOffersAnActionOnAParentOrAmbiguousDependency() {
            var parent = new ExternalDriveImages.Attachment("volume", "base.vhdx", true);
            var child = new ExternalDriveImages.Attachment("volume", "working.avhdx", false);
            Assert.IsNull(AttachedImage.MountedFile([parent]));
            Assert.AreEqual(child, AttachedImage.MountedFile([parent, child]));
            Assert.IsNull(AttachedImage.MountedFile([child, child with { RelativePath = "other.vhdx" }]));
        }

        [TestMethod]
        public void StartupSettingIsIndependentOfLiveAccessAndFlagsReplacements() {
            var diskId = Guid.NewGuid();
            var entry = new FileWithOptions(@"D:\Data.vhdx") { AutoAttachIdentity = FileWithOptions.AutoAttachToken(Original, diskId) };
            Assert.AreEqual("Read/write", AttachedImage.StartupMode(@"d:\DATA.vhdx", Original, diskId, [entry]));
            Assert.AreEqual("Paused", AttachedImage.StartupMode(entry.FileName, Replacement, diskId, [entry]));
            Assert.AreEqual("Check image", AttachedImage.StartupMode(entry.FileName, null, diskId, [entry]));
            var iso = new FileWithOptions(@"D:\Disc.iso") { AutoAttachIdentity = Original.Token };
            Assert.AreEqual("Read-only", AttachedImage.StartupMode(iso.FileName, Original, null, [iso]));
            Assert.AreEqual("Not supported", AttachedImage.StartupMode(@"D:\Private.vsux", Original, diskId, []));
        }

        [TestMethod]
        public void StartupPausesForAnInPlaceRestoreWithANewDiskId() {
            var entry = new FileWithOptions(@"D:\Data.vhdx") { AutoAttachIdentity = FileWithOptions.AutoAttachToken(Original, Guid.NewGuid()) };
            Assert.AreEqual("Paused", AttachedImage.StartupMode(entry.FileName, Original, Guid.NewGuid(), [entry]));
            Assert.AreEqual("Check image", AttachedImage.StartupMode(entry.FileName, Original, null, [entry]));
        }

        [TestMethod]
        public void SafeDetachRequiresBothTheSameFileAndLiveDevice() {
            var image = new AttachedImage(Device, @"D:\Work.vhd", false, 123, @"W:\", "Off", false, Original, Guid.NewGuid());
            image.RequireCurrent(Original, Device.ToLowerInvariant(), image.DiskId);
            Assert.ThrowsExactly<IOException>(() => image.RequireCurrent(Replacement, Device, image.DiskId));
            Assert.ThrowsExactly<IOException>(() => image.RequireCurrent(Original, @"\\.\PhysicalDrive13", image.DiskId));
            Assert.IsFalse((image with { Identity = null }).CanDetach);
            Assert.IsFalse((image with { ReadOnly = null }).CanDetach);
            Assert.IsFalse((image with { FileName = null }).CanOpen);
            Assert.IsTrue((image with { FileName = @"D:\Protected.VSUX" }).IsVsux);
            Assert.IsTrue((image with { FileName = @"D:\Disc.iso", DiskId = null }).CanDetach);
        }

        [TestMethod]
        [DataRow("vhdx")]
        [DataRow("vhd")]
        [DataRow("vsux")]
        public void DetachRefusesAReusedFileAndDeviceWithADifferentDiskId(string extension) {
            var image = new AttachedImage(Device, @"D:\Work." + extension, false, 123, @"W:\", "Off", false, Original, Guid.NewGuid());
            image.RequireCurrent(Original, Device, image.DiskId);
            Assert.ThrowsExactly<IOException>(() => image.RequireCurrent(Original, Device, Guid.NewGuid()));
            Assert.IsFalse((image with { DiskId = null }).CanDetach);
            Assert.IsFalse((image with { DiskId = Guid.Empty }).CanDetach);
        }
    }
}
