using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class VolumeUsageTest {
        [TestMethod]
        public void FailedLockReportsCandidatesWithoutFlushingOrDismounting() {
            var busy = Assert.ThrowsExactly<VolumeInUseException>(() => VolumeLock.AcquireCore(
                ["volume"], ["X:"], false, true, false, _ => new(new IntPtr(1), false),
                _ => false, _ => throw new AssertFailedException(), _ => throw new AssertFailedException(),
                _ => [123, 123, 125]));
            CollectionAssert.AreEquivalent(new[] { 123, 125 }, busy.ProcessIds);
            var hint = VolumeUsage.Describe("123,125,123,invalid", id => id == 123 ? "Editor" : throw new ArgumentException());
            StringAssert.Contains(hint, "Editor (PID 123)");
            Assert.AreEqual(2, hint.Split("Editor").Length);
            StringAssert.Contains(VolumeUsage.Describe(null), "could not identify");
        }

        [TestMethod]
        public void NativeVolumeQueryRequiresCompleteBoundedResults() {
            nuint[] words = [4, 4, (nuint)Environment.ProcessId, 123, 123];
            var bytes = MemoryMarshal.AsBytes(words.AsSpan());
            CollectionAssert.AreEqual(new[] { 123 }, VolumeUsage.Parse(bytes));
            Assert.AreEqual(0, VolumeUsage.Parse(bytes[..^1]).Length);
            words[0] = uint.MaxValue;
            Assert.AreEqual(0, VolumeUsage.Parse(bytes).Length);
        }
    }
}
