using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachCommon;
using VhdAttachService;

namespace VhdAttachTest {
    [TestClass]
    public class AutoAttachRecoveryTest {
        [TestMethod]
        public void LegacyEntryNeedsExplicitConfirmationEvenAfterAnotherSave() {
            var path = ScratchDisk.NewPath(".iso");
            File.WriteAllBytes(path, [1, 2, 3]);
            try {
                using var caller = PipeCaller.ForService();
                var saved = new FileWithOptions(path) { ReadOnly = true };
                var unchanged = new FileWithOptions(saved.ToString());
                AttachHelper.PrepareAutoAttachEntry(unchanged, saved, caller, requireIdentity: true);
                Assert.IsTrue(unchanged.NeedsIdentityConfirmation);
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(unchanged, null, caller, requireIdentity: true),
                    "A stale Options list must not reauthorize a legacy path removed since the list was opened.");
                Assert.IsFalse(AttachHelper.TryAutoAttach(unchanged, out var reason));
                StringAssert.Contains(reason, "Confirm image");
                unchanged.NoDriveLetter = true;
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(unchanged, saved, caller));
                unchanged.AutoAttachIdentity = unchanged.ReadAutoAttachIdentity();
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(unchanged, saved, caller));
                unchanged.ConfirmIdentity = true;
                var submitted = new FileWithOptions(unchanged.ToString());
                AttachHelper.PrepareAutoAttachEntry(submitted, saved, caller, requireIdentity: true);
                var persisted = new FileWithOptions(submitted.ToString());
                Assert.IsFalse(persisted.ConfirmIdentity);
                Assert.IsFalse(persisted.NeedsIdentityConfirmation);
                Assert.IsTrue(persisted.ReadOnly && persisted.NoDriveLetter);
                Assert.AreEqual(PathGuard.GetIdentity(path).Token, persisted.AutoAttachIdentity);
            } finally { File.Delete(path); }
        }

        [TestMethod]
        public void CopiedImageCannotInheritOrSilentlyReplaceStartupApproval() {
            var path = ScratchDisk.NewPath(".iso");
            var original = ScratchDisk.NewPath(".iso");
            File.WriteAllBytes(path, [1, 2, 3]);
            try {
                using var caller = PipeCaller.ForService();
                var saved = new FileWithOptions(path) { ReadOnly = true };
                AttachHelper.PrepareAutoAttachEntry(saved, null, caller);
                var confirmation = new FileWithOptions(saved.ToString()) { ConfirmIdentity = true };
                File.Move(path, original);
                File.Copy(original, path);
                Assert.IsFalse(AttachHelper.TryAutoAttach(saved, out var reason));
                StringAssert.Contains(reason, "does not match");
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(confirmation, saved, caller));
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(confirmation, null, caller));
                var olderClient = new FileWithOptions(path) { ReadOnly = true };
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(olderClient, saved, caller, requireIdentity: true));
                AttachHelper.PrepareAutoAttachEntry(olderClient, saved, caller);
                Assert.AreEqual(saved.AutoAttachIdentity, olderClient.AutoAttachIdentity);
                olderClient.NoDriveLetter = true;
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(olderClient, saved, caller));
                confirmation.AutoAttachIdentity = confirmation.ReadAutoAttachIdentity();
                AttachHelper.PrepareAutoAttachEntry(confirmation, saved, caller, requireIdentity: true);
                Assert.AreNotEqual(saved.AutoAttachIdentity, confirmation.AutoAttachIdentity);
                Assert.IsFalse(confirmation.ConfirmIdentity);
            } finally {
                File.Delete(path);
                File.Delete(original);
            }
        }

        [TestMethod]
        [DataRow(".vhd", Medo.IO.VirtualDiskType.Vhd)]
        [DataRow(".vhdx", Medo.IO.VirtualDiskType.Vhdx)]
        public void WrongPersistentDiskIdIsRefusedBeforeWritableOpen(string extension, Medo.IO.VirtualDiskType type) {
            var path = ScratchDisk.NewPath(extension);
            try {
                using (var disk = new Medo.IO.VirtualDisk(path)) {
                    disk.Create(64L * 1024 * 1024, Medo.IO.VirtualDiskCreateOptions.None, 0, 0, type);
                }
                var before = ScratchDisk.HashFile(path);
                using var caller = PipeCaller.ForService();
                var entry = new FileWithOptions(path);
                AttachHelper.PrepareAutoAttachEntry(entry, null, caller);
                var details = VirtualDiskImage.GetDetails(path);
                var expected = type == Medo.IO.VirtualDiskType.Vhdx ? details.VirtualDiskId : details.Identifier;
                Assert.IsTrue(expected.HasValue && expected != Guid.Empty);
                var file = PathGuard.GetIdentity(path);
                Assert.AreEqual(FileWithOptions.AutoAttachToken(file, expected), new FileWithOptions(entry.ToString()).AutoAttachIdentity);
                entry.AutoAttachIdentity = FileWithOptions.AutoAttachToken(file, Guid.NewGuid());
                Assert.ThrowsExactly<ImageChangedException>(() => AttachHelper.PrepareAutoAttachEntry(entry, null, caller));
                Assert.IsFalse(AttachHelper.TryAutoAttach(entry, out var reason));
                StringAssert.Contains(reason, "Confirm image");
                Assert.AreEqual(before, ScratchDisk.HashFile(path));
            } catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == unchecked((int)0xC03A0014)) {
                Assert.Inconclusive("The native virtual disk provider is unavailable in this environment.");
            } finally { File.Delete(path); }
        }

        [TestMethod]
        public void OnlyNetworkEntriesRemainPathBased() {
            var entry = new FileWithOptions(@"\\server\share\disk.vhdx");
            Assert.IsFalse(entry.NeedsIdentityConfirmation);
            Assert.IsNull(entry.ReadAutoAttachIdentity());
            Assert.IsTrue(new FileWithOptions(@"\\?\C:\disk.vhdx").NeedsIdentityConfirmation);
            Assert.IsTrue(new FileWithOptions(@"\\.\C:\disk.vhdx").NeedsIdentityConfirmation);
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DoNotParallelize]
        public void ConfirmedStartupImageCanAttachAndRetainsItsIdentityAfterDetach() {
            ScratchDisk.RequireElevation();
            using var caller = PipeCaller.ForService();
            var path = ScratchDisk.NewPath();
            ImageCreation.Create(path, 64L * 1024 * 1024, false, false, caller);
            var entry = new FileWithOptions(path) { NoDriveLetter = true };
            try {
                AttachHelper.PrepareAutoAttachEntry(entry, null, caller);
                Assert.IsTrue(AttachHelper.TryAutoAttach(new FileWithOptions(entry.ToString()), out var reason), reason);
                try { Assert.IsNotNull(VirtualDiskImage.GetDetails(path).AttachedPath); }
                finally { AttachHelper.Detach(path, false, caller); }
                Assert.AreEqual(entry.AutoAttachIdentity, entry.ReadAutoAttachIdentity());
            } finally { File.Delete(path); }
        }

        [TestMethod]
        [DataRow(".vhdx", false)]
        [DataRow(".VHDX", true)]
        [DataRow(".avhdx", false)]
        public void PendingBootImageIsSkippedWithoutReplayOrRetry(string extension, bool readOnly) {
            var path = ScratchDisk.NewPath(extension);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) {
                stream.Write(VsuxRecoveryTest.CreateStructuralFixture());
            }
            try {
                VsuxRecoveryTest.AddPendingLog(path, masked: false, keepVhdx: true);
                var before = ScratchDisk.HashFile(path);
                var entry = new FileWithOptions(path) { ReadOnly = readOnly };
                StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => entry.ReadAutoAttachIdentity()).Message, "pending log");
                Assert.IsFalse(AttachHelper.TryAutoAttach(entry, out var reason));
                StringAssert.Contains(reason, "pending log");
                StringAssert.Contains(reason, "Repair");
                Assert.AreEqual(before, ScratchDisk.HashFile(path));
            } finally {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void BusyBootImageRemainsRetryableUntilTheLogCanBeChecked() {
            var path = ScratchDisk.NewPath();
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) {
                stream.Write(VsuxRecoveryTest.CreateStructuralFixture());
            }
            try {
                VsuxRecoveryTest.AddPendingLog(path, masked: false, keepVhdx: true);
                var before = ScratchDisk.HashFile(path);
                var entry = new FileWithOptions(path);
                using (var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
                    Assert.ThrowsExactly<IOException>(() => AttachHelper.TryAutoAttach(entry, out _));
                }
                Assert.IsFalse(AttachHelper.TryAutoAttach(entry, out var reason));
                StringAssert.Contains(reason, "pending log");
                Assert.AreEqual(before, ScratchDisk.HashFile(path));
            } finally {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void InvalidBootHeaderCannotAuthorizeAProviderOpen() {
            var path = ScratchDisk.NewPath();
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) {
                stream.Write("vhdxfile"u8);
            }
            try {
                var error = Assert.ThrowsExactly<InvalidDataException>(() => AttachHelper.TryAutoAttach(new FileWithOptions(path), out _));
                StringAssert.Contains(error.Message, "header");
                CollectionAssert.AreEqual("vhdxfile"u8.ToArray(), File.ReadAllBytes(path));
            } finally {
                File.Delete(path);
            }
        }
    }
}
