using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public sealed class OperationBackupTest {
        private string Folder;
        private string Destination => Path.Combine(Folder, "working copy.vhdx");
        private string Partial => Destination + ".partial";
        private string Receipt => Partial + ".resume";

        [TestInitialize]
        public void Initialize() => Folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("VhdStudioOperationBackup-").FullName);

        [TestCleanup]
        public void Cleanup() {
            if (Folder == null) { return; }
            foreach (var file in Directory.GetFiles(Folder)) { File.Delete(file); }
            Directory.Delete(Folder);
        }

        private sealed class Inline(Action<VirtualDiskProgress> report) : IProgress<VirtualDiskProgress> {
            public void Report(VirtualDiskProgress value) => report(value);
        }

        private static string Digest(string path) {
            using var reader = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(reader));
        }

        private string PendingVhdx() {
            var fixture = VsuxRecoveryTest.CreatePendingImageAt(Folder, masked: false);
            var path = Path.ChangeExtension(fixture.Path, ".vhdx");
            File.Move(fixture.Path, path);
            return path;
        }

        [TestMethod]
        [DataRow("Copying")]
        [DataRow("Verifying")]
        public void PausedPendingLogBackupCanResumeButNeverAuthorizesReplayOnItsOwn(string phase) {
            var source = PendingVhdx();
            string before = Digest(source);
            using var cancel = new CancellationTokenSource();
            using (var pending = new VirtualDiskBackup.PendingLogReplay(source)) {
                var progress = new Inline(p => { if (p.Phase == phase) { cancel.Cancel(); } });
                Assert.ThrowsExactly<OperationCanceledException>(() => pending.CreateBackup(Destination, progress, cancel.Token));
                Assert.IsFalse(pending.HasVerifiedBackup);
                Assert.ThrowsExactly<IOException>(pending.Replay);
            }
            Assert.IsTrue(File.Exists(Partial) && File.Exists(Receipt));
            Assert.IsFalse(File.Exists(Destination));
            Assert.AreEqual(new CopyDestination(Destination, true), CopyDestination.FromPath(Partial, ".vhdx", true));
            Assert.ThrowsExactly<IOException>(() => CopyDestination.FromPath(Destination, ".vhdx", false));
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.Run(source, Destination, true, null, default));
            bool checkedSaved = false;
            using var resumed = new VirtualDiskBackup.PendingLogReplay(source);
            var digest = resumed.CreateBackup(Destination, new Inline(p => checkedSaved |= p.Phase == "Checking saved data"), default, resume: true);
            Assert.IsTrue(checkedSaved && resumed.HasVerifiedBackup);
            Assert.AreEqual(before, digest);
            Assert.AreEqual(before, Digest(source));
            Assert.AreEqual(before, Digest(Destination));
            Assert.IsTrue(VhdxHeader.NeedsLogReplay(Destination));
            Assert.IsFalse(File.Exists(Partial) || File.Exists(Receipt));
            Assert.ThrowsExactly<IOException>(() => File.OpenHandle(Destination, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
        }

        [TestMethod]
        public void OrdinaryMaintenanceStillValidatesTheResumedImageBeforeAllowingChanges() {
            var source = Path.Combine(Folder, "unusable.vhdx");
            File.WriteAllBytes(source, new byte[512 * 1024]);
            var original = Digest(source);
            using var cts = new CancellationTokenSource();
            using (var selection = new MaintenanceSelection(source)) {
                Assert.ThrowsExactly<OperationCanceledException>(() => selection.CreateBackup(source, Destination,
                    new Inline(_ => cts.Cancel()), cts.Token));
                Assert.ThrowsExactly<InvalidOperationException>(() => selection.BeginChange(source));
            }
            using var next = new MaintenanceSelection(source);
            string recorded = null;
            var error = Assert.ThrowsExactly<IOException>(() => next.CreateBackup(source, Destination, null, default, resume: true,
                recordHash: digest => {
                    recorded = digest;
                    Assert.IsFalse(next.HasVerifiedBackup);
                    Assert.ThrowsExactly<IOException>(() => File.OpenHandle(Destination, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
                }));
            Assert.AreEqual(original, recorded);
            StringAssert.Contains(error.Message, Destination);
            Assert.IsFalse(next.HasVerifiedBackup);
            Assert.ThrowsExactly<InvalidOperationException>(() => next.BeginChange(source));
            Assert.AreEqual(original, Digest(source));
            Assert.AreEqual(original, Digest(Destination));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void VsuxCopyCanRestartFromPartialAndStopBeforeAnyNativeReplay(bool locked) {
            var source = VsuxRecoveryTest.CreatePendingImageAt(Folder, masked: locked).Path;
            var original = Digest(source);
            using var cts = new CancellationTokenSource();
            var progress = new Inline(_ => cts.Cancel());
            Assert.ThrowsExactly<OperationCanceledException>(() => VsuxRecovery.CreateCopy(source, Destination, progress, cts.Token));
            Assert.IsFalse(File.Exists(Destination));
            Assert.IsTrue(File.Exists(Partial) && File.Exists(Receipt));
            Assert.ThrowsExactly<IOException>(() => VsuxRecovery.CreateCopy(source, Destination, null, default));
            bool saved = false, verified = false;
            using var stop = new CancellationTokenSource();
            var resumed = new Inline(p => {
                saved |= p.Phase == "Checking saved data";
                verified |= p.Phase == "Verifying" && p.Current == p.Total;
            });
            Assert.ThrowsExactly<OperationCanceledException>(() => VsuxRecovery.CreateCopy(source, Destination, resumed, stop.Token,
                () => { stop.Cancel(); Assert.IsTrue(saved && verified); }, resume: true));
            Assert.IsTrue(stop.IsCancellationRequested);
            Assert.AreEqual(original, Digest(source));
            Assert.AreEqual(original, Digest(Destination));
        }

        [TestMethod]
        [TestCategory("Quick")]
        public void RecoveredVhdxMustBeCleanAndCanOnlyRetryOnceReadOnly() {
            var attempts = 0;
            PipeResponse Attach(string path, bool readOnly, bool initialize, string avoidLetters) {
                attempts++;
                Assert.AreEqual(Destination, path);
                Assert.IsTrue(readOnly);
                Assert.IsFalse(initialize);
                Assert.AreEqual("YZ", avoidLetters);
                return new PipeResponse(true, "Pending again", "LogReplayRequired");
            }
            File.WriteAllBytes(Destination, VsuxRecoveryTest.CreateStructuralFixture());
            Assert.ThrowsExactly<InvalidOperationException>(() => AttachForm.AttachRecovered(Destination, "YZ", Attach));
            Assert.AreEqual(1, attempts);
            VsuxRecoveryTest.AddPendingLog(Destination, masked: false, keepVhdx: true);
            Assert.ThrowsExactly<InvalidOperationException>(() => AttachForm.AttachRecovered(Destination, "YZ", Attach));
            Assert.AreEqual(1, attempts);
        }

        [TestMethod]
        [TestCategory("Quick")]
        public void OrdinaryRecoveryRequiresASeparateStandaloneVhdx() {
            var source = PendingVhdx();
            // The two source gates precede the shared copy and replay path. No native disk is needed.
            ResumableBackup.RequireRecoveryPaths(source, Destination);
            using (File.OpenRead(source)) {
                VhdStudio.Vsux.VhdxLogRecovery.RequirePendingCopySource(source);
            }
            Assert.ThrowsExactly<ArgumentException>(() => VsuxRecovery.CreateCopy(source, source, null, default, continueVerified: true));
            Assert.ThrowsExactly<ArgumentException>(() => VsuxRecovery.CreateCopy(source, Destination + ".avhdx", null, default));
            using (var writer = File.OpenWrite(source)) { writer.Write("vsuxlock"u8); }
            Assert.ThrowsExactly<InvalidDataException>(() => VhdStudio.Vsux.VhdxLogRecovery.RequirePendingCopySource(source));
            using (var writer = File.OpenWrite(source)) {
                writer.Write("vhdxfile"u8);
                writer.Position = 2 * 1024 * 1024 + 65536 + 4; // Fixture's File Parameters flags.
                writer.WriteByte(2); // HasParent
            }
            Assert.ThrowsExactly<NotSupportedException>(() => VhdStudio.Vsux.VhdxLogRecovery.RequirePendingCopySource(source));
            Assert.IsFalse(File.Exists(Destination) || File.Exists(Partial) || File.Exists(Receipt));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void CompletedRecoveryCopyCanBeRecheckedAndDeclinedWithoutBeingRewritten(bool masked) {
            var source = StopBeforeReplay(masked);
            var original = Digest(source);
            var record = Digest(Receipt);
            var id = PathGuard.GetIdentity(Destination);
            var stamp = File.GetLastWriteTimeUtc(Destination);
            Assert.AreEqual(new CopyDestination(Destination, false, true), CopyDestination.FromPath(Destination, ".vhdx", false, true));
            Assert.ThrowsExactly<IOException>(() => CopyDestination.FromPath(Destination, ".vhdx", false));
            Assert.ThrowsExactly<IOException>(() => VsuxRecovery.CreateCopy(source, Destination, null, default));
            Assert.ThrowsExactly<ArgumentNullException>(() => VsuxRecovery.CreateCopy(source, Destination, null, default, continueVerified: true));
            bool scanned = false, confirmed = false;
            var progress = new Inline(p => {
                Assert.AreEqual("Checking verified copy", p.Phase);
                scanned |= p.Current == p.Total;
            });
            Assert.ThrowsExactly<OperationCanceledException>(() => VsuxRecovery.CreateCopy(source, Destination, progress, default,
                () => Assert.Fail("Declining must not start replay."), continueVerified: true, confirmReplay: () => {
                    Assert.IsTrue(scanned);
                    Assert.ThrowsExactly<IOException>(() => File.OpenHandle(Destination, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
                    Assert.ThrowsExactly<IOException>(() => File.OpenHandle(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
                    confirmed = true;
                    return false;
                }));
            Assert.IsTrue(confirmed);
            using var stop = new CancellationTokenSource();
            Assert.ThrowsExactly<OperationCanceledException>(() => VsuxRecovery.CreateCopy(source, Destination, progress, stop.Token,
                () => stop.Cancel(), continueVerified: true, confirmReplay: () => true));
            Assert.IsTrue(stop.IsCancellationRequested);
            Assert.AreEqual(id, PathGuard.GetIdentity(Destination));
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(Destination));
            Assert.AreEqual(record, Digest(Receipt));
            Assert.AreEqual(original, Digest(source));
            Assert.AreEqual(original, Digest(Destination));
        }

        private string StopBeforeReplay(bool masked = true) {
            var source = VsuxRecoveryTest.CreatePendingImageAt(Folder, masked).Path;
            using var stop = new CancellationTokenSource();
            Assert.ThrowsExactly<OperationCanceledException>(() => VsuxRecovery.CreateCopy(source, Destination, null, stop.Token, () => stop.Cancel()));
            Assert.IsTrue(File.Exists(Destination) && File.Exists(Receipt) && !File.Exists(Partial));
            return source;
        }

        [TestMethod]
        [DataRow("copy")]
        [DataRow("source")]
        [DataRow("record")]
        [DataRow("missing")]
        [DataRow("ambiguous")]
        [DataRow("changed")]
        [DataRow("both changed")]
        [DataRow("consumed")]
        public void UncertainCompletedCopyNeverReachesReplayConfirmation(string change) {
            var source = StopBeforeReplay();
            switch (change) {
                case "missing": File.Move(Receipt, Receipt + ".moved"); break;
                case "ambiguous": File.WriteAllText(Partial, "other copy"); break;
                case "both changed":
                case "changed":
                    foreach (var file in change == "changed" ? new[] { Destination } : new[] { source, Destination }) {
                        var stamp = File.GetLastWriteTimeUtc(file);
                        using (var writer = File.OpenWrite(file)) { writer.Position = writer.Length - 1; writer.WriteByte(0xA9); }
                        File.SetLastWriteTimeUtc(file, stamp);
                    }
                    break;
                case "consumed":
                    using (var input = File.OpenRead(source))
                    using (var output = File.OpenRead(Destination))
                    using (var record = ResumableBackup.OpenRecoveryRecord(Destination)) {
                        var saved = ResumableBackup.VerifyRecoveryRecord(source, Destination, input.SafeFileHandle, output.SafeFileHandle,
                            record, null, null, default);
                        saved.MarkReplayStarted(); // Simulate a crash before the record is removed.
                    }
                    break;
                default:
                    var path = change == "source" ? source : change == "copy" ? Destination : Receipt;
                    File.Move(path, path + ".old");
                    File.Copy(path + ".old", path);
                    break;
            }
            var original = Digest(source);
            var copy = Digest(Destination);
            Assert.ThrowsExactly<IOException>(() => VsuxRecovery.CreateCopy(source, Destination, null, default,
                () => Assert.Fail("Replay started."), continueVerified: true, confirmReplay: () => throw new AssertFailedException("Unexpected confirmation.")));
            Assert.AreEqual(original, Digest(source));
            Assert.AreEqual(copy, Digest(Destination));
        }

        [TestMethod]
        public void RecoveryRefusesACleanImageBeforeCreatingWorkingFiles() {
            var source = Path.Combine(Folder, "clean.vsux");
            File.WriteAllBytes(source, VsuxRecoveryTest.CreateStructuralFixture());
            var before = Digest(source);
            var error = Assert.ThrowsExactly<IOException>(() => VsuxRecovery.CreateCopy(source, Destination, null, default));
            StringAssert.Contains(error.Message, "no longer has a pending log");
            Assert.IsFalse(File.Exists(Destination) || File.Exists(Partial) || File.Exists(Receipt));
            Assert.AreEqual(before, Digest(source));
        }

        [TestMethod]
        public void CancellationDuringCompletedCopyRecheckKeepsTheRecord() {
            var source = StopBeforeReplay();
            var receipt = Digest(Receipt);
            using var stop = new CancellationTokenSource();
            Assert.ThrowsExactly<OperationCanceledException>(() => VsuxRecovery.CreateCopy(source, Destination, new Inline(_ => stop.Cancel()),
                stop.Token, continueVerified: true, confirmReplay: () => throw new AssertFailedException()));
            Assert.AreEqual(receipt, Digest(Receipt));
            Assert.AreEqual(Digest(source), Digest(Destination));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void DamagedUncommittedTailRequiresConsentAndIsPreservedBeforeRecopy(bool consent) {
            var source = PendingVhdx();
            using (var stream = File.OpenWrite(source)) { stream.SetLength(6 * 1024 * 1024); }
            var original = Digest(source);
            using var cts = new CancellationTokenSource();
            var stop = new Inline(_ => cts.Cancel());
            using (var selection = new VirtualDiskBackup.PendingLogReplay(source)) {
                Assert.ThrowsExactly<OperationCanceledException>(() => selection.CreateBackup(Destination, stop, cts.Token));
            }
            var tail = RandomNumberGenerator.GetBytes(3456);
            using (var damaged = File.Open(Partial, FileMode.Append)) { damaged.Write(tail); }
            var saved = Digest(Partial);
            var record = Digest(Receipt);
            string tailPath = null;
            bool Confirm(string path, long bytes) {
                tailPath = path;
                Assert.AreEqual((long)tail.Length, bytes);
                return consent;
            }
            using var next = new VirtualDiskBackup.PendingLogReplay(source);
            if (consent) {
                Assert.AreEqual(original, next.CreateBackup(Destination, null, default, true, Confirm));
                CollectionAssert.AreEqual(tail, File.ReadAllBytes(tailPath));
                Assert.AreEqual(original, Digest(Destination));
            } else {
                Assert.ThrowsExactly<OperationCanceledException>(() => next.CreateBackup(Destination, null, default, true, Confirm));
                Assert.IsFalse(File.Exists(tailPath) || File.Exists(Destination));
                Assert.AreEqual(saved, Digest(Partial));
                Assert.AreEqual(record, Digest(Receipt));
                Assert.IsFalse(next.HasVerifiedBackup);
            }
            Assert.IsNotNull(tailPath);
            Assert.AreEqual(original, Digest(source));
        }

        [TestMethod]
        public void FailedCopyAfterPeriodicFlushKeepsTheAuthenticatedPrefix() {
            const long boundary = 64L * 1024 * 1024;
            var source = PendingVhdx();
            using (var stream = File.OpenWrite(source)) { stream.SetLength(boundary + 4 * 1024 * 1024); }
            var original = Digest(source);
            var stop = new Inline(p => {
                if (p.Phase == "Copying" && p.Current >= boundary) { throw new IOException("Simulated power interruption"); }
            });
            using (var first = new VirtualDiskBackup.PendingLogReplay(source)) {
                var error = Assert.ThrowsExactly<IOException>(() => first.CreateBackup(Destination, stop, default));
                StringAssert.Contains(error.Message, "Simulated power interruption");
            }
            Assert.AreEqual(boundary, new FileInfo(Partial).Length);
            using (var file = File.OpenWrite(Partial)) { file.Position = boundary - 1; file.WriteByte(1); }
            var damaged = Digest(Partial);
            bool asked = false;
            using var resumed = new VirtualDiskBackup.PendingLogReplay(source);
            Assert.ThrowsExactly<IOException>(() => resumed.CreateBackup(Destination, null, default, true, (_, _) => asked = true));
            Assert.IsFalse(asked || resumed.HasVerifiedBackup);
            Assert.AreEqual(damaged, Digest(Partial));
            Assert.AreEqual(original, Digest(source));
        }

        [TestMethod]
        public void ConfirmedPrefixDamageIsNeverEligibleForTailReplacement() {
            var source = PendingVhdx();
            using var cts = new CancellationTokenSource();
            using (var selection = new VirtualDiskBackup.PendingLogReplay(source)) {
                Assert.ThrowsExactly<OperationCanceledException>(() => selection.CreateBackup(Destination, new Inline(_ => cts.Cancel()), cts.Token));
            }
            using (var file = File.OpenWrite(Partial)) { file.WriteByte(0); }
            var damaged = Digest(Partial);
            var record = Digest(Receipt);
            bool asked = false;
            using var next = new VirtualDiskBackup.PendingLogReplay(source);
            Assert.ThrowsExactly<IOException>(() => next.CreateBackup(Destination, null, default, true, (_, _) => asked = true));
            Assert.IsFalse(asked || next.HasVerifiedBackup);
            Assert.AreEqual(damaged, Digest(Partial));
            Assert.AreEqual(record, Digest(Receipt));
            Assert.IsFalse(File.Exists(Destination));
        }
    }
}
