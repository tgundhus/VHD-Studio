using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachCommon;
using VhdAttachService;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class AutoAttachQueueTest {
        [TestMethod]
        [DataRow(@"/retry=301/C:\test.vhdx")]
        [DataRow("/readonly")]
        [DataRow("/readonly/")]
        public void MalformedEntryCannotHideOtherImagesOrBecomeAPartialSave(string malformed) {
            string[] saved = [@"D:\first.vhd", malformed, @"/readonly/D:\last.vhdx"];
            var snapshot = ServiceSettings.ReadAutoAttachSettings(() => saved);
            Assert.AreEqual(2, snapshot.Entries.Length);
            Assert.AreEqual(saved[0], snapshot.Entries[0].ToString());
            Assert.AreEqual(saved[2], snapshot.Entries[1].ToString());
            StringAssert.Contains(snapshot.Error, "entry 2");
            Assert.ThrowsExactly<IOException>(() => snapshot.RequireComplete());
            Assert.AreEqual(malformed, saved[1]);
        }

        [TestMethod]
        public void UnreadableAutoMountSettingsAreDistinctFromAnEmptyList() {
            var denied = ServiceSettings.ReadAutoAttachSettings(() => throw new UnauthorizedAccessException("Denied"));
            Assert.IsEmpty(denied.Entries);
            StringAssert.Contains(denied.Error, "Denied");
            Assert.ThrowsExactly<IOException>(() => denied.RequireComplete());
            Assert.IsEmpty(ServiceSettings.ReadAutoAttachSettings(() => []).RequireComplete());
        }

        [TestMethod]
        [DataRow("removed")]
        [DataRow("read-only")]
        [DataRow("identity")]
        [DataRow("folder")]
        public void DelayedAttemptDropsRevokedSettingsBeforeProbingDisk(string change) {
            var saved = new FileWithOptions(@"D:\disk.vhdx") { AutoAttachIdentity = "approved" };
            var queue = new AutoAttachQueue([saved]);
            Assert.IsTrue(queue.Take(0, out var first, out _));
            Assert.IsTrue(queue.Retry(first, 0, new IOException("Not ready")));
            var changed = new FileWithOptions(saved.ToString());
            if (change == "read-only") { changed.ReadOnly = true; }
            if (change == "identity") { changed.AutoAttachIdentity = "replacement"; }
            if (change == "folder") { changed.MountFolder = @"C:\Mount"; }
            Assert.IsTrue(queue.Take(1000, out var retry, out _));
            var result = retry.Attempt(() => change == "removed" ? [] : [changed],
                _ => throw new AssertFailedException("Stale entry reached the disk probe."), _ => false);
            Assert.IsFalse(result.Attached);
            StringAssert.Contains(result.Status, "removed or changed");
        }

        [TestMethod]
        public void SettingsAreRecheckedAtCommitAfterPotentiallySlowProviderOpen() {
            bool attached = false;
            Assert.ThrowsExactly<ImageChangedException>(() =>
                AttachHelper.WithCurrentSettings(() => false, () => attached = true));
            Assert.IsFalse(attached);
            AttachHelper.WithCurrentSettings(() => true, () => attached = true);
            Assert.IsTrue(attached);
        }

        [TestMethod]
        public void AttachedWithoutRequestedMappingIsNeverReportedAsSuccess() {
            var file = new FileWithOptions(@"D:\disk.vhdx") { MountFolder = @"C:\Mount\Data" };
            var request = new AutoAttachQueue.Request(file, 2);
            var failure = Assert.ThrowsExactly<StartupFolderException>(() =>
                request.Attempt(() => [file], _ => true,
                    f => AttachHelper.HasMountFolder([@"C:\Mount\Data2\", @"D:\"], f.MountFolder)));
            StringAssert.Contains(failure.Message, file.MountFolder);
            var queue = new AutoAttachQueue([]);
            Assert.IsFalse(queue.Retry(request, 0, failure), "A partial success must not cause a second permanent attach.");
            var unknown = Assert.ThrowsExactly<StartupFolderException>(() =>
                request.Attempt(() => [file], _ => true, _ => throw new IOException("Volume enumeration failed")));
            Assert.IsFalse(queue.Retry(request, 0, unknown));
            StringAssert.Contains(unknown.Message, "Volume enumeration failed");
            var result = request.Attempt(() => [file], _ => true,
                f => AttachHelper.HasMountFolder([@"C:\Mount\data\"], f.MountFolder));
            Assert.IsTrue(result.Attached);
        }

        [TestMethod]
        public void DelayRoundTripsAndDoesNotHoldUpAnotherImage() {
            var slow = new FileWithOptions(@"\\server\share\slow.vhdx") { RetryDelaySeconds = 300 };
            var fast = new FileWithOptions(@"D:\fast.vhdx");
            var queue = new AutoAttachQueue([new FileWithOptions(slow.ToString()), fast]);
            Assert.IsTrue(queue.Take(0, out var first, out _));
            Assert.AreEqual(300, first.File.RetryDelaySeconds);
            Assert.IsTrue(queue.Retry(first, 10, new IOException()));
            Assert.IsTrue(queue.Take(10, out var second, out var wait));
            Assert.AreSame(fast, second.File);
            Assert.AreEqual(0, wait);
            Assert.IsTrue(queue.Retry(second, 20, new IOException()));
            Assert.IsTrue(queue.Take(20, out var retry, out wait));
            Assert.AreSame(fast, retry.File);
            Assert.AreEqual(1000, wait);
            Assert.IsTrue(queue.Take(1020, out _, out wait));
            Assert.AreEqual(298990, wait);
        }

        [TestMethod]
        public void RetriesAreBoundedAndLegacySettingsKeepTheAutomaticDefault() {
            var entry = new FileWithOptions(@"/readonly/D:\test.vhdx");
            Assert.AreEqual(0, entry.RetryDelaySeconds);
            Assert.AreEqual(@"/readonly/D:\test.vhdx", entry.ToString());
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new FileWithOptions(@"/retry=301/D:\test.vhdx"));
            Assert.ThrowsExactly<ArgumentException>(() => new FileWithOptions(@"/retry=-1/D:\test.vhdx"));
            var queue = new AutoAttachQueue([entry]);
            foreach (var expected in new[] { 0, 1000, 3000, 5000, 7000 }) {
                Assert.IsTrue(queue.Take(0, out var request, out var actual));
                Assert.AreEqual(expected, actual);
                queue.Retry(request, 0, new IOException());
            }
            Assert.IsFalse(queue.Take(0, out _, out _));
        }

        [TestMethod]
        public void StopDuringRetryMarksOnlyUnfinishedEntriesAndDoesNotRequeue() {
            var slow = new FileWithOptions(@"D:\slow.vhdx") { RetryDelaySeconds = 300 };
            var other = new FileWithOptions(@"D:\other.vhdx");
            var queue = new AutoAttachQueue([slow, other]);
            Assert.IsTrue(queue.Take(0, out var first, out _));
            Assert.IsTrue(queue.Retry(first, 0, new IOException()));
            Assert.IsTrue(queue.Take(0, out var second, out _));
            Assert.IsTrue(queue.Retry(second, 0, new IOException()));
            Assert.IsTrue(queue.Take(0, out var current, out var wait));
            Assert.AreEqual(1000, wait);
            var results = new Dictionary<string, string> {
                [slow.FileName] = "Retrying",
                [@"D:\done.vhdx"] = "Attached",
            };
            queue.Interrupt(current, results);
            StringAssert.StartsWith(results[slow.FileName], "Interrupted");
            StringAssert.StartsWith(results[other.FileName], "Interrupted");
            Assert.AreEqual("Attached", results[@"D:\done.vhdx"]);
            Assert.IsFalse(queue.Take(300000, out _, out _));
        }

        [TestMethod]
        public void LastStartupResultMatchesExactPathAndKeepsCompleteReason() {
            string[] lines = [@"D:\data.vhdx|Attached", @"D:\data.vhd|Failed · server | offline"];
            Assert.AreEqual("Failed · server | offline", ServiceSettings.FindAutoAttachResult(lines, @"d:\DATA.vhd"));
            Assert.IsNull(ServiceSettings.FindAutoAttachResult(lines, @"D:\data"));
        }
    }
}
