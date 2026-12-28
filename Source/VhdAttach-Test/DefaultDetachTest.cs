using System;
using System.ComponentModel;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using VhdAttachCommon;
using VhdAttachService;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class DefaultDetachTest {
        [TestMethod]
        public void NestedImageCheckSeesFoldersAndLettersAfterTheFirstMountPoint() {
            const string paths = "C:\\Mounts\\数据\\\0P:\\\0C:\\Other\\\0\0";
            var buffer = (paths + "stale").ToCharArray();
            CollectionAssert.AreEqual(new[] { @"C:\Mounts\数据\", @"P:\", @"C:\Other\" }, Volume.ParseAccessPaths(buffer, paths.Length));
            Assert.AreEqual(0, Volume.ParseAccessPaths(['\0'], 1).Length);
        }

        [TestMethod]
        [DataRow("missing")]
        [DataRow("flush")]
        [DataRow("dismount")]
        public void UntrackedDiskStopsBeforeDetachWhenVolumeChecksFail(string failure) {
            var detached = false;
            using var handle = new SafeFileHandle(new IntPtr(1), ownsHandle: false);
            void Detach() => AttachHelper.DetachWithPolicy(force: false, requireVerification: false, verifySession: false,
                verify => {
                    using var locks = VolumeLock.AcquireCore(["volume"], ["drive"], false, verify, false,
                        _ => failure == "missing" ? null : handle, _ => true,
                        _ => failure != "flush", _ => failure != "dismount");
                    detached = true;
                }, () => Assert.Fail("An untracked image has no session to clear."));

            if (failure == "missing") { Assert.ThrowsExactly<IOException>(Detach); }
            else { Assert.ThrowsExactly<Win32Exception>(Detach); }
            Assert.IsFalse(detached);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void OrdinaryAndAutomationDetachVerifyUntrackedImages(bool requireVerification) {
            bool? verified = null;
            AttachHelper.DetachWithPolicy(false, requireVerification, false, verify => verified = verify,
                () => Assert.Fail("An untracked image has no session to clear."));
            Assert.AreEqual(true, verified);
        }
    }
}
