using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public class RecoveryCenterTest {
        private string Folder;
        private string Before => Path.Combine(this.Folder, "metadata-before.bin");
        private string After => Path.Combine(this.Folder, "metadata-after.bin");
        private string Manifest => Path.Combine(this.Folder, "manifest-before.json");
        private string Result => Path.Combine(this.Folder, "replay-result.json");
        private string Failure => Path.Combine(this.Folder, "replay-failure.json");

        [TestInitialize]
        public void Init() {
            this.Folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("VhdStudio-RecoveryCenter-").FullName);
        }

        [TestCleanup]
        public void Cleanup() {
            if (this.Folder == null) { return; }
            foreach (var file in Directory.GetFiles(this.Folder)) { File.Delete(file); }
            Directory.Delete(this.Folder);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void Inspect_ValidatesSnapshotsAndReportWithoutOpeningTheOriginal(bool locked) {
            Fixture(locked);
            var before = ScratchDisk.HashFile(this.Before);
            var after = ScratchDisk.HashFile(this.After);
            using var reader = File.Open(this.Before, FileMode.Open, FileAccess.Read, FileShare.Read);
            var report = Inspect(this.Result);
            StringAssert.Contains(report, "After snapshot verified");
            StringAssert.Contains(report, "Replay reported successful");
            Assert.AreEqual(before, ScratchDisk.HashFile(this.Before));
            Assert.AreEqual(after, ScratchDisk.HashFile(this.After));
            Assert.AreEqual(4, Directory.GetFiles(this.Folder).Length);
        }

        [TestMethod]
        [DataRow("before")]
        [DataRow("after")]
        [DataRow("bounds")]
        [DataRow("offset")]
        [DataRow("range")]
        [DataRow("whole")]
        [DataRow("report")]
        [DataRow("conflict")]
        public void Inspect_RejectsDamagedOrConflictingEvidence(string fault) {
            Fixture(locked: false);
            var manifest = JsonNode.Parse(File.ReadAllText(this.Manifest));
            var range = manifest["Ranges"][0];
            switch (fault) {
                case "before":
                case "after":
                    using (var stream = File.OpenWrite(fault == "before" ? this.Before : this.After)) { stream.WriteByte(0); }
                    break;
                case "bounds": range["FileOffset"] = long.MaxValue; break;
                case "offset": range["SnapshotOffset"] = 1; break;
                case "range": range["Sha256"] = new string('F', 64); break;
                case "whole": manifest["SnapshotSha256"] = new string('0', 64); break;
                case "report":
                    var result = JsonNode.Parse(File.ReadAllText(this.Result));
                    result["FileIdentity"] = "another file";
                    File.WriteAllText(this.Result, result.ToJsonString());
                    break;
                case "conflict": WriteFailure(); break;
            }
            File.WriteAllText(this.Manifest, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => Inspect(this.Manifest));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Inspect_RequiresTheExactRangeMapInBothHeaderSections(bool shiftOnlyAfterReplay) {
            Fixture(locked: true);
            const int MiB = 1024 * 1024;
            var before = MoveBat(this.Before, 5 * MiB);
            var after = MoveBat(this.After, 5 * MiB);
            var manifest = JsonNode.Parse(File.ReadAllText(this.Manifest));
            var result = JsonNode.Parse(File.ReadAllText(this.Result));
            manifest["SnapshotSha256"] = Hash(before);
            result["BeforeSha256"] = Hash(before);
            result["AfterSha256"] = Hash(after);
            manifest["Ranges"] = JsonSerializer.SerializeToNode(new[] {
                new { FileOffset = 0, Length = 3 * MiB, SnapshotOffset = 0, Sha256 = Hash(before[..(3 * MiB)]) },
                new { FileOffset = 5 * MiB, Length = MiB, SnapshotOffset = 3 * MiB, Sha256 = Hash(before[(3 * MiB)..]) },
            });
            File.WriteAllText(this.Result, result.ToJsonString());
            File.WriteAllText(this.Manifest, manifest.ToJsonString());
            StringAssert.Contains(Inspect(this.Manifest), "After snapshot verified");

            // The shifted second range still fits the source and the packed hashes still match.
            if (shiftOnlyAfterReplay) {
                result["AfterSha256"] = Hash(MoveBat(this.After, 6 * MiB));
                File.WriteAllText(this.Result, result.ToJsonString());
            } else {
                manifest["Ranges"][1]["FileOffset"] = 6 * MiB;
                File.WriteAllText(this.Manifest, manifest.ToJsonString());
            }
            var error = Assert.ThrowsExactly<InvalidDataException>(() => Inspect(this.Manifest));
            StringAssert.Contains(error.Message, "range map");

            static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

            static byte[] MoveBat(string path, ulong offset) {
                var bytes = File.ReadAllBytes(path);
                foreach (var position in new[] { 196608, 262144 }) {
                    var table = bytes.AsSpan(position, 65536);
                    BinaryPrimitives.WriteUInt64LittleEndian(table[64..], offset);
                    table[4..8].Clear();
                    BinaryPrimitives.WriteUInt32LittleEndian(table[4..], VhdxHeader.Crc32C(table.ToArray()));
                }
                File.WriteAllBytes(path, bytes);
                return bytes;
            }
        }

        [TestMethod]
        public void RecentSnapshots_KeepsTheNewestFolderEvenWhenEnumeratedLast() {
            var directories = new DirectoryInfo(this.Folder);
            try {
                for (int i = 0; i <= 100; i++) { directories.CreateSubdirectory("VhdxMetadata-" + Guid.NewGuid().ToString("N")); }
                var last = directories.EnumerateDirectories().Last();
                last.CreationTimeUtc = DateTime.UtcNow.AddMinutes(3);
                var entries = RecoveryCenter.RecentSnapshots(this.Folder, default).ToArray();
                Assert.AreEqual(100, entries.Length);
                Assert.AreEqual(last.FullName, entries[0].Location);
            } finally {
                foreach (var created in directories.EnumerateDirectories("VhdxMetadata-*")) { created.Delete(); }
            }
        }

        [TestMethod]
        public void Browse_ResolvesRenamedBackupByIdentityButStillRequiresMatchingContents() {
            var original = Path.Combine(this.Folder, "original.vhdx");
            var moved = Path.Combine(this.Folder, "renamed.vhdx");
            File.WriteAllBytes(original, VsuxRecoveryTest.CreateStructuralFixture());
            var receipt = RecoveryCenter.FromSelection(original) with {
                Sha256 = ScratchDisk.HashFile(original),
                Identity = PathGuard.GetIdentity(original).Token,
            };
            var legacy = receipt with { Identity = null };
            Assert.AreEqual(receipt.Sha256, RecoveryCenter.MatchReceipt(RecoveryCenter.FromSelection(original), [legacy]).Sha256);
            File.Move(original, moved);
            var selection = RecoveryCenter.FromSelection(moved);
            Assert.IsNull(RecoveryCenter.MatchReceipt(selection, [legacy]).Sha256);
            var match = RecoveryCenter.MatchReceipt(selection, [receipt]);
            Assert.AreEqual(moved, match.Location);
            Assert.AreEqual(receipt.Sha256, match.Sha256);
            StringAssert.Contains(RecoveryCenter.Inspect(match, null, default), "matches the saved backup record");
            using (var file = File.OpenWrite(moved)) { file.WriteByte(0); }
            Assert.ThrowsExactly<InvalidDataException>(() => RecoveryCenter.Inspect(match, null, default));
        }

        [TestMethod]
        public void Inspect_DistinguishesUnconfirmedAndFailedReplay() {
            Fixture(locked: true, completed: false);
            StringAssert.Contains(Inspect(this.Before), "No successful repair report");
            WriteFailure();
            StringAssert.Contains(Inspect(this.Failure), "Repair failed");
            StringAssert.Contains(Inspect(this.Failure), "The drive disconnected");
        }

        [TestMethod]
        public void Inspect_ShowsAnEarlyFailureWithoutClaimingVerification() {
            WriteFailure();
            var report = Inspect(this.Failure);
            StringAssert.Contains(report, "The drive disconnected");
            StringAssert.Contains(report, "snapshot cannot be verified");
        }

        [TestMethod]
        public void ImageInspection_RequiresASavedHashToClaimAMatch() {
            var image = Path.Combine(this.Folder, "offline.vhdx");
            File.WriteAllBytes(image, VsuxRecoveryTest.CreateStructuralFixture());
            var hash = ScratchDisk.HashFile(image);
            var entry = RecoveryCenter.FromSelection(image) with { Sha256 = hash };
            StringAssert.Contains(Inspect(image), "No saved SHA-256");
            StringAssert.Contains(RecoveryCenter.Inspect(entry, null, default), "matches the saved backup record");
            Assert.ThrowsExactly<OperationCanceledException>(() => RecoveryCenter.Inspect(entry, null, new CancellationToken(true)));
            Assert.AreEqual(hash, ScratchDisk.HashFile(image));
            using (var writer = File.Open(image, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
                Assert.ThrowsExactly<IOException>(() => RecoveryCenter.Inspect(entry, null, default));
                writer.WriteByte(0);
            }
            Assert.ThrowsExactly<InvalidDataException>(() => RecoveryCenter.Inspect(entry, null, default));
        }

        [TestMethod]
        public void MaintenanceReceipt_SurvivesHistoryLimitAndCatchesLaterDamage() {
            var source = Path.Combine(this.Folder, "source.vhdx");
            var original = Path.Combine(this.Folder, "backup.vhdx");
            var moved = Path.Combine(this.Folder, "renamed.vhdx");
            File.WriteAllBytes(original, new byte[] { 1, 2, 3, 4 });
            var record = new RecoveryCenter.Entry(DateTimeOffset.Now, original, source, "SHA-256 matched at creation", false,
                ScratchDisk.HashFile(original), PathGuard.GetIdentity(original).Token);
            Assert.IsTrue(RecoveryCenter.SaveReceipt(this.Folder, record));
            var saved = Directory.GetFiles(this.Folder, "*.receipt").Single();
            Assert.AreEqual(-1, File.ReadAllBytes(saved).AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(record.Sha256)));
            Assert.AreEqual(record, RecoveryCenter.ReadReceipts(this.Folder, default).Single());
            File.Move(original, moved);
            File.SetCreationTimeUtc(saved, DateTime.UtcNow.AddDays(-1));
            for (int i = 0; i < 200; i++) { File.WriteAllBytes(Path.Combine(this.Folder, i + ".receipt"), Array.Empty<byte>()); }
            Assert.IsFalse(RecoveryCenter.ReadReceipts(this.Folder, default).Any());
            var selected = RecoveryCenter.FromSelection(moved);
            var match = RecoveryCenter.MatchReceipt(selected, RecoveryCenter.ReadReceipts(this.Folder, default, selected));
            Assert.AreEqual(record.Sha256, match.Sha256);
            Assert.AreEqual(moved, match.Location);
            StringAssert.Contains(RecoveryCenter.Inspect(match, null, default), "matches the saved backup record");
            using (var file = File.OpenWrite(moved)) { file.WriteByte(9); }
            Assert.ThrowsExactly<InvalidDataException>(() => RecoveryCenter.Inspect(match, null, default));
            Assert.IsFalse(File.Exists(source));
        }

        [TestMethod]
        public void Receipts_IgnorePartialOrDamagedRecordsAndRejectInvalidHashes() {
            var image = Path.Combine(this.Folder, "backup.vhdx");
            var record = RecoveryCenter.FromSelection(image) with {
                Time = DateTimeOffset.Now, Source = Path.Combine(this.Folder, "source.vhdx"), Sha256 = new string('A', 64),
            };
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Location = @"\\server\share\backup.vhdx" }));
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Time = default }));
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Source = null }));
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Identity = "invalid" }));
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Sha256 = null }));
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Sha256 = "invalid" }));
            Assert.IsFalse(RecoveryCenter.SaveReceipt(this.Folder, record with { Metadata = true }));
            Assert.IsTrue(RecoveryCenter.SaveReceipt(this.Folder, record));
            var saved = Directory.GetFiles(this.Folder, "*.receipt").Single();
            File.Copy(saved, saved + ".tmp");
            var damaged = File.ReadAllBytes(saved);
            damaged[^1] ^= 1;
            File.WriteAllBytes(saved, damaged);
            Assert.IsFalse(RecoveryCenter.ReadReceipts(this.Folder, default).Any());
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                RecoveryCenter.ReadReceipts(this.Folder, new CancellationToken(true)).ToArray());
            Assert.IsFalse(File.Exists(image));
        }

        [TestMethod]
        public void Receipts_PreferDigestOverLegacyPathOnlyRecord() {
            var path = Path.Combine(this.Folder, "backup.vhdx");
            var digest = new string('A', 64);
            var verified = RecoveryCenter.FromSelection(path) with { Time = DateTimeOffset.Now, Sha256 = digest };
            var legacy = verified with { Time = verified.Time.AddSeconds(1), Sha256 = null };
            Assert.AreEqual(verified, RecoveryCenter.RecentEntries([legacy, verified]).Single());
            Assert.AreEqual(digest, RecoveryCenter.MatchReceipt(RecoveryCenter.FromSelection(path), [legacy, verified]).Sha256);
            Assert.IsNull(RecoveryCenter.MatchReceipt(RecoveryCenter.FromSelection(path), [legacy]).Sha256);
        }

        [TestCategory("Quick")]
        [TestMethod]
        public void Audit_OnlyAcceptsLocalSuccessfulOperationsAndValidSha256() {
            var backup = Path.Combine(this.Folder, "missing.vhdx");
            var hash = new string('B', 64);
            Assert.AreEqual(hash, Read(backup + "|" + hash)?.Sha256);
            Assert.AreEqual(hash, Read(backup + "|" + hash, operation: "Backup")?.Sha256);
            Assert.IsNull(Read(backup + "|bad", operation: "Backup"));
            foreach (var type in new[] { "VSUX", "VHDX" }) {
                var recover = type + " Recover a VHDX copy";
                var entry = Read(backup, operation: recover);
                Assert.AreEqual("Replay completed on copy", entry?.Status);
                Assert.IsFalse(entry.Metadata);
                Assert.IsNull(entry.Sha256);
                Assert.IsNull(Read(backup + "|" + hash, operation: recover));
                Assert.IsTrue(Read(this.Folder, operation: type + " Repair original with metadata backup").Metadata);
            }
            Assert.IsNull(Read(backup, operation: "Backup")?.Sha256);
            Assert.IsNull(Read(backup + "|bad"));
            Assert.IsNull(Read(backup + "|" + hash, "started"));
            Assert.IsNull(Read(backup + "|" + hash, "failed"));
            Assert.IsNull(Read(@"\\server\share\disk.vhdx|" + hash));
            Assert.IsNull(Read(backup + ":stream.vhdx|" + hash));
            Assert.IsNull(RecoveryCenter.ParseAuditLine("{partial succeeded"));
            Assert.AreEqual("Verified at creation", Read(backup, operation: "Backup")?.Status);
            Assert.AreEqual(0, Directory.GetFiles(this.Folder).Length);

            static RecoveryCenter.Entry Read(string details, string result = "succeeded", string operation = "Resumable backup") =>
                RecoveryCenter.ParseAuditLine(JsonSerializer.Serialize(new { time = DateTimeOffset.Now, result, operation, target = @"C:\source.vhdx", details }));
        }

        [TestMethod]
        public void Inspect_RefusesLinkedSnapshotData() {
            Fixture(locked: false);
            var alias = Path.Combine(this.Folder, "other.bin");
            Assert.IsTrue(CreateHardLink(alias, this.Before, IntPtr.Zero), "Create disposable hard link.");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Inspect(this.Manifest));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string linkPath, string existingPath, IntPtr security);

        [TestMethod]
        public void Inspect_RefusesOversizedOrAmbiguousManifests() {
            File.WriteAllBytes(this.Manifest, new byte[256 * 1024 + 1]);
            Assert.ThrowsExactly<InvalidDataException>(() => Inspect(this.Manifest));
            File.WriteAllText(this.Manifest, "{\"Format\":\"a\",\"Format\":\"b\"}");
            Assert.ThrowsExactly<JsonException>(() => Inspect(this.Manifest));
        }

        private static string Inspect(string path) => RecoveryCenter.Inspect(RecoveryCenter.FromSelection(path), null, default);

        private void WriteFailure() => File.WriteAllText(this.Failure, JsonSerializer.Serialize(new {
            Success = false, ReplayStarted = true, Error = "The drive disconnected", RecordedUtc = DateTime.UtcNow,
        }));

        private void Fixture(bool locked, bool completed = true) {
            // A nonexistent source path must be treated as a label, never a file to open.
            var source = Path.Combine(this.Folder, "unavailable.vsux");
            var clean = VsuxRecoveryTest.CreateStructuralFixture();
            File.WriteAllBytes(this.Before, clean);
            VsuxRecoveryTest.AddPendingLog(this.Before, masked: locked, keepVhdx: true);
            var logGuid = VhdxHeader.Parse(Unmasked())?.LogGuid;
            var hash = ScratchDisk.HashFile(this.Before);
            File.WriteAllText(this.Manifest, JsonSerializer.Serialize(new {
                Format = "VHD Studio metadata snapshot 1", FileIdentity = "identity", SourcePath = source, LogGuid = logGuid,
                ImageLength = clean.Length * 2, IsLocked = locked, SnapshotBytes = clean.Length, SnapshotSha256 = hash,
                Ranges = new[] { new { FileOffset = 0, Length = clean.Length, SnapshotOffset = 0, Sha256 = hash } },
                CreatedUtc = DateTime.UtcNow,
            }));
            if (!completed) { return; }
            File.WriteAllBytes(this.After, clean);
            File.WriteAllText(this.Result, JsonSerializer.Serialize(new {
                Success = true, PendingLogCleared = true, RecordedUpdatesVerified = true, FileIdentity = "identity", SourcePath = source,
                ImageLength = clean.Length * 2, SnapshotBytes = clean.Length, BeforeSha256 = hash, AfterSha256 = ScratchDisk.HashFile(this.After),
                CompletedUtc = DateTime.UtcNow,
            }));

            byte[] Unmasked() {
                var bytes = File.ReadAllBytes(this.Before);
                "vhdxfile"u8.CopyTo(bytes);
                return bytes;
            }
        }
    }
}
