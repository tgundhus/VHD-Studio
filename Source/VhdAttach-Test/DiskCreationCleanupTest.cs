using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public class DiskCreationCleanupTest {
        private string Folder;

        [TestInitialize]
        public void Init() => this.Folder = Directory.CreateTempSubdirectory("VhdStudioCreate-").FullName;

        [TestCleanup]
        public void Cleanup() => Directory.Delete(this.Folder, true);

        [TestMethod]
        public void FixedVhd_ExistingDestinationIsUntouched() {
            var path = Path.Combine(this.Folder, "existing.vhd");
            File.WriteAllText(path, "precious");
            Assert.ThrowsExactly<IOException>(() => CreateFixedDiskForm.CreateVhd(path, 4096, () => false, _ => { }));
            Assert.AreEqual("precious", File.ReadAllText(path));
        }

        [TestMethod]
        public void FixedVhd_CancellationKeepsTheNewFilePinnedUntilDiscarded() {
            var path = Path.Combine(this.Folder, "cancel.vhd");
            var moved = Path.Combine(this.Folder, "moved.vhd");
            int checks = 0;
            Assert.IsFalse(CreateFixedDiskForm.CreateVhd(path, 4096, () => {
                if (++checks == 1) { return false; } // cancel after writing the body
                Assert.ThrowsExactly<IOException>(() => File.Move(path, moved));
                return true;
            }, _ => { }));
            Assert.AreEqual(2, checks);
            Assert.IsFalse(File.Exists(moved));
            Assert.IsFalse(File.Exists(path));
        }

        [TestMethod]
        public void FixedVhd_FailureDiscardsOnlyTheNewFile() {
            var path = Path.Combine(this.Folder, "failed.vhd");
            var failure = new IOException("Simulated failure");
            var error = Assert.ThrowsExactly<IOException>(() =>
                CreateFixedDiskForm.CreateVhd(path, 4096, () => throw failure, _ => { }));
            Assert.AreSame(failure, error);
            Assert.IsFalse(File.Exists(path));
        }

        [TestMethod]
        public void FixedVhd_SuccessRetainsBodyAndFooter() {
            var path = Path.Combine(this.Folder, "complete.vhd");
            Assert.IsTrue(CreateFixedDiskForm.CreateVhd(path, 4096, () => false, _ => { }));
            var bytes = File.ReadAllBytes(path);
            Assert.AreEqual(4096 + 512, bytes.Length);
            Assert.IsTrue(bytes.AsSpan(0, 4096).SequenceEqual(new byte[4096]));
            Assert.IsTrue(bytes.AsSpan(4096, 8).SequenceEqual("conectix"u8));
        }

        [TestMethod]
        public void ConversionVerification_ReportsAndKeepsAReplacementFile() {
            var path = Path.Combine(this.Folder, "converted.vhdx");
            File.WriteAllText(path, "replacement");
            var error = Assert.ThrowsExactly<IOException>(() =>
                VirtualDiskImage.VerifyConversion(path, new VirtualDiskDetails { VirtualSize = 4096 }, false));
            StringAssert.Contains(error.Message, path);
            Assert.AreEqual("replacement", File.ReadAllText(path));
        }

        [TestMethod]
        public void NativeCreate_AlreadyCancelledDoesNotStartCreation() {
            var path = Path.Combine(this.Folder, "cancel.vhdx");
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                VirtualDiskImage.Create(path, 64L << 20, false, null, new CancellationToken(true)));
            Assert.IsFalse(File.Exists(path));
        }
    }
}
