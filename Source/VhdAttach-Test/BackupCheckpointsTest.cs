using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    public sealed class BackupCheckpointsTest {
        private const int Page = 4096;
        private static readonly byte[] Identity = "disposable image, source and destination identities"u8.ToArray();
        private static readonly byte[] First = SHA256.HashData("first"u8);
        private static readonly byte[] Second = SHA256.HashData("first second"u8);
        private string Folder;
        private string PathName => Path.Combine(Folder, "scratch.resume");

        [TestInitialize]
        public void Initialize() => Folder = Directory.CreateTempSubdirectory("VhdStudioCheckpoint-").FullName;

        [TestCleanup]
        public void Cleanup() {
            if (Folder == null) { return; }
            File.Delete(PathName);
            Directory.Delete(Folder);
        }

        private SafeFileHandle Open(bool create = false) =>
            File.OpenHandle(PathName, create ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        private static BackupCheckpoints Load(SafeFileHandle file) => BackupCheckpoints.Open(file, Identity, true, true);

        [TestMethod]
        public void LatestFlushedPrefixSurvivesReopenAndCannotMoveBackward() {
            using (var file = Open(create: true)) {
                var state = BackupCheckpoints.Open(file, Identity, false, false);
                Assert.IsFalse(state.Legacy);
                Assert.AreEqual(0L, state.Offset);
                state.ValidatePrefix(SHA256.HashData(Array.Empty<byte>()));
                state.Save(5, First);
                state.Save(12, Second);
                state.Save(12, Second);
                Assert.ThrowsExactly<IOException>(() => state.Save(5, First));
                Assert.ThrowsExactly<IOException>(() => state.Save(12, First));
                Assert.ThrowsExactly<IOException>(() => state.Save(13, new byte[31]));
                Assert.AreEqual(3L * Page, RandomAccess.GetLength(file));
            }
            using var reopened = Open();
            var current = Load(reopened);
            Assert.AreEqual(12L, current.Offset);
            current.ValidatePrefix(Second);
            current.Confirm(Identity);
            Assert.ThrowsExactly<IOException>(() => current.ValidatePrefix(First));
            Assert.ThrowsExactly<IOException>(() => current.Confirm("different"u8.ToArray()));
        }

        [TestMethod]
        [DataRow(1, false)]
        [DataRow(2, false)]
        [DataRow(2, true)]
        public void TornNewestSlotLeavesPreviousCommitUsable(int damagedPage, bool truncate) {
            using (var file = Open(create: true)) {
                var state = BackupCheckpoints.Open(file, Identity, false, false);
                state.Save(5, First);    // page 2
                state.Save(12, Second);  // page 1
                if (damagedPage == 2) { state.Save(14, SHA256.HashData("first second!!"u8)); }
                if (truncate) { RandomAccess.SetLength(file, damagedPage * Page + 16); }
                else { RandomAccess.Write(file, new byte[64], damagedPage * Page + 8); }
                RandomAccess.FlushToDisk(file);
                Assert.ThrowsExactly<IOException>(() => state.Confirm(Identity));
            }
            using var reopened = Open();
            var previous = Load(reopened);
            Assert.AreEqual(damagedPage == 2 ? 12L : 5L, previous.Offset);
            previous.ValidatePrefix(damagedPage == 2 ? Second : First);
            previous.Save(16, SHA256.HashData("first second!!!!"u8));
            Assert.AreEqual(16L, Load(reopened).Offset);
        }

        [TestMethod]
        [DataRow("header")]
        [DataRow("magic")]
        [DataRow("slots")]
        [DataRow("length")]
        [DataRow("oversized")]
        public void DamagedReceiptsFailClosed(string damage) {
            using var file = Open(create: true);
            var state = BackupCheckpoints.Open(file, Identity, false, true);
            state.Save(5, First);
            switch (damage) {
                case "header": RandomAccess.Write(file, new byte[64], 16); break;
                case "magic": RandomAccess.Write(file, new byte[] { 0 }, 0); break;
                case "slots": RandomAccess.Write(file, new byte[2 * Page], Page); break;
                case "length":
                    RandomAccess.Write(file, BitConverter.GetBytes(int.MaxValue), Page);
                    RandomAccess.Write(file, BitConverter.GetBytes(-1), 2 * Page);
                    break;
                case "oversized": RandomAccess.SetLength(file, 512 * 1024 + 1); break;
            }
            Assert.ThrowsExactly<IOException>(() => Load(file));
        }

        [TestMethod]
        public void AValidSlotFromAnotherReceiptCannotAdvanceTheCursor() {
            var page = new byte[Page];
            using (var first = Open(create: true)) {
                BackupCheckpoints.Open(first, Identity, false, false).Save(5, First);
                Assert.AreEqual(Page, RandomAccess.Read(first, page, Page * 2));
            }
            File.Delete(PathName);
            using var second = Open(create: true);
            var current = BackupCheckpoints.Open(second, Identity, false, false);
            RandomAccess.Write(second, page, Page * 2);
            Assert.AreEqual(0L, Load(second).Offset);
            current.Confirm(Identity);
            Assert.ThrowsExactly<IOException>(() => BackupCheckpoints.Open(second, Identity, false, false));
        }

        [TestMethod]
        public void LegacyReceiptsRequireOptInAndRemainUnchangedOnReadOnlyHandles() {
            var data = ProtectedData.Protect(Identity, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(PathName, data);
            using (var file = File.OpenHandle(PathName, FileMode.Open, FileAccess.Read, FileShare.None)) {
                Assert.ThrowsExactly<IOException>(() => BackupCheckpoints.Open(file, Identity, true, false));
                var state = Load(file);
                Assert.IsTrue(state.Legacy);
                state.Save(5, First);
                Assert.AreEqual(0L, state.Offset);
                state.Confirm(Identity);
                Assert.ThrowsExactly<IOException>(() => state.Confirm("changed"u8.ToArray()));
            }
            CollectionAssert.AreEqual(data, File.ReadAllBytes(PathName));
        }
    }
}
