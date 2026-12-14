using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using VhdAttach;
using VhdAttach.Storage;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public sealed class MaintenanceSelectionTest {
        private string Folder;
        private readonly List<string> Files = new();
        private readonly string SessionKey = @"Software\VhdStudioTests\" + Guid.NewGuid().ToString("N");

        private ImageSession Session(string path) => new(PathGuard.GetIdentity(path), Registry.CurrentUser, this.SessionKey);

        [TestInitialize]
        public void Initialize() {
            this.Folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("VhdStudioSelection-").FullName);
        }

        [TestCleanup]
        public void Cleanup() {
            Registry.CurrentUser.DeleteSubKeyTree(this.SessionKey, false);
            foreach (var file in this.Files) { File.Delete(file); }
            if (this.Folder != null) { Directory.Delete(this.Folder); }
        }

        private string NewPath(string name) {
            var file = Path.Combine(this.Folder, name);
            this.Files.Add(file);
            return file;
        }

        private string CreateFixture(string name) {
            var path = NewPath(name);
            File.WriteAllBytes(path, new byte[128 * 1024]);
            return path;
        }

        private static void AssertProtected(string path) {
            Assert.ThrowsExactly<IOException>(() => File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
            Assert.ThrowsExactly<IOException>(() => File.Move(path, path + ".moved"));
        }

        private sealed class InlineProgress(Action<VirtualDiskProgress> check) : IProgress<VirtualDiskProgress> {
            public void Report(VirtualDiskProgress value) => check(value);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void InterruptedSourceStopsBeforeConfirmationOrWslShutdown(bool wait) {
            var source = CreateFixture("source.vhdx");
            Session(source).Begin(source, readOnly: false);
            Assert.ThrowsExactly<InterruptedSessionException>(() => new MaintenanceSelection(source, waitForShutdown: wait, getSession: Session).Dispose());
            Assert.IsTrue(Session(source).Unconfirmed);
            using var released = File.OpenHandle(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        }

        [TestMethod]
        public void SessionStartedDuringWslShutdownStopsBeforeBackup() {
            var source = CreateFixture("source.vhdx");
            using var selection = new MaintenanceSelection(source, waitForShutdown: true, getSession: Session);
            Session(source).Begin(source, readOnly: true);
            Assert.ThrowsExactly<InterruptedSessionException>(selection.LockImages);
            using var released = File.OpenHandle(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void SessionStartedDuringConfirmationStopsTheHandoffEvenWithAVerifiedBackup(bool onParent) {
            var child = CreateFixture("child.bin");
            var parent = CreateFixture("parent.bin");
            var backup = NewPath("parent.backup.bin");
            using var selection = new MaintenanceSelection(child, parent, getSession: Session);
            selection.CreateBackup(parent, backup, null, CancellationToken.None);
            var interrupted = onParent ? parent : child;
            Session(interrupted).Begin(interrupted, readOnly: true);
            Assert.ThrowsExactly<InterruptedSessionException>(() => selection.BeginChange(child, parent, merge: true));
            AssertProtected(child);
            AssertProtected(parent);
            AssertProtected(backup);
            Assert.IsTrue(Session(interrupted).Unconfirmed);
        }

        [TestMethod]
        public void ExtensionCannotMountAnInterruptedImageOrReplayAPendingLog() {
            var source = CreateFixture("source.vhdx");
            Assert.ThrowsExactly<IOException>(() => PartitionExtender.WithTemporaryAttachment(
                source, null, AssertNeverCalled, () => "unexpected", AssertNeverCalled));
            File.WriteAllBytes(source, VsuxRecoveryTest.CreateStructuralFixture());
            Session(source).Begin(source, readOnly: false);
            Assert.ThrowsExactly<InterruptedSessionException>(() => PartitionExtender.WithTemporaryAttachment(
                source, Session(source), AssertNeverCalled, () => "unexpected", AssertNeverCalled));
            VsuxRecoveryTest.AddPendingLog(source, masked: false, keepVhdx: true);
            Assert.ThrowsExactly<IOException>(() => PartitionExtender.WithTemporaryAttachment(
                source, null, AssertNeverCalled, () => "unexpected", AssertNeverCalled));
            static void AssertNeverCalled() => Assert.Fail("No mount or detach should be attempted.");
        }

        [TestMethod]
        public void ExtensionCompletesOnlyItsOwnSessionAfterVerifiedDetach() {
            var source = CreateFixture("source.vhd");
            var result = PartitionExtender.WithTemporaryAttachment(source, Session(source),
                () => Assert.IsTrue(Session(source).Unconfirmed),
                () => "extended",
                () => Assert.IsTrue(Session(source).Unconfirmed));
            Assert.AreEqual("extended", result);
            Assert.IsFalse(Session(source).Unconfirmed);
            PartitionExtender.WithTemporaryAttachment(source, Session(source), () => { }, () => "extended",
                () => Session(source).Begin(source, readOnly: true));
            Assert.IsTrue(Session(source).Unconfirmed, "A replacement session belongs to a different mount.");
        }

        [TestMethod]
        public void AmbiguousTemporaryAttachFailureLeavesAWarningAndNeverDetachesAnotherMount() {
            var source = CreateFixture("source.vhd");
            Assert.ThrowsExactly<IOException>(() => PartitionExtender.WithTemporaryAttachment(
                source, Session(source), () => throw new IOException("Connection lost."),
                () => "unexpected", () => Assert.Fail("The temporary attach was never confirmed.")));
            Assert.IsTrue(Session(source).Unconfirmed);
        }

        [TestMethod]
        public void FailedTemporaryDetachKeepsTheSessionRecord() {
            var source = CreateFixture("source.vhd");
            var error = Assert.ThrowsExactly<PartitionExtender.DetachFailureException>(() =>
                PartitionExtender.WithTemporaryAttachment(source, Session(source), () => { }, () => "extended",
                    () => throw new IOException("Failed flush.")));
            StringAssert.Contains(error.Message, "Keep the drive connected");
            Assert.IsTrue(Session(source).Unconfirmed);
        }

        [TestMethod]
        public void FailedPartitionExtensionStillRequiresVerifiedDetach() {
            var source = CreateFixture("source.vhd");
            var detached = false;
            Assert.ThrowsExactly<IOException>(() => PartitionExtender.WithTemporaryAttachment(
                source, Session(source), () => { }, () => throw new IOException("Extension failed."), () => detached = true));
            Assert.IsTrue(detached);
            Assert.IsFalse(Session(source).Unconfirmed);
        }

        [TestMethod]
        public void Merge_ProtectsBothImagesAndTheCopyThroughVerification() {
            var child = CreateFixture("child.bin");
            var parent = CreateFixture("parent.bin");
            var backup = NewPath("parent-copy.bin");
            var verified = false;
            using (var selection = new MaintenanceSelection(child, parent)) {
                AssertProtected(child);
                AssertProtected(parent);
                selection.CreateBackup(parent, backup, new InlineProgress(p => {
                    if (p.Current <= p.Total / 2) { return; }
                    AssertProtected(child);
                    AssertProtected(parent);
                    verified = true;
                }), CancellationToken.None);
                Assert.IsTrue(verified);
                AssertProtected(child);
                AssertProtected(parent);
                AssertProtected(backup);
                selection.BeginChange(child, parent, merge: true);
                selection.VerifyMergeParent(parent);
                AssertProtected(backup);
                foreach (var image in new[] { child, parent }) {
                    using var writer = File.OpenHandle(image, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    Assert.ThrowsExactly<IOException>(() => File.Move(image, image + ".moved"));
                }
                selection.ReleaseForRecycle(child);
            }
            CollectionAssert.AreEqual(File.ReadAllBytes(parent), File.ReadAllBytes(backup));
        }

        [TestMethod]
        public void Merge_RefusesAnUnexpectedParentAndNeverReleasesAnUnrelatedChild() {
            var child = CreateFixture("child.bin");
            var parent = CreateFixture("parent.bin");
            var other = CreateFixture("different.bin");
            using var selection = new MaintenanceSelection(child, parent);
            Assert.ThrowsExactly<IOException>(() => selection.VerifyMergeParent(other));
            Assert.ThrowsExactly<IOException>(() => selection.BeginChange(child, other, merge: true));
            AssertProtected(child);
            AssertProtected(parent);
            selection.BeginChange(child, parent, merge: true);
            Assert.ThrowsExactly<IOException>(() => selection.VerifyMergeParent(other));
            Assert.ThrowsExactly<IOException>(() => selection.ReleaseForRecycle(other));
            Assert.ThrowsExactly<IOException>(() => File.Move(child, child + ".moved"));
        }

        [TestMethod]
        public void ChangedSelectionDuringWslShutdownIsRefusedEvenForAnIdenticalCopy() {
            var source = CreateFixture("source.bin");
            using var selection = new MaintenanceSelection(source, waitForShutdown: true);
            var saved = NewPath("saved.bin");
            File.Move(source, saved);
            File.Copy(saved, source);
            Assert.ThrowsExactly<IOException>(() => selection.LockImages());
            using var released = File.OpenHandle(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        }

        [TestMethod]
        public void BusyParentOrPendingLogPreventsAnyBackupOrChange() {
            var child = CreateFixture("child.bin");
            var parent = CreateFixture("parent.vhdx");
            using (File.OpenHandle(parent, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
                Assert.ThrowsExactly<IOException>(() => new MaintenanceSelection(child, parent).Dispose());
            }
            File.WriteAllBytes(parent, VsuxRecoveryTest.CreateStructuralFixture());
            VsuxRecoveryTest.AddPendingLog(parent, masked: false, keepVhdx: true);
            var error = Assert.ThrowsExactly<IOException>(() => new MaintenanceSelection(child, parent).Dispose());
            StringAssert.Contains(error.Message, "pending");
            using var released = File.OpenHandle(child, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        }

        [TestMethod]
        public void Relink_StillProtectsTheNewParentAtHandoff() {
            var child = CreateFixture("child.bin");
            var parent = CreateFixture("parent.bin");
            using var selection = new MaintenanceSelection(child, parent);
            selection.BeginChange(child, parent);
            using var writer = File.OpenHandle(child, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            AssertProtected(parent);
        }

        [TestMethod]
        public void FailedBackupNeverAuthorizesHandoff() {
            var source = CreateFixture("source.bin");
            var existing = CreateFixture("existing.bin");
            using var selection = new MaintenanceSelection(source);
            Assert.ThrowsExactly<IOException>(() => selection.CreateBackup(source, existing, null, CancellationToken.None));
            Assert.ThrowsExactly<InvalidOperationException>(() => selection.BeginChange(source));
            AssertProtected(source);
        }

        [TestMethod]
        public void Merge_RequiresTheBackupOfTheParentRatherThanTheChild() {
            var child = CreateFixture("child.bin");
            var parent = CreateFixture("parent.bin");
            using var selection = new MaintenanceSelection(child, parent);
            selection.CreateBackup(child, NewPath("child.backup.bin"), null, CancellationToken.None);
            Assert.ThrowsExactly<InvalidOperationException>(() => selection.BeginChange(child, parent, merge: true));
            AssertProtected(parent);
        }

        [TestMethod]
        public void Merge_StopsWhenWindowsResolvesADifferentParent() {
            var parent = NewPath("actual.vhdx");
            var child = NewPath("child.avhdx");
            var selected = NewPath("selected.vhdx");
            try {
                VirtualDiskImage.Create(parent, 64L * 1024 * 1024, false, null, CancellationToken.None);
                VirtualDiskImage.CreateDifferencing(parent, child, protectParent: false);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException) {
                Assert.Inconclusive("Cannot create a disposable Windows differencing chain here. " + error.Message);
            }
            File.Copy(parent, selected);
            var hash = ScratchDisk.HashFile(parent);
            using var selection = new MaintenanceSelection(child, selected);
            var errorResult = Assert.ThrowsExactly<IOException>(() => VirtualDiskImage.MergeIntoParent(child, null, selection));
            StringAssert.Contains(errorResult.Message, "changed");
            AssertProtected(child);
            AssertProtected(selected);
            Assert.AreEqual(hash, ScratchDisk.HashFile(parent));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void CancelAfterVerification_PreventsAnyOperationAndPreservesTheBackup(bool cancellable) {
            var image = CreateFixture("image.bin");
            var backup = NewPath("backup.bin");
            using var cancellation = new CancellationTokenSource();
            using var selection = new MaintenanceSelection(image);
            selection.CreateBackup(image, backup, null, cancellation.Token);
            var started = false;
            var operation = new MaintenanceForm.Operation {
                BackupOf = image, Cancellable = cancellable,
                Action = (_, _, _) => started = true,
            };
            cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() => operation.Execute(selection, null, null, cancellation.Token));
            Assert.IsFalse(started);
            AssertProtected(image);
            CollectionAssert.AreEqual(File.ReadAllBytes(image), File.ReadAllBytes(backup));
        }

        [TestMethod]
        public void NonInterruptibleOperationSuppressesCancellationOnlyOnceStarted() {
            var image = CreateFixture("image.bin");
            using var cancellation = new CancellationTokenSource();
            using var selection = new MaintenanceSelection(image);
            selection.CreateBackup(image, NewPath("backup.bin"), null, cancellation.Token);
            var operation = new MaintenanceForm.Operation {
                BackupOf = image, Cancellable = false,
                Action = (confirmed, _, token) => {
                    Assert.AreSame(selection, confirmed);
                    confirmed.BeginChange(image);
                    cancellation.Cancel();
                    Assert.IsFalse(token.CanBeCanceled);
                },
            };
            operation.Execute(selection, null, null, cancellation.Token);
            Assert.IsTrue(cancellation.IsCancellationRequested);
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void NativeMerge_ConfirmsTheSelectedParentOnTheWindowsHandle() {
            ScratchDisk.RequireElevation();
            var parent = NewPath("parent.vhdx");
            var child = NewPath("child.avhdx");
            var backup = NewPath("parent.backup.vhdx");
            VirtualDiskImage.Create(parent, 64L * 1024 * 1024, false, null, CancellationToken.None);
            VirtualDiskImage.CreateDifferencing(parent, child, protectParent: false);
            var original = ScratchDisk.HashFile(parent);
            using (var selection = new MaintenanceSelection(child, parent)) {
                selection.CreateBackup(parent, backup, null, CancellationToken.None);
                VirtualDiskImage.MergeIntoParent(child, null, selection);
                selection.ReleaseForRecycle(child);
            }
            Assert.AreEqual(original, ScratchDisk.HashFile(backup));
        }
    }
}
