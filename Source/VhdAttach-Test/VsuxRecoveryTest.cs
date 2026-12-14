using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttachTest {

    [TestClass]
    public class VsuxRecoveryTest {
        private string Folder;

        [TestInitialize]
        public void Init() {
            this.Folder = PathGuard.GetLongPath(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "VhdStudioVsuxRecovery-" + Guid.NewGuid().ToString("N"))).FullName);
        }

        [TestCleanup]
        public void Cleanup() {
            if (this.Folder == null || !Directory.Exists(this.Folder)) { return; }
            foreach (var file in Directory.GetFiles(this.Folder)) { File.Delete(file); }
            Directory.Delete(this.Folder); // Only this test's flat directory; recovery never attaches its fixtures.
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void PendingLogInspection_IsReadOnlyAndNormalUnlockStillRefuses(bool masked) {
            var fixture = this.CreatePendingImage(masked);
            var sourceHash = ScratchDisk.HashFile(fixture.Path);

            using (new FileStream(fixture.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                Assert.IsTrue(VsuxOperations.NeedsLogReplay(fixture.Path), "Inspection must work when all writers are denied.");
            }
            Assert.ThrowsExactly<PendingVhdxLogException>(() => VsuxOperations.Unlock(fixture.Path, "unused password"));

            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(fixture.Path), "Inspecting or refusing the pending log changed the source.");
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void PendingLogInspection_RefusesLiveWriterUntilItCloses(bool masked) {
            var source = this.CreatePendingImage(masked).Path;
            var sourceHash = ScratchDisk.HashFile(source);

            using (new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
                Assert.ThrowsExactly<VsuxImageInUseException>(() => VsuxOperations.NeedsLogReplay(source));
                if (masked) {
                    Assert.IsTrue(VsuxOperations.GetInfo(source).IsLocked, "Status must still be able to read a shared image.");
                }
            }

            Assert.IsTrue(VsuxOperations.NeedsLogReplay(source), "After the writer closes, an uncleared log needs recovery.");
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(source));
        }

        [TestMethod]
        public void Recovery_RefusesExistingDestinationWithoutChangingEitherFile() {
            var source = this.CreatePendingImage(masked: true).Path;
            var destination = Path.Combine(this.Folder, "existing.vhdx");
            File.WriteAllText(destination, "Existing important contents");
            var sourceHash = ScratchDisk.HashFile(source);
            var destinationHash = ScratchDisk.HashFile(destination);

            Assert.ThrowsExactly<IOException>(() => VhdAttach.VsuxRecovery.CreateCopy(source, destination, null, CancellationToken.None));

            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(source));
            Assert.AreEqual(destinationHash, ScratchDisk.HashFile(destination), "Recovery overwrote an existing destination.");
        }

        [TestMethod]
        public void Recovery_CancellationDoesNotChangeSourceOrLeavePartialCopy() {
            var source = this.CreatePendingImage(masked: true).Path;
            var destination = Path.Combine(this.Folder, "cancelled.vhdx");
            var sourceHash = ScratchDisk.HashFile(source);

            Assert.ThrowsExactly<OperationCanceledException>(() => VhdAttach.VsuxRecovery.CreateCopy(source, destination, null, new CancellationToken(canceled: true)));

            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(source));
            Assert.IsFalse(File.Exists(destination), "A cancelled copy must not be offered as a recovered disk.");
        }

        [TestMethod]
        public void Recovery_RefusesSourceThatIsOpenForWriting() {
            var source = this.CreatePendingImage(masked: false).Path;
            var destination = Path.Combine(this.Folder, "busy.vhdx");
            var sourceHash = ScratchDisk.HashFile(source);

            using (new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
                Assert.ThrowsExactly<IOException>(() => VhdAttach.VsuxRecovery.CreateCopy(source, destination, null, CancellationToken.None));
            }

            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(source));
            Assert.IsFalse(File.Exists(destination));
        }

        [TestMethod]
        public void Recovery_CopyIdentityFailurePreservesTheFullyVerifiedCopy() {
            var source = this.CreatePendingImage(masked: true).Path;
            var destination = Path.Combine(this.Folder, "identity-check-failed.vhdx");
            var sourceHash = ScratchDisk.HashFile(source);

            Assert.ThrowsExactly<InvalidDataException>(() => VirtualDiskBackup.Create(source, destination, null,
                CancellationToken.None, () => throw new InvalidDataException("Cannot capture recovery copy identity.")));

            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(source));
            Assert.IsTrue(File.Exists(destination), "A failure after checksum verification must retain the completed recovery copy.");
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(destination));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DataRow(false)]
        [DataRow(true)]
        public void Recovery_ReplaysPendingUpdateOnlyOnVerifiedCopy(bool masked) {
            ScratchDisk.RequireElevation();
            var fixture = this.CreatePendingImage(masked, native: true);
            var sourceHash = ScratchDisk.HashFile(fixture.Path);
            var destination = Path.Combine(this.Folder, "recovered.vhdx");
            var replayStarting = false;

            VhdAttach.VsuxRecovery.CreateCopy(fixture.Path, destination, null, CancellationToken.None, () => {
                Assert.AreEqual(sourceHash, ScratchDisk.HashFile(destination), "The replay phase started before an exact working copy was available.");
                replayStarting = true;
            });

            Assert.IsTrue(replayStarting);
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(fixture.Path), "Recovery changed the original VSUX image.");
            var recovered = File.ReadAllBytes(destination);
            Assert.IsTrue(recovered.AsSpan(0, 8).SequenceEqual("vhdxfile"u8));
            Assert.IsFalse(VhdxHeader.Parse(recovered).HasPendingLog, "Windows left the recovered copy's log pending.");
            Assert.IsTrue(recovered.AsSpan(fixture.UpdateOffset, 4096).IndexOfAnyExcept((byte)0) < 0,
                "The pending zero-descriptor update was not applied; merely clearing the log flag is not recovery.");
            var original = File.ReadAllBytes(fixture.Path);
            Assert.IsTrue(original.AsSpan(fixture.UpdateOffset, 4096).IndexOfAnyExcept((byte)0x5A) < 0);
            Assert.IsNull(VirtualDiskImage.GetDetails(destination).AttachedPath, "Offline recovery must not attach the working copy.");
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Recovery_ContinuesVerifiedCopyOnceWithFreshConsent() {
            ScratchDisk.RequireElevation();
            var fixture = this.CreatePendingImage(masked: true, native: true);
            var sourceHash = ScratchDisk.HashFile(fixture.Path);
            var destination = Path.Combine(this.Folder, "continued.vhdx");
            using var stop = new CancellationTokenSource();
            Assert.ThrowsExactly<OperationCanceledException>(() => VhdAttach.VsuxRecovery.CreateCopy(fixture.Path, destination, null, stop.Token, () => stop.Cancel()));
            var identity = PathGuard.GetIdentity(destination);
            bool confirmed = false;
            VhdAttach.VsuxRecovery.CreateCopy(fixture.Path, destination, null, default,
                continueVerified: true, confirmReplay: () => confirmed = true);
            Assert.IsTrue(confirmed);
            Assert.AreEqual(identity, PathGuard.GetIdentity(destination));
            Assert.IsFalse(VhdxHeader.Parse(File.ReadAllBytes(destination)).HasPendingLog);
            Assert.ThrowsExactly<IOException>(() => VhdAttach.VsuxRecovery.CreateCopy(fixture.Path, destination, null, default,
                continueVerified: true, confirmReplay: () => throw new AssertFailedException()));
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(fixture.Path));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Recovery_InvalidLogKeepsOriginalAndCompletedWorkingCopy() {
            ScratchDisk.RequireElevation();
            var fixture = this.CreatePendingImage(masked: true, validLog: false, native: true);
            var sourceHash = ScratchDisk.HashFile(fixture.Path);
            var destination = Path.Combine(this.Folder, "failed.vhdx");
            Exception failure = null;

            try { VhdAttach.VsuxRecovery.CreateCopy(fixture.Path, destination, null, CancellationToken.None); }
            catch (Exception error) { failure = error; }

            Assert.IsNotNull(failure, "A nonzero LogGuid without a valid log sequence must not be treated as a successful recovery.");
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(fixture.Path), "Failed replay changed the original.");
            Assert.IsTrue(File.Exists(destination), "Retain the completed working copy after a replay failure for further recovery.");
            Assert.AreEqual(new FileInfo(fixture.Path).Length, new FileInfo(destination).Length);
            Assert.ThrowsExactly<IOException>(() => VhdAttach.VsuxRecovery.CreateCopy(fixture.Path, destination, null, default,
                continueVerified: true, confirmReplay: () => throw new AssertFailedException("Cannot retry a failed replay on the same copy.")));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void Recovery_RefusesReplacedVerifiedDestinationBeforeAnyWrite() {
            ScratchDisk.RequireElevation();
            var fixture = this.CreatePendingImage(masked: true, native: true);
            var sourceHash = ScratchDisk.HashFile(fixture.Path);
            var destination = Path.Combine(this.Folder, "replaced.vhdx");
            var preservedCopy = Path.Combine(this.Folder, "original-working-copy.vhdx");
            string replacementHash = null;

            var error = Assert.ThrowsExactly<IOException>(() => VhdAttach.VsuxRecovery.CreateCopy(
                fixture.Path, destination, null, CancellationToken.None, () => {
                    File.Move(destination, preservedCopy, overwrite: false);
                    using (var disk = new Medo.IO.VirtualDisk(destination)) {
                        disk.Create(64L * 1024 * 1024, Medo.IO.VirtualDiskCreateOptions.None, 0, 0, Medo.IO.VirtualDiskType.Vhdx);
                    }
                    replacementHash = ScratchDisk.HashFile(destination);
                }));

            StringAssert.Contains(error.Message, "replaced");
            Assert.IsNotNull(replacementHash);
            Assert.AreEqual(replacementHash, ScratchDisk.HashFile(destination), "Recovery changed a file substituted for its verified working copy.");
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(fixture.Path));
            Assert.AreEqual(sourceHash, ScratchDisk.HashFile(preservedCopy));
        }

        private (string Path, int UpdateOffset) CreatePendingImage(bool masked, bool validLog = true, bool native = false) =>
            CreatePendingImageAt(this.Folder, masked, validLog, native);

        internal static (string Path, int UpdateOffset) CreatePendingImageAt(string folder, bool masked, bool validLog = true, bool native = false) {
            var image = Path.Combine(folder, "disposable-" + Guid.NewGuid().ToString("N") + ".vhdx");
            if (native) {
                try {
                    using (var disk = new Medo.IO.VirtualDisk(image)) {
                        disk.Create(64L * 1024 * 1024, Medo.IO.VirtualDiskCreateOptions.None, 0, 0, Medo.IO.VirtualDiskType.Vhdx);
                    }
                } catch (Exception error) when (error is Win32Exception || error is IOException || error is UnauthorizedAccessException || error is NotSupportedException) {
                    Assert.Inconclusive("Cannot create disposable VHDX files in this environment: " + error.Message);
                }
            } else {
                File.WriteAllBytes(image, CreateStructuralFixture());
            }

            return AddPendingLog(image, masked, validLog);
        }

        internal static (string Path, int UpdateOffset) AddPendingLog(string image, bool masked, bool validLog = true, bool keepVhdx = false) {
            var bytes = File.ReadAllBytes(image);
            var header = VhdxHeader.Parse(bytes);
            Assert.IsNotNull(header);
            var metadataOffset = 0;
            var metadataLength = 0;
            var metadataId = new Guid("8B7CA206-4790-4B9A-B8FE-575F050F886E");
            for (var index = 0; index < BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(196608 + 8)); index++) {
                var entry = 196608 + 16 + index * 32;
                if (new Guid(bytes.AsSpan(entry, 16)) != metadataId) { continue; }
                metadataOffset = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(entry + 16)));
                metadataLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(entry + 24)));
            }
            Assert.IsTrue(metadataOffset > 0 && metadataLength >= 65536 + 4096);
            var updateOffset = metadataOffset + metadataLength - 4096;
            for (var index = 0; index < BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(metadataOffset + 10)); index++) {
                var entry = metadataOffset + 32 + index * 32;
                var itemOffset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(entry + 16));
                var itemLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(entry + 20));
                Assert.IsTrue((ulong)itemOffset + itemLength <= (ulong)(metadataLength - 4096), "The fixture's replay target overlaps actual metadata.");
            }

            // MS-VHDX 2.3.1.1/2.3.1.2: a valid single-entry sequence zeroes one unused
            // metadata sector. This proves native replay applies the update without touching payload.
            bytes.AsSpan(updateOffset, 4096).Fill(0x5A);
            var logGuid = Guid.NewGuid();
            var logOffset = checked((int)header.LogOffset);
            bytes.AsSpan(logOffset, header.LogLength).Clear();
            if (validLog) {
                var log = bytes.AsSpan(logOffset, 4096);
                "loge"u8.CopyTo(log);
                BinaryPrimitives.WriteUInt32LittleEndian(log[8..], 4096);
                BinaryPrimitives.WriteUInt64LittleEndian(log[16..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(log[24..], 1);
                logGuid.TryWriteBytes(log[32..48]);
                BinaryPrimitives.WriteUInt64LittleEndian(log[48..], (ulong)bytes.Length);
                BinaryPrimitives.WriteUInt64LittleEndian(log[56..], (ulong)bytes.Length);
                "zero"u8.CopyTo(log[64..]);
                BinaryPrimitives.WriteUInt64LittleEndian(log[72..], 4096);
                BinaryPrimitives.WriteUInt64LittleEndian(log[80..], (ulong)updateOffset);
                BinaryPrimitives.WriteUInt64LittleEndian(log[88..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(log[4..], VhdxHeader.Crc32C(log.ToArray()));
            }
            foreach (var headerOffset in new[] { 65536, 131072 }) {
                var current = bytes.AsSpan(headerOffset, 4096);
                logGuid.TryWriteBytes(current[48..64]);
                current[4..8].Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(current[4..], VhdxHeader.Crc32C(current.ToArray()));
            }
            if (masked) { "vsuxlock"u8.CopyTo(bytes); }
            var container = keepVhdx ? image : Path.ChangeExtension(image, ".vsux");
            if (!string.Equals(image, container, StringComparison.OrdinalIgnoreCase)) { File.Move(image, container, overwrite: false); }
            File.WriteAllBytes(container, bytes); // Only this test's newly created disposable image.
            return (container, updateOffset);
        }

        internal static byte[] CreateStructuralFixture() {
            // Header/metadata-only fixtures keep non-mutating safeguards testable without
            // Windows virtual-disk privileges. Replay tests above always use native creation.
            var bytes = new byte[4 * 1024 * 1024];
            "vhdxfile"u8.CopyTo(bytes);
            var fileWriteGuid = Guid.NewGuid();
            var dataWriteGuid = Guid.NewGuid();
            foreach (var offset in new[] { 65536, 131072 }) {
                var header = bytes.AsSpan(offset, 4096);
                "head"u8.CopyTo(header);
                BinaryPrimitives.WriteUInt64LittleEndian(header[8..], offset == 65536 ? 1u : 2u);
                fileWriteGuid.TryWriteBytes(header[16..32]);
                dataWriteGuid.TryWriteBytes(header[32..48]);
                BinaryPrimitives.WriteUInt16LittleEndian(header[66..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(header[68..], 1024 * 1024);
                BinaryPrimitives.WriteUInt64LittleEndian(header[72..], 1024 * 1024);
                BinaryPrimitives.WriteUInt32LittleEndian(header[4..], VhdxHeader.Crc32C(header.ToArray()));
            }
            foreach (var offset in new[] { 196608, 262144 }) {
                var table = bytes.AsSpan(offset, 65536);
                "regi"u8.CopyTo(table);
                BinaryPrimitives.WriteUInt32LittleEndian(table[8..], 2);
                new Guid("8B7CA206-4790-4B9A-B8FE-575F050F886E").TryWriteBytes(table[16..32]);
                BinaryPrimitives.WriteUInt64LittleEndian(table[32..], 2 * 1024 * 1024);
                BinaryPrimitives.WriteUInt32LittleEndian(table[40..], 1024 * 1024);
                BinaryPrimitives.WriteUInt32LittleEndian(table[44..], 1);
                new Guid("2DC27766-F623-4200-9D64-115E9BFD4A08").TryWriteBytes(table[48..64]);
                BinaryPrimitives.WriteUInt64LittleEndian(table[64..], 3 * 1024 * 1024);
                BinaryPrimitives.WriteUInt32LittleEndian(table[72..], 1024 * 1024);
                BinaryPrimitives.WriteUInt32LittleEndian(table[76..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(table[4..], VhdxHeader.Crc32C(table.ToArray()));
            }
            var metadata = bytes.AsSpan(2 * 1024 * 1024, 1024 * 1024);
            "metadata"u8.CopyTo(metadata);
            BinaryPrimitives.WriteUInt16LittleEndian(metadata[10..], 5);
            WriteMetadata(metadata, 0, "CAA16737-FA36-4D43-B3B6-33F0AA44E76B", 65536, 8, 4);
            WriteMetadata(metadata, 1, "2FA54224-CD1B-4876-B211-5DBED83BF4B8", 65544, 8, 6);
            WriteMetadata(metadata, 2, "BECA12AB-B2E6-4523-93EF-C309E000C746", 65552, 16, 6);
            WriteMetadata(metadata, 3, "8141BF1D-A96F-4709-BA47-F233A8FAAB5F", 65568, 4, 6);
            WriteMetadata(metadata, 4, "CDA348C7-445D-4471-9CC9-E9885251C556", 65572, 4, 6);
            BinaryPrimitives.WriteUInt32LittleEndian(metadata[65536..], 2 * 1024 * 1024);
            BinaryPrimitives.WriteUInt64LittleEndian(metadata[65544..], 64 * 1024 * 1024);
            Guid.NewGuid().TryWriteBytes(metadata[65552..65568]);
            BinaryPrimitives.WriteUInt32LittleEndian(metadata[65568..], 512);
            BinaryPrimitives.WriteUInt32LittleEndian(metadata[65572..], 4096);
            return bytes;
        }

        private static void WriteMetadata(Span<byte> metadata, int index, string id, uint offset, uint length, uint flags) {
            var entry = metadata[(32 + index * 32)..];
            new Guid(id).TryWriteBytes(entry[..16]);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[16..], offset);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[20..], length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[24..], flags);
        }
    }
}
