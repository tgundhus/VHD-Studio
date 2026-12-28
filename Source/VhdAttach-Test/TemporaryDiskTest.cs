using System;
using System.IO;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class TemporaryDiskTest {
        private static TemporaryDisk Session(string extension = ".vhdx") =>
            new(Guid.NewGuid(), @"D:\Images\system" + extension, new PathGuard.FileIdentity(1, 2, 3).Token,
                new PathGuard.FileIdentity(1, 4, 5).Token, Guid.NewGuid());

        private static VirtualDiskDetails Child(TemporaryDisk disk) => new() {
            Kind = VirtualDiskKind.Differencing, AttachedPathError = 55, ParentResolved = true,
            ParentLocations = { disk.Parent }, VirtualDiskId = disk.DiskId, Identifier = Guid.NewGuid(),
        };

        [TestMethod]
        public void SessionsRecoverOnlyTheirOwnSiblingPaths() {
            var disk = Session();
            var json = JsonSerializer.Serialize(disk);
            Assert.AreEqual(disk, TemporaryDisk.Decode(disk.Id.ToString("N"), json));
            Assert.AreEqual($@"D:\Images\system.temporary-{disk.Id:N}.vhdx", disk.Child);
            Assert.IsNull(TemporaryDisk.Decode(Guid.NewGuid().ToString("N"), json));
            Assert.IsNull(TemporaryDisk.Decode(disk.Id.ToString("N"), json[..^1]));
            Assert.IsNull(TemporaryDisk.Decode(disk.Id.ToString("N"), JsonSerializer.Serialize(disk with { ChildIdentity = disk.ParentIdentity })));
        }

        [TestMethod]
        [DataRow(@"\\server\images\base.vhdx")]
        [DataRow(@"D:\Images\locked.vsux")]
        [DataRow(@"D:\Images\file:stream.vhd")]
        [DataRow(@"..\base.vhdx")]
        public void OnlyOrdinaryLocalImagePathsCanStartSessions(string path) {
            Assert.IsFalse(TemporaryDisk.Supported(path));
        }

        [TestMethod]
        public void UnfinishedAndReplacedChildrenCannotBeDiscardedOrReattached() {
            var disk = Session();
            var details = Child(disk);
            disk.ValidateChild(disk.ChildIdentity, details);
            var pending = disk with { DiskId = Guid.Empty, ChildIdentity = null };
            Assert.IsFalse(TemporaryDisk.Decode(disk.Id.ToString("N"), JsonSerializer.Serialize(pending)).Ready);
            Assert.ThrowsExactly<IOException>(() => pending.ValidateChild(disk.ChildIdentity, details));
            Assert.ThrowsExactly<IOException>(() => disk.ValidateChild(disk.ParentIdentity, details));
            details.VirtualDiskId = Guid.NewGuid();
            Assert.ThrowsExactly<IOException>(() => disk.ValidateChild(disk.ChildIdentity, details));
            details.VirtualDiskId = disk.DiskId;
            details.ParentLocations[0] = @"D:\Other\system.vhdx";
            Assert.ThrowsExactly<IOException>(() => disk.ValidateChild(disk.ChildIdentity, details));
        }

        [TestMethod]
        public void MergeHandoffRefusesAnotherChildOrParentBeforeOpeningFiles() {
            var disk = Session();
            Assert.ThrowsExactly<IOException>(() => disk.VerifyMergeSelection(Session().Child, disk.Parent));
            Assert.ThrowsExactly<IOException>(() => disk.VerifyMergeSelection(disk.Child, @"D:\Images\other.vhdx"));
        }

        [TestMethod]
        public void SafeDetachChecksTheDiskIdEvenIfItsFileWasReused() {
            var disk = Session();
            var attached = Child(disk);
            attached.AttachedPath = @"\\.\PhysicalDrive2";
            attached.AttachedPathError = 0;
            disk.ValidateIdentity(disk.ChildIdentity, attached);
            attached.VirtualDiskId = Guid.NewGuid();
            Assert.ThrowsExactly<IOException>(() => disk.ValidateIdentity(disk.ChildIdentity, attached));
        }

        [TestMethod]
        public void LegacyChildrenUseVhdIdentityAndRequireCleanVerifiedDetach() {
            var disk = Session(".vhd");
            var details = Child(disk);
            Assert.ThrowsExactly<IOException>(() => disk.ValidateChild(disk.ChildIdentity, details));
            details.Identifier = disk.DiskId;
            disk.ValidateChild(disk.ChildIdentity, details);
            details.NeedsLogReplay = true;
            Assert.ThrowsExactly<IOException>(() => disk.ValidateChild(disk.ChildIdentity, details));
            details.NeedsLogReplay = false;
            details.AttachedPathError = 5;
            Assert.ThrowsExactly<IOException>(() => disk.ValidateChild(disk.ChildIdentity, details));
            details.AttachedPathError = 0;
            details.AttachedPath = @"\\.\PhysicalDrive4";
            Assert.ThrowsExactly<InvalidOperationException>(() => disk.ValidateChild(disk.ChildIdentity, details));
        }
    }
}
