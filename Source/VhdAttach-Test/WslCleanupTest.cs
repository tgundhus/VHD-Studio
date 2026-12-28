using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class WslCleanupTest {
        [TestMethod]
        public void DiscoversLocalDistroNamesWithoutFollowingExternalPaths() {
            Assert.AreEqual(@"D:\Linux\ext4.vhdx", WslCleanup.DistributionPath(@"\\?\D:\Linux", null));
            Assert.AreEqual(@"D:\Linux\data.vhdx", WslCleanup.DistributionPath(@"D:\Linux", "data.vhdx"));
            Assert.IsNull(WslCleanup.DistributionPath(@"\\server\share", null));
            Assert.IsNull(WslCleanup.DistributionPath(@"D:\Linux", @"..\other.vhdx"));
            Assert.IsNull(WslCleanup.DistributionPath(@"D:\Linux", "other.vsux"));
        }

        [TestMethod]
        public void ElevationMustPreserveTheWindowsAccountAndCannotSupplyAJob() {
            string[] args = ["VhdStudio.exe", "/WslCleanup", "S-1-5-21-1"];
            Assert.IsTrue(WslCleanupForm.SameAccount(args, "S-1-5-21-1"));
            Assert.IsFalse(WslCleanupForm.SameAccount(args, "S-1-5-21-2"));
            Assert.IsFalse(WslCleanupForm.SameAccount([.. args, "disk.vhdx"], "S-1-5-21-1"));
        }

        [TestMethod]
        public void BatchCountsEachImageOnceAndReservesSpaceForEveryCopy() {
            var a = new WslCleanup.Image("Ubuntu", @"D:\a\ext4.vhdx", new(1, 1, 0), 2048);
            var b = new WslCleanup.Image("Debian", @"D:\b\ext4.vhdx", new(1, 2, 0), 4096);
            const long required = 256L * 1024 * 1024 + 6144;
            Assert.ThrowsExactly<IOException>(() => WslCleanup.Plan([a, b], @"E:\Backup", required - 1));
            var jobs = WslCleanup.Plan([a, b, a], @"E:\Backup", required);
            Assert.AreEqual(2, jobs.Length);
            Assert.AreNotEqual(jobs[0].Backup, jobs[1].Backup);
            Assert.AreEqual(@"E:\Backup", Path.GetDirectoryName(jobs[0].Backup));
            Assert.AreEqual(".vhdx", Path.GetExtension(jobs[1].Backup));
            Assert.ThrowsExactly<OperationCanceledException>(() => WslCleanup.Compact(jobs[0], null, new CancellationToken(true)));
        }

        [TestMethod]
        public void OnlyOfflineCleanDynamicVhdxCanBeCompacted() {
            var image = new VirtualDiskDetails { Format = "VHDX", Kind = VirtualDiskKind.Dynamic, AttachedPathError = 55 };
            WslCleanup.RequireEligible(image);
            image.AttachedPathError = 5;
            Assert.ThrowsExactly<IOException>(() => WslCleanup.RequireEligible(image));
            image.AttachedPathError = 55;
            image.IsLoaded = true;
            Assert.ThrowsExactly<IOException>(() => WslCleanup.RequireEligible(image));
            image.IsLoaded = false;
            image.NeedsLogReplay = true;
            Assert.ThrowsExactly<IOException>(() => WslCleanup.RequireEligible(image));
            image.NeedsLogReplay = false;
            image.Kind = VirtualDiskKind.Differencing;
            Assert.ThrowsExactly<IOException>(() => WslCleanup.RequireEligible(image));
            image.Kind = VirtualDiskKind.Fixed;
            Assert.ThrowsExactly<IOException>(() => WslCleanup.RequireEligible(image));
        }
    }
}
