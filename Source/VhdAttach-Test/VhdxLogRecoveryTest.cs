using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttachTest {
    [TestClass]
    public class VhdxLogRecoveryTest {
        private string Folder;
        private string BackupParent;

        [TestInitialize]
        public void Init() {
            this.Folder = PathGuard.GetLongPath(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "VhdStudioLogRecovery-" + Guid.NewGuid().ToString("N"))).FullName);
            this.BackupParent = Directory.CreateDirectory(Path.Combine(this.Folder, "backups")).FullName;
        }

        [TestCleanup]
        public void Cleanup() {
            if (this.Folder == null || !Directory.Exists(this.Folder)) { return; }
            var expectedParent = PathGuard.GetLongPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(this.Folder);
            Assert.IsTrue(full.StartsWith(expectedParent, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).StartsWith("VhdStudioLogRecovery-", StringComparison.Ordinal), "Refusing cleanup outside this test's newly created directory.");
            foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)) { File.SetAttributes(file, FileAttributes.Normal); }
            Directory.Delete(full, recursive: true); // Only the verified, unique test directory above; recovery never mounts these fixtures.
        }

        [TestMethod]
        [DataRow(".vhdx", false)]
        [DataRow(".vsux", false)]
        [DataRow(".vsux", true)]
        public void Inspect_ReadOnlySourceReportsOnlyMetadataSizeWithoutChangingIt(string extension, bool masked) {
            var fixture = this.CreateFixture(extension, masked);
            using (var stream = new FileStream(fixture.Path, FileMode.Append, FileAccess.Write, FileShare.None)) {
                stream.Write(RandomNumberGenerator.GetBytes(2 * 1024 * 1024)); // Opaque trailing bytes must not be included in a metadata-only snapshot.
            }
            File.SetAttributes(fixture.Path, FileAttributes.ReadOnly);
            var hash = ScratchDisk.HashFile(fixture.Path);

            var info = VhdxLogRecovery.Inspect(fixture.Path);

            Assert.IsTrue(info.NeedsLogReplay);
            Assert.AreEqual(masked, info.IsLocked);
            Assert.AreEqual(new FileInfo(fixture.Path).Length, info.ImageLength);
            Assert.IsTrue(info.SnapshotBytes > 0 && info.SnapshotBytes < info.ImageLength, "Snapshot sizing must exclude payload outside the captured metadata regions.");
            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(this.BackupParent).Length, "Inspection must not create recovery artifacts.");
        }

        [TestMethod]
        [DataRow(FileAccess.Read)]
        [DataRow(FileAccess.ReadWrite)]
        public void Inspect_RefusesAnyConcurrentSourceHandle(FileAccess access) {
            var fixture = this.CreateFixture(".vhdx", masked: false);
            var hash = ScratchDisk.HashFile(fixture.Path);

            using (new FileStream(fixture.Path, FileMode.Open, access, FileShare.ReadWrite)) {
                AssertRefused(() => VhdxLogRecovery.Inspect(fixture.Path));
            }

            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(this.BackupParent).Length);
        }

        [TestMethod]
        public void Inspect_CleanImageDoesNotReportRecoveryRequired() {
            var source = Path.Combine(this.Folder, "clean.vhdx");
            File.WriteAllBytes(source, VsuxRecoveryTest.CreateStructuralFixture());
            var hash = ScratchDisk.HashFile(source);

            Assert.IsFalse(VhdxLogRecovery.Inspect(source).NeedsLogReplay);

            Assert.AreEqual(hash, ScratchDisk.HashFile(source));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(this.BackupParent).Length);
        }

        [TestMethod]
        [DataRow("successful-response", false)]
        [DataRow("access-denied-pending", true)]
        [DataRow("unrelated-error-clean", false)]
        [DataRow("unsupported-extension", false)]
        [DataRow("checkpoint", false)]
        public void AttachFailure_OffersRecoveryOnlyForAnErrorOnPendingVhdx(string scenario, bool expected) {
            string source;
            if (scenario == "unrelated-error-clean") {
                source = Path.Combine(this.Folder, "clean.vhdx");
                File.WriteAllBytes(source, VsuxRecoveryTest.CreateStructuralFixture());
            } else {
                var extension = scenario switch { "unsupported-extension" => ".iso", "checkpoint" => ".avhdx", _ => ".vhdx" };
                source = this.CreateFixture(extension, masked: false).Path;
            }
            var hash = ScratchDisk.HashFile(source);
            var response = new VhdAttach.PipeResponse(scenario != "successful-response", "Fixture attach response",
                scenario == "unsupported-extension" || scenario == "successful-response" ? "LogReplayRequired" : "AccessDenied");

            Assert.AreEqual(expected, VhdAttach.AttachForm.ShouldOfferLogRecovery(source, response));

            Assert.AreEqual(hash, ScratchDisk.HashFile(source), "Deciding whether to offer recovery changed the image.");
        }

        [TestMethod]
        public void Inspect_RefusesHardLinkedImageWithoutChangingEitherPath() {
            var fixture = this.CreateFixture(".vhdx", masked: false);
            var alias = Path.Combine(this.Folder, "linked.vhdx");
            if (!CreateHardLink(alias, fixture.Path, IntPtr.Zero)) {
                Assert.Inconclusive("Cannot create this disposable hard-link fixture: " + Marshal.GetLastWin32Error());
            }
            var hash = ScratchDisk.HashFile(fixture.Path);

            AssertRefused(() => VhdxLogRecovery.Inspect(alias));

            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path));
            Assert.AreEqual(hash, ScratchDisk.HashFile(alias));
        }

        [TestMethod]
        [DataRow("headers")]
        [DataRow("equal-header-sequence")]
        [DataRow("metadata")]
        [DataRow("journal-checksum")]
        [DataRow("journal-target")]
        [DataRow("differencing")]
        public void Inspect_RejectsCorruptOrUnsupportedStructuresWithoutWriting(string corruption) {
            var fixture = this.CreateFixture(".vsux", masked: true);
            var bytes = File.ReadAllBytes(fixture.Path);
            switch (corruption) {
                case "headers":
                    bytes[65536 + 100] ^= 0x80;
                    bytes[131072 + 100] ^= 0x80;
                    break;
                case "equal-header-sequence":
                    var duplicate = bytes.AsSpan(131072, 4096);
                    BinaryPrimitives.WriteUInt64LittleEndian(duplicate[8..], BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(65536 + 8)));
                    duplicate[4..8].Clear();
                    BinaryPrimitives.WriteUInt32LittleEndian(duplicate[4..], VhdxHeader.Crc32C(duplicate.ToArray()));
                    break;
                case "metadata":
                    bytes[2 * 1024 * 1024] = 0;
                    break;
                case "journal-checksum":
                    bytes[1024 * 1024 + 100] ^= 0x80;
                    break;
                case "journal-target":
                    // The journal must never direct the limited repair at guest payload or arbitrary offsets.
                    var log = bytes.AsSpan(1024 * 1024, 4096);
                    BinaryPrimitives.WriteUInt64LittleEndian(log[80..], (ulong)bytes.Length);
                    log[4..8].Clear();
                    BinaryPrimitives.WriteUInt32LittleEndian(log[4..], VhdxHeader.Crc32C(log.ToArray()));
                    break;
                case "differencing":
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2 * 1024 * 1024 + 65536 + 4), 2);
                    break;
            }
            File.WriteAllBytes(fixture.Path, bytes); // Mutate only this test's new structural fixture.
            var hash = ScratchDisk.HashFile(fixture.Path);

            AssertRefused(() => VhdxLogRecovery.Inspect(fixture.Path));

            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(this.BackupParent).Length);
        }

        [TestMethod]
        [DataRow("wrapped-sequence", true)]
        [DataRow("newer-unsafe-entry", false)]
        public void Inspect_ValidatesTheCompleteActiveJournalWithoutUnsafeFallback(string scenario, bool accepted) {
            var fixture = this.CreateFixture(".vhdx", masked: false);
            var bytes = File.ReadAllBytes(fixture.Path);
            var log = bytes.AsSpan(1024 * 1024, 1024 * 1024);
            var template = log[..4096].ToArray();
            log.Clear();
            if (scenario == "wrapped-sequence") {
                var tail = log.Length - 4096;
                WriteLogEntry(log.Slice(tail, 4096), template, 1, (uint)tail, fixture.UpdateOffset);
                WriteLogEntry(log[..4096], template, 2, (uint)tail, fixture.UpdateOffset);
            } else {
                WriteLogEntry(log[..4096], template, 1, 0, fixture.UpdateOffset);
                WriteLogEntry(log.Slice(4096, 4096), template, 2, 4096, bytes.Length);
            }
            File.WriteAllBytes(fixture.Path, bytes);
            var hash = ScratchDisk.HashFile(fixture.Path);

            if (accepted) { Assert.IsTrue(VhdxLogRecovery.Inspect(fixture.Path).NeedsLogReplay); }
            else { AssertRefused(() => VhdxLogRecovery.Inspect(fixture.Path)); }

            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path));
        }

        [TestMethod]
        public void OriginalRepairConfirmation_RequiresDeliberateTypedAcceptance() {
            var source = Path.Combine(this.Folder, "image.vhdx");
            var info = new MetadataRecoveryInfo(source, true, true, 600L * 1024 * 1024 * 1024, 4L * 1024 * 1024);
            RunSta(() => {
                using var confirmation = VhdAttach.VsuxForm.CreateMetadataRepairConfirmation(source, this.BackupParent, info);
                var accept = (Control)confirmation.AcceptButton;
                var input = (TextBox)confirmation.GetType().GetField("ConfirmationBox", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(confirmation);
                Assert.IsFalse(accept.Enabled, "The original image must not be eligible for repair without typed confirmation.");
                input.Text = "YES";
                Assert.IsFalse(accept.Enabled);
                input.Text = "REPLAY";
                Assert.IsTrue(accept.Enabled);
                input.Clear();
                Assert.IsFalse(accept.Enabled, "Clearing the confirmation must revoke acceptance.");
            });
            Assert.IsFalse(File.Exists(source), "Creating or exercising the confirmation must not perform disk operations.");
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DataRow(".vhdx", false)]
        [DataRow(".vsux", false)]
        [DataRow(".vsux", true)]
        public void Repair_VerifiesOriginalMetadataBeforeNativeReplayAndLeavesDiskDetached(string extension, bool masked) {
            ScratchDisk.RequireElevation();
            var fixture = this.CreateFixture(extension, masked, native: true);
            var before = File.ReadAllBytes(fixture.Path);
            var info = VhdxLogRecovery.Inspect(fixture.Path);
            var sentinel = Path.Combine(this.BackupParent, "manifest-before.json");
            File.WriteAllText(sentinel, "Existing backup artifact must survive");

            var result = VhdxLogRecovery.Repair(fixture.Path, this.BackupParent, info);

            Assert.AreEqual(masked, result.WasLocked);
            Assert.AreEqual((long)before.Length, result.ImageLength);
            Assert.AreEqual(info.SnapshotBytes, result.SnapshotBytes);
            Assert.AreNotEqual(Path.GetFullPath(this.BackupParent), Path.GetFullPath(result.BackupDirectory), "Recovery must create a new backup subdirectory.");
            Assert.AreEqual("Existing backup artifact must survive", File.ReadAllText(sentinel));
            AssertSnapshotMatchesOriginal(before, result.BackupDirectory);
            var after = File.ReadAllBytes(fixture.Path);
            Assert.IsTrue(after.AsSpan(0, 8).SequenceEqual("vhdxfile"u8));
            Assert.IsFalse(VhdxHeader.Parse(after).HasPendingLog);
            Assert.IsTrue(after.AsSpan(fixture.UpdateOffset, 4096).IndexOfAnyExcept((byte)0) < 0, "Native recovery did not apply the pending update.");
            AssertOutsideSnapshotUnchanged(before, after, result.BackupDirectory);
            Assert.IsTrue(File.Exists(Path.Combine(result.BackupDirectory, "metadata-after.bin")));
            Assert.IsTrue(File.Exists(Path.Combine(result.BackupDirectory, "replay-started.json")));
            Assert.IsTrue(File.Exists(Path.Combine(result.BackupDirectory, "replay-result.json")));
            if (extension == ".vsux") { Assert.IsFalse(VsuxOperations.GetInfo(fixture.Path).IsAttached); }
            else { Assert.IsNull(VirtualDiskImage.GetDetails(fixture.Path).AttachedPath); }
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DataRow(false)]
        [DataRow(true)]
        public void Repair_ReplaysDataDescriptorsInTheActiveSequenceIncludingRingWrap(bool wrap) {
            ScratchDisk.RequireElevation();
            var fixture = this.CreateFixture(".vhdx", masked: false, native: true);
            var before = File.ReadAllBytes(fixture.Path);
            var header = VhdxHeader.Parse(before);
            var logOffset = checked((int)header.LogOffset);
            var logLength = header.LogLength;
            var log = before.AsSpan(logOffset, logLength);
            log.Clear();
            var guid = Guid.NewGuid();
            const ulong firstSequence = (1UL << 32) + 100;
            var first = DataPattern(0x31);
            var second = DataPattern(0x79);
            var expected = DataPattern(0xC3);
            var inactiveTarget = fixture.UpdateOffset - 4096;
            if (wrap) {
                var tail = logLength - 4096;
                PutCircular(log, tail, CreateDataEntry(guid, firstSequence, (uint)tail, fixture.UpdateOffset, before.Length, first));
                PutCircular(log, 4096, CreateDataEntry(guid, firstSequence + 1, (uint)tail, fixture.UpdateOffset, before.Length, expected));
            } else {
                PutCircular(log, 0, CreateDataEntry(guid, firstSequence, 0, inactiveTarget, before.Length, first));
                PutCircular(log, 8192, CreateDataEntry(guid, firstSequence + 1, 8192, fixture.UpdateOffset, before.Length, second));
                PutCircular(log, 16384, CreateDataEntry(guid, firstSequence + 2, 8192, fixture.UpdateOffset, before.Length, expected));
            }
            foreach (var offset in new[] { 65536, 131072 }) {
                var current = before.AsSpan(offset, 4096);
                guid.TryWriteBytes(current[48..64]);
                current[4..8].Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(current[4..], VhdxHeader.Crc32C(current.ToArray()));
            }
            File.WriteAllBytes(fixture.Path, before); // Only the newly created native fixture.

            var result = VhdxLogRecovery.Repair(fixture.Path, this.BackupParent);

            var after = File.ReadAllBytes(fixture.Path);
            CollectionAssert.AreEqual(expected, after.AsSpan(fixture.UpdateOffset, 4096).ToArray(), "The reconstructed data sector or replay order is incorrect.");
            if (!wrap) {
                Assert.IsTrue(before.AsSpan(inactiveTarget, 4096).SequenceEqual(after.AsSpan(inactiveTarget, 4096)), "An entry preceding the active head's tail was incorrectly replayed.");
            }
            Assert.IsFalse(VhdxHeader.Parse(after).HasPendingLog);
            AssertSnapshotMatchesOriginal(before, result.BackupDirectory);
            AssertOutsideSnapshotUnchanged(before, after, result.BackupDirectory);
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DoNotParallelize]
        public void Repair_PreservesEveryGuestPayloadFile() {
            ScratchDisk.RequireElevation();
            using (var disk = ScratchDisk.Create(size: 128L * 1024 * 1024)) {
                disk.Attach(readOnly: false);
                var expected = disk.WriteFiles(3, 256 * 1024, "metadata-recovery-");
                disk.Detach();
                var fixture = VsuxRecoveryTest.AddPendingLog(disk.FileName, masked: false, keepVhdx: true);
                var before = File.ReadAllBytes(fixture.Path);

                var result = VhdxLogRecovery.Repair(fixture.Path, this.BackupParent);

                AssertSnapshotMatchesOriginal(before, result.BackupDirectory);
                AssertOutsideSnapshotUnchanged(before, File.ReadAllBytes(fixture.Path), result.BackupDirectory);
                disk.Verify(expected);
            }
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Repair_BackupDestinationFailureLeavesSourceByteIdentical() {
            ScratchDisk.RequireElevation();
            var fixture = this.CreateFixture(".vsux", masked: true, native: true);
            var hash = ScratchDisk.HashFile(fixture.Path);
            var notDirectory = Path.Combine(this.Folder, "not-a-directory");
            File.WriteAllText(notDirectory, "Existing contents");

            AssertRefused(() => VhdxLogRecovery.Repair(fixture.Path, notDirectory));

            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path), "No original write may occur when the metadata backup cannot be created.");
            Assert.AreEqual("Existing contents", File.ReadAllText(notDirectory));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Repair_SessionFailureStopsBeforeUnlockOrReplay() {
            ScratchDisk.RequireElevation();
            var fixture = this.CreateFixture(".vsux", masked: true, native: true);
            var hash = ScratchDisk.HashFile(fixture.Path);
            var called = false;
            AssertRefused(() => VhdxLogRecovery.Repair(fixture.Path, this.BackupParent, beforeChange: () => {
                called = true;
                throw new IOException("Simulated session storage failure.");
            }));
            Assert.IsTrue(called);
            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path));
            Assert.AreEqual(0, Directory.GetFiles(this.BackupParent, "replay-started.json", SearchOption.AllDirectories).Length);
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Repair_RefusesAChangedConfirmedSelectionBeforeCreatingBackupOrWritingSource() {
            ScratchDisk.RequireElevation();
            var fixture = this.CreateFixture(".vsux", masked: true, native: true);
            var selection = VhdxLogRecovery.Inspect(fixture.Path);
            using (var stream = new FileStream(fixture.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                stream.Position = 512;
                var original = stream.ReadByte();
                stream.Position = 512;
                stream.WriteByte((byte)(original ^ 0x80)); // Creator-area metadata outside either header checksum; same file identity and length.
                stream.Flush(flushToDisk: true);
            }
            var currentHash = ScratchDisk.HashFile(fixture.Path);

            Assert.ThrowsExactly<IOException>(() => VhdxLogRecovery.Repair(fixture.Path, this.BackupParent, selection));

            Assert.AreEqual(currentHash, ScratchDisk.HashFile(fixture.Path), "Recovery modified an image that changed after confirmation.");
            Assert.AreEqual(0, Directory.GetFileSystemEntries(this.BackupParent).Length, "A stale selection must be rejected before any backup or replay is started.");
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Repair_RefusesInvalidJournalBeforeChangingLockedSignature() {
            ScratchDisk.RequireElevation();
            var fixture = VsuxRecoveryTest.CreatePendingImageAt(this.Folder, masked: true, validLog: false, native: true);
            var hash = ScratchDisk.HashFile(fixture.Path);

            AssertRefused(() => VhdxLogRecovery.Repair(fixture.Path, this.BackupParent));

            Assert.AreEqual(hash, ScratchDisk.HashFile(fixture.Path), "An invalid journal must not cause even the VSUX signature to be changed.");
        }

        private (string Path, int UpdateOffset) CreateFixture(string extension, bool masked, bool native = false) {
            var fixture = VsuxRecoveryTest.CreatePendingImageAt(this.Folder, masked, native: native);
            if (extension == ".vsux") { return fixture; }
            var path = Path.ChangeExtension(fixture.Path, extension);
            File.Move(fixture.Path, path, overwrite: false);
            return (path, fixture.UpdateOffset);
        }

        private static void AssertSnapshotMatchesOriginal(byte[] original, string backupDirectory) {
            var snapshot = File.ReadAllBytes(Path.Combine(backupDirectory, "metadata-before.bin"));
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(backupDirectory, "manifest-before.json")));
            var manifest = document.RootElement;
            Assert.AreEqual((long)original.Length, manifest.GetProperty("ImageLength").GetInt64());
            Assert.IsFalse(string.IsNullOrWhiteSpace(manifest.GetProperty("FileIdentity").GetString()));
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(snapshot)), manifest.GetProperty("SnapshotSha256").GetString(), ignoreCase: true);
            long capturedBytes = 0;
            foreach (var range in manifest.GetProperty("Ranges").EnumerateArray()) {
                var fileOffset = checked((int)range.GetProperty("FileOffset").GetInt64());
                var length = checked((int)range.GetProperty("Length").GetInt64());
                var snapshotOffset = checked((int)range.GetProperty("SnapshotOffset").GetInt64());
                Assert.IsTrue(original.AsSpan(fileOffset, length).SequenceEqual(snapshot.AsSpan(snapshotOffset, length)), "The metadata backup does not contain the original range at " + fileOffset);
                Assert.AreEqual(Convert.ToHexString(SHA256.HashData(snapshot.AsSpan(snapshotOffset, length))), range.GetProperty("Sha256").GetString(), ignoreCase: true);
                capturedBytes += length;
            }
            Assert.AreEqual((long)snapshot.Length, capturedBytes);
        }

        private static void AssertOutsideSnapshotUnchanged(byte[] before, byte[] after, string backupDirectory) {
            Assert.AreEqual(before.Length, after.Length, "This fixture's replay does not need to grow or truncate the image.");
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(backupDirectory, "manifest-before.json")));
            var ranges = document.RootElement.GetProperty("Ranges").EnumerateArray()
                .Select(range => (Offset: checked((int)range.GetProperty("FileOffset").GetInt64()), Length: checked((int)range.GetProperty("Length").GetInt64())))
                .OrderBy(range => range.Offset).ToArray();
            var end = 0;
            foreach (var range in ranges) {
                Assert.IsTrue(before.AsSpan(end, range.Offset - end).SequenceEqual(after.AsSpan(end, range.Offset - end)), "Recovery changed bytes outside its metadata snapshot.");
                end = range.Offset + range.Length;
            }
            Assert.IsTrue(before.AsSpan(end).SequenceEqual(after.AsSpan(end)), "Recovery changed guest payload after its captured metadata regions.");
        }

        private static Exception AssertRefused(Action action) {
            Exception failure = null;
            try { action(); }
            catch (Exception error) { failure = error; }
            Assert.IsNotNull(failure, "The unsafe recovery operation was not refused.");
            return failure;
        }

        private static void WriteLogEntry(Span<byte> destination, byte[] template, ulong sequence, uint tail, int targetOffset) {
            template.CopyTo(destination);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], tail);
            BinaryPrimitives.WriteUInt64LittleEndian(destination[16..], sequence);
            BinaryPrimitives.WriteUInt64LittleEndian(destination[80..], (ulong)targetOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(destination[88..], sequence);
            destination[4..8].Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], VhdxHeader.Crc32C(destination.ToArray()));
        }

        private static byte[] CreateDataEntry(Guid guid, ulong sequence, uint tail, int target, int imageLength, byte[] payload) {
            var entry = new byte[8192];
            var descriptor = entry.AsSpan(64, 32);
            var data = entry.AsSpan(4096, 4096);
            "loge"u8.CopyTo(entry);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), 8192);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12), tail);
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(16), sequence);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(24), 1);
            guid.TryWriteBytes(entry.AsSpan(32, 16));
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(48), (ulong)imageLength);
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(56), (ulong)imageLength);
            "desc"u8.CopyTo(descriptor);
            payload.AsSpan(4092, 4).CopyTo(descriptor[4..8]);
            payload.AsSpan(0, 8).CopyTo(descriptor[8..16]);
            BinaryPrimitives.WriteUInt64LittleEndian(descriptor[16..], (ulong)target);
            BinaryPrimitives.WriteUInt64LittleEndian(descriptor[24..], sequence);
            "data"u8.CopyTo(data);
            BinaryPrimitives.WriteUInt32LittleEndian(data[4..], (uint)(sequence >> 32));
            payload.AsSpan(8, 4084).CopyTo(data[8..4092]);
            BinaryPrimitives.WriteUInt32LittleEndian(data[4092..], (uint)sequence);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), VhdxHeader.Crc32C(entry));
            return entry;
        }

        private static byte[] DataPattern(byte seed) => Enumerable.Range(0, 4096).Select(index => (byte)(seed + index * 17)).ToArray();

        private static void PutCircular(Span<byte> log, int offset, byte[] entry) {
            for (var index = 0; index < entry.Length; index++) { log[(offset + index) % log.Length] = entry[index]; }
        }

        private static void RunSta(Action action) {
            Exception failure = null;
            var thread = new Thread(() => {
                try { action(); }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "The recovery confirmation check did not finish.");
            if (failure != null) { ExceptionDispatchInfo.Capture(failure).Throw(); }
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string linkPath, string existingPath, IntPtr security);
    }
}
