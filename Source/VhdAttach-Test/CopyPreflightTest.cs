using System;
using System.ComponentModel;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    public sealed class CopyPreflightTest {
        private const string Source = @"Q:\images\important.vsux";
        private const string Destination = @"R:\backups\new image.vhdx";

        [TestMethod]
        public void SameDriveLetterWarnsWithoutNeedingDeviceAccess() {
            var warning = CopyPreflight.Warning(Source, @"q:\backup\copy.vhdx", _ => throw new AssertFailedException());
            StringAssert.Contains(warning, "share a disk");
        }

        [TestMethod]
        public void DifferentPartitionsWarnIfAnyExtentSharesADisk() {
            var warning = CopyPreflight.Warning(Source, Destination, path => path switch {
                Source => [0, 3],
                @"R:\backups" => [5, 3],
                _ => throw new AssertFailedException("Inspect the destination folder before the copy exists."),
            });
            StringAssert.Contains(warning, "share a disk");
        }

        [TestMethod]
        public void KnownDisjointDisksNeedNoWarning() {
            Assert.IsNull(CopyPreflight.Warning(Source, Destination, path => path == Source ? [0, 1] : [3]));
        }

        [TestMethod]
        public void FailedOrMissingDiskInformationWarnsInsteadOfAssumingDifferentDrives() {
            StringAssert.Contains(CopyPreflight.Warning(Source, Destination, _ => throw new Win32Exception(5)), "could not confirm");
            StringAssert.Contains(CopyPreflight.Warning(Source, Destination, _ => throw new NotSupportedException()), "could not confirm");
            StringAssert.Contains(CopyPreflight.Warning(Source, Destination, path => path == Source ? [0] : []), "could not confirm");
            StringAssert.Contains(CopyPreflight.Warning(Source, Destination, path => path == Source ? [uint.MaxValue] : [1]), "could not confirm");
        }

        [TestMethod]
        public void RemoteRecoveryFolderIsRejectedWithoutProbingTheShare() {
            var error = Assert.ThrowsExactly<IOException>(() => CopyPreflight.RequireRecoveryFolder(@"\\server\share\recovery"));
            Assert.IsInstanceOfType<NotSupportedException>(error.InnerException);
            StringAssert.Contains(error.Message, "local physical drive");
        }
    }
}
