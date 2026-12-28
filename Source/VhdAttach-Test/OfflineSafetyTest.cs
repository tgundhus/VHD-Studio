using System;
using System.ComponentModel;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class OfflineSafetyTest {
        [TestMethod]
        [DataRow(5, null)]
        [DataRow(32, null)]
        [DataRow(0, "")]
        [DataRow(55, @"\\.\PhysicalDrive8")]
        public void UnknownAttachmentBlocksOfflineChanges(int code, string path) {
            var image = new VirtualDiskDetails { AttachedPathError = code, AttachedPath = path };
            Assert.IsNull(image.Attached);
            Assert.ThrowsExactly<IOException>(() => VirtualDiskImage.RequireDetached(image));
        }

        [TestMethod]
        public void OnlyExplicitDetachmentAllowsChanges() {
            var image = new VirtualDiskDetails { AttachedPath = @"\\.\PhysicalDrive8" };
            Assert.ThrowsExactly<InvalidOperationException>(() => VirtualDiskImage.RequireDetached(image));
            Assert.ThrowsExactly<IOException>(() => VirtualDiskImage.RequireDetached(new VirtualDiskDetails { AttachedPathError = 55, IsLoaded = true }));
            VirtualDiskImage.RequireDetached(new VirtualDiskDetails { AttachedPathError = 55 });
        }

        [TestMethod]
        public void DiscoveryMatchesRelativeParentAcrossFoldersAndChecksBothSidesOfMerge() {
            var scan = VirtualDiskImage.ScanDependents(@"D:\Dev\child.avhdx", [@"D:\Scratch\recent.vhdx", @"E:\Extra\"], @"D:\Base\parent.vhdx",
                folder => folder switch { @"D:\Scratch" => [@"D:\Scratch\new.AVHDX"], @"E:\Extra" => [@"E:\Extra\other.vhdx"], _ => [] },
                image => image.EndsWith("new.AVHDX", StringComparison.Ordinal) ? [@"..\Dev\child.avhdx"] : [@"\\?\d:\base\parent.vhdx"],
                path => path);
            Assert.AreEqual(@"D:\Scratch\new.AVHDX", scan.Dependents[0]);
            Assert.AreEqual(@"E:\Extra\other.vhdx", scan.Siblings[0]);
            Assert.ThrowsExactly<InvalidOperationException>(() => scan.VerifyBeforeChange(scan));
        }

        [TestMethod]
        public void MissingFoldersOrUnreadableDisksRequireReviewAndNewRisksStopTheOperation() {
            var scan = VirtualDiskImage.ScanDependents(@"D:\Dev\parent.vhdx", [@"D:\Lost\recent.vhdx"], null,
                folder => folder == @"D:\Lost" ? throw new DirectoryNotFoundException() : [@"D:\Dev\busy.vhdx", @"D:\Dev\ignore.txt"],
                _ => throw new UnauthorizedAccessException(), path => path);
            CollectionAssert.AreEquivalent(new[] { @"D:\Lost", @"D:\Dev\busy.vhdx" }, new System.Collections.Generic.List<string>(scan.Unreadable));
            Assert.ThrowsExactly<InvalidOperationException>(scan.RequireNoDependents);
            scan.VerifyBeforeChange(scan);
            var changed = scan with { Siblings = [@"D:\Dev\new.vhdx"] };
            Assert.ThrowsExactly<InvalidOperationException>(() => changed.VerifyBeforeChange(scan));
        }

        [TestMethod]
        public void FailedSpaceProbeStopsEvenWithAStaleLargeResult() {
            var failure = Assert.ThrowsExactly<IOException>(() => VirtualDiskBackup.ConfirmFreeSpace(false, long.MaxValue, 5));
            Assert.AreEqual(5, ((Win32Exception)failure.InnerException).NativeErrorCode);
            Assert.AreEqual(100L, VirtualDiskBackup.ConfirmFreeSpace(true, 100, 5));
        }

        [TestMethod]
        public void RemainingCopyAndUnverifiedTailMustFitTogetherWithReserve() {
            const long MiB = 1024 * 1024;
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.RequireRoom(300 * MiB, 40 * MiB, 32 * MiB));
            ResumableBackup.RequireRoom(328 * MiB, 40 * MiB, 32 * MiB);
        }
    }
}
