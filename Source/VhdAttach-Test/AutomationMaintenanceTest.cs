using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach.Automation;
using VhdAttachCommon;
using TaskPlan = VhdAttach.Automation.AutomationOperations.MaintenanceTask;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    [DoNotParallelize]
    public class AutomationMaintenanceTest {
        private const long MiB = 1024L * 1024;
        private const string Id = "6e361ae7-76f9-4e7b-b993-8e55ea83c748";
        private const string ImageId = "2beafbe6-67dd-4ef0-bdee-bba552df9fff";
        private DirectoryInfo Folder;
        private string Journal => Path.Combine(Folder.FullName, ".vhdstudio-operations");

        [TestInitialize]
        public void Init() => Folder = Directory.CreateTempSubdirectory("VhdStudioHeadless-");

        [TestCleanup]
        public void Cleanup() {
            Assert.AreEqual(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), Folder.Parent.FullName, true);
            StringAssert.StartsWith(Folder.Name, "VhdStudioHeadless-");
            Assert.IsFalse(Folder.Attributes.HasFlag(FileAttributes.ReparsePoint));
            Folder.Delete(recursive: true);
        }

        private static AutomationResult Run(AutomationOperations api, string operation, object args) =>
            api.Execute(operation, JsonSerializer.SerializeToElement(args));

        private string Interrupted(bool reconciled = false, string root = null, string backupRoot = null) {
            root ??= Folder.FullName;
            var journal = Directory.CreateDirectory(Path.Combine(root, ".vhdstudio-operations"));
            var path = Path.Combine(journal.FullName, Id + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(new {
                requestId = Id, operation = "image_resize", state = "running", startedUtc = DateTimeOffset.UtcNow,
                path = Path.Combine(root, "source.vhdx"), destination = Path.Combine(backupRoot ?? root, "copy.vhdx"),
                expectedImageId = ImageId, fingerprint = new string('A', 64),
                reconciledUtc = reconciled ? DateTimeOffset.UtcNow : (DateTimeOffset?)null,
            }));
            return path;
        }

        private static void Completed(string root, string operation, string path, string destination) {
            var journal = Directory.CreateDirectory(Path.Combine(root, ".vhdstudio-operations"));
            File.WriteAllText(Path.Combine(journal.FullName, Id + ".json"), JsonSerializer.Serialize(new {
                requestId = Id, operation, path, destination, fingerprint = new string('A', 64),
                state = "succeeded", result = new { success = true },
            }));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void BackupFolderInsideWorkspaceCanRevealAChildBlockingMaintenance(bool historical) {
            var root = PathGuard.GetLongPath(Folder.FullName);
            var source = Path.Combine(root, "source.vhdx");
            var backups = PathGuard.GetLongPath(Folder.CreateSubdirectory("backups").FullName);
            var child = Path.Combine(backups, "child.avhdx");
            if (historical) { Completed(root, "image_backup", source, Path.Combine(backups, "copy.vhdx")); }
            using var api = new AutomationOperations(root, 256 * MiB, false);
            var planned = Path.Combine(historical ? root : backups, "new.vhdx");
            var scan = VirtualDiskImage.ScanDependents(source, api.KnownImages(historical, planned), null,
                folder => folder == backups ? [child] : [], _ => [source], path => path);
            Assert.AreEqual(child, scan.Dependents[0]);
            Assert.ThrowsExactly<InvalidOperationException>(scan.RequireNoDependents);
        }

        [TestMethod]
        public void RelocatedWorkspaceScansCurrentRootWithoutFollowingCompletedPaths() {
            var root = PathGuard.GetLongPath(Folder.CreateSubdirectory("workspace").FullName);
            var old = PathGuard.GetLongPath(Folder.CreateSubdirectory("workspace-old").FullName);
            Completed(root, "image_convert", Path.Combine(old, "a.vhdx"), Path.Combine(old, "b.vhd"));
            using var api = new AutomationOperations(root, 256 * MiB, false);
            var images = api.KnownImages(true, Path.Combine(old, "external-backup.vhdx"));
            var scan = VirtualDiskImage.ScanDependents(Path.Combine(root, "other", "c.vhdx"), images, null,
                folder => folder == root ? [Path.Combine(root, "child.vhdx")] :
                    folder == old ? throw new AssertFailedException("Scanned outside workspace") : [],
                _ => [@"other\c.vhdx"], path => path);
            Assert.AreEqual(Path.Combine(root, "child.vhdx"), scan.Dependents[0]);
        }

        [TestMethod]
        public void InaccessibleJournalIsNotAnEmptyQueue() {
            File.WriteAllText(Journal, "not a directory");
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, false);
            Assert.AreEqual("operation_failed", Run(api, "operation_pending", new { path = "source.vhdx" }).Error?.Code);
            Assert.AreEqual("operation_failed", Run(api, "image_compact", new { path = "source.vhdx", backupPath = "copy.vhdx" }).Error?.Code);
        }

        [TestMethod]
        public void UnknownRequestIsDiscoverableAndBlocksSourceAndDestination() {
            var file = Interrupted();
            var original = File.ReadAllText(file);
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, true);
            foreach (var path in new[] { "source.vhdx", "copy.vhdx" }) {
                var pending = Run(api, "operation_pending", new { path });
                Assert.IsTrue(pending.Success);
                StringAssert.Contains(JsonSerializer.Serialize(pending.Data), Id);
                var blocked = Run(api, "image_detach", new { path });
                Assert.AreEqual("outcome_unknown", blocked.Error?.Code);
                StringAssert.Contains(blocked.Error.Message, Id);
            }
            var refused = Run(api, "operation_reconcile", new { path = "source.vhdx", requestId = Id, expectedImageId = ImageId });
            Assert.AreEqual("approval_required", refused.Error?.Code);
            Assert.AreEqual(original, File.ReadAllText(file));
        }

        [TestMethod]
        public void WorkspaceReservationBlocksReconciliationAndWritesEvenWithTheUserMutexFree() {
            var file = Interrupted();
            var original = File.ReadAllText(file);
            using var root = PathGuard.Open(Folder.FullName, directory: true, rejectHardLinks: false);
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, true, confirmRecovery: Id);
            var target = new { path = "source.vhdx" };
            using (AutomationOperations.ReserveWorkspace(root.Identity)) {
                var reconcile = Run(api, "operation_reconcile", new {
                    target.path, requestId = Id, expectedImageId = ImageId, confirmDestinationMissing = true,
                });
                Assert.AreEqual("operation_busy", reconcile.Error?.Code);
                Assert.AreEqual("operation_busy", Run(api, "image_detach", target).Error?.Code);
                Assert.IsTrue(Run(api, "operation_pending", target).Success);
            }
            Assert.AreEqual("outcome_unknown", Run(api, "image_detach", target).Error?.Code);
            Assert.AreEqual(original, File.ReadAllText(file));
        }

        [TestMethod]
        public void RelativePendingLookupFindsBackupsOutsideTheWorkspace() {
            var root = Folder.CreateSubdirectory("images").FullName;
            var backup = Folder.CreateSubdirectory("backups").FullName;
            Interrupted(root: root, backupRoot: backup);
            using var api = new AutomationOperations(root, 256 * MiB, false, backupRoot: backup);
            JsonElement Requests(string path) {
                var result = Run(api, "operation_pending", new { path });
                Assert.IsTrue(result.Success, result.Error?.Message);
                return JsonSerializer.SerializeToElement(result.Data, JsonSerializerOptions.Web).GetProperty("requests");
            }
            Assert.AreEqual(Id, Requests("copy.vhdx")[0].GetProperty("requestId").GetString());
            Assert.AreEqual(0, Requests(Path.Combine(root, "copy.vhdx")).GetArrayLength());
            Assert.AreEqual(1, Requests(Path.Combine(backup, "copy.vhdx")).GetArrayLength());
            Assert.AreEqual(1, Requests("source.vhdx").GetArrayLength());
        }

        [TestMethod]
        [DataRow("image_backup")]
        [DataRow("image_compact")]
        [DataRow("image_resize")]
        public void BackupPreflightChecksFat32FileLimitBeforeReservingSpace(string operation) {
            var plan = new TaskPlan(operation, "source.vhdx", "copy.vhdx", ImageId, 0, false, false);
            const long limit = uint.MaxValue;
            const long capacity = 8192 * MiB;
            Assert.ThrowsExactly<IOException>(() => plan.PlannedCopyBytes(limit + 1, capacity, "FAT32"));
            Assert.AreEqual(limit, plan.PlannedCopyBytes(limit, capacity, "FAT32"));
            Assert.AreEqual(limit + 1, plan.PlannedCopyBytes(limit + 1, capacity, "exFAT"));
        }

        [TestMethod]
        public void UnclassifiedServiceErrorsCannotPermitAutomaticRetry() {
            Assert.AreEqual("outcome_unknown", AutomationOperations.ServiceError("OperationFailed"));
            Assert.AreEqual("outcome_unknown", AutomationOperations.ServiceError("Timeout"));
            Assert.AreEqual("volume_busy", AutomationOperations.ServiceError("InUse"));
        }

        [TestMethod]
        public void ConfirmationMustMatchImageAndBothRecoveredFiles() {
            var file = Interrupted();
            var original = File.ReadAllText(file);
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, true, confirmRecovery: Id);
            const string path = "source.vhdx";
            var wrong = Run(api, "operation_reconcile", new { path, requestId = Id, expectedImageId = Id });
            Assert.AreEqual("image_changed", wrong.Error?.Code);
            var omitted = Run(api, "operation_reconcile", new { path, requestId = Id, expectedImageId = ImageId });
            Assert.AreEqual("invalid_argument", omitted.Error?.Code);
            var otherCopy = Run(api, "operation_reconcile", new { path, requestId = Id, expectedImageId = ImageId, expectedDestinationImageId = Id });
            Assert.AreEqual("image_changed", otherCopy.Error?.Code);
            File.WriteAllText(Path.Combine(Folder.FullName, path), "present");
            var present = Run(api, "operation_reconcile", new { path, requestId = Id, confirmMissing = true, confirmDestinationMissing = true });
            Assert.AreEqual("image_changed", present.Error?.Code);
            Assert.AreEqual(original, File.ReadAllText(file));
        }

        [TestMethod]
        public void ReconciledRequestPreservesUncertainHistoryWithoutBlockingNewIds() {
            Interrupted(reconciled: true);
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, false);
            var status = Run(api, "operation_status", new { requestId = Id });
            var report = JsonSerializer.Serialize(status.Data);
            StringAssert.Contains(report, "reconciled");
            StringAssert.Contains(report, "outcome_unknown");
            var pending = Run(api, "operation_pending", new { path = "copy.vhdx" });
            Assert.IsTrue(pending.Success);
            Assert.IsFalse(JsonSerializer.Serialize(pending.Data).Contains(Id));
        }

        [TestMethod]
        [DataRow("image_compact")]
        [DataRow("image_resize")]
        [DataRow("image_backup")]
        [DataRow("image_convert")]
        public void MaintenanceDefaultsToReadOnlyAndRequiresBothGrantsAndImageIdentity(string operation) {
            var args = new Dictionary<string, object> {
                ["path"] = "source.vhdx", [operation is "image_compact" or "image_resize" ? "backupPath" : "destination"] = "copy.vhdx",
            };
            if (operation == "image_resize") { args.Add("sizeBytes", 128L * MiB); }
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, true);
            Assert.AreEqual("not_found", Run(api, operation, args).Error?.Code);
            args.Add("dryRun", false);
            Assert.AreEqual("approval_required", Run(api, operation, args).Error?.Code);
            using var enabled = new AutomationOperations(Folder.FullName, 256 * MiB, true, allowMaintenance: true);
            Assert.AreEqual("invalid_argument", Run(enabled, operation, args).Error?.Code);
            args.Add("expectedImageId", ImageId);
            Assert.AreEqual("not_found", Run(enabled, operation, args).Error?.Code);
            Assert.AreEqual(0, Folder.GetFileSystemInfos().Length);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void SelectionRejectsAnIdenticalReplacementOrRecreatedOutputFolder(bool replaceSource) {
            var source = Path.Combine(Folder.FullName, "source.vhdx");
            File.WriteAllText(source, "same contents");
            var output = Folder.CreateSubdirectory("backups").FullName;
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, true, allowMaintenance: true);
            string Token() {
                using var parent = PathGuard.Open(Folder.FullName, directory: true, rejectHardLinks: false);
                using var image = PathGuard.Open(source, directory: false, rejectHardLinks: true);
                using var destination = PathGuard.Open(output, directory: true, rejectHardLinks: false);
                return api.SelectionToken(parent, image, destination);
            }
            var expectedSelection = Token();
            Assert.AreEqual(64, expectedSelection.Length);
            Assert.AreEqual(expectedSelection, Token());
            if (replaceSource) {
                File.Move(source, source + ".old");
                File.Copy(source + ".old", source);
            } else {
                Directory.Move(output, output + ".old");
                Directory.CreateDirectory(output);
            }
            Assert.AreNotEqual(expectedSelection, Token());
            foreach (var dryRun in new[] { true, false }) {
                var result = Run(api, "image_backup", new {
                    path = source, destination = Path.Combine(output, "fresh.vhdx"), expectedSelection, expectedImageId = ImageId, dryRun,
                });
                Assert.AreEqual("image_changed", result.Error?.Code);
            }
            Assert.IsFalse(Directory.Exists(Journal));
        }

        [TestMethod]
        public void SetupCanDetectTheMaintenanceMarker() {
            using var marker = VhdAttach.App.ProtectSetup();
            using var observer = System.Threading.Mutex.OpenExisting(@"Global\VhdStudio");
            Assert.IsFalse(observer.SafeWaitHandle.IsInvalid);
        }

        [TestMethod]
        public void CancellationBeforeMaintenanceDoesNotCreateIntent() {
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, true, allowMaintenance: true);
            var args = JsonSerializer.SerializeToElement(new { path = "source.vhdx", backupPath = "copy.vhdx", expectedImageId = ImageId, dryRun = false });
            var result = api.Execute("image_compact", args, cancellation: new System.Threading.CancellationToken(true));
            Assert.AreEqual("cancelled", result.Error?.Code);
            Assert.IsFalse(Directory.Exists(Journal));
        }

        [TestMethod]
        public void InterruptedMaintenanceKeepsTheChecksumEvenWithoutASavedReceipt() {
            var task = new TaskPlan("image_compact", "source.vhdx", "copy.vhdx", ImageId, 0, false, false);
            var report = new AutomationOperations.MaintenanceReport(task, Id, _ => false);
            Assert.IsNull(report.Incomplete("Copy failed").Data);

            var digest = new string('A', 64);
            report.RecordBackup(digest);
            var failure = report.Incomplete("Compact failed");
            Assert.IsFalse(failure.Success);
            Assert.AreEqual("outcome_unknown", failure.Error.Code);
            var data = JsonSerializer.SerializeToElement(failure.Data, JsonSerializerOptions.Web);
            Assert.AreEqual(task.Destination, data.GetProperty("destination").GetString());
            Assert.AreEqual(digest, data.GetProperty("sha256").GetString());
            Assert.IsFalse(data.GetProperty("receiptSaved").GetBoolean());
        }

        [TestMethod]
        public void OutputScopeAndExistingCopiesAreProtectedEvenInPlans() {
            using var api = new AutomationOperations(Folder.FullName, 256 * MiB, false);
            const string path = "source.vhdx";
            Assert.AreEqual("outside_root", Run(api, "image_backup", new { path, destination = @"..\copy.vhdx" }).Error?.Code);
            Assert.AreEqual("unsupported_format", Run(api, "image_convert", new { path, destination = "disk.vsux" }).Error?.Code);
            Assert.AreEqual("invalid_argument", Run(api, "image_resize", new { path, backupPath = "copy.vhdx", sizeBytes = 512 * MiB }).Error?.Code);
            var partial = Path.Combine(Folder.FullName, "copy.vhdx.partial");
            File.WriteAllText(partial, "unchanged");
            Assert.AreEqual("already_exists", Run(api, "image_compact", new { path, backupPath = "copy.vhdx" }).Error?.Code);
            Assert.AreEqual("unchanged", File.ReadAllText(partial));
        }

        [TestMethod]
        public void MaintenanceChecksSourceKindCapacityAttachmentAndShrinkFloor() {
            var image = new VirtualDiskDetails {
                AttachedPathError = 55, Kind = VirtualDiskKind.Dynamic, Format = "VHDX", VirtualDiskId = Guid.Parse(ImageId),
                LogicalSectorSize = 4096, VirtualSize = 128 * MiB, SmallestSafeVirtualSize = 96 * MiB,
            };
            var resize = new TaskPlan("image_resize", "disk.vhdx", "copy.vhdx", ImageId, 96 * MiB, false, false);
            void Validate(TaskPlan task) => task.Validate(image, 256 * MiB);
            Validate(resize);
            Assert.ThrowsExactly<ArgumentException>(() => Validate(resize with { SizeBytes = 64 * MiB }));
            Assert.ThrowsExactly<ArgumentException>(() => Validate(resize with { Operation = "image_convert", Destination = "legacy.vhd" }));
            Assert.ThrowsExactly<AutomationOperations.AutomationException>(() => Validate(resize with { ExpectedImageId = Id }));
            image.Kind = VirtualDiskKind.Fixed;
            Assert.ThrowsExactly<ArgumentException>(() => Validate(resize with { Operation = "image_compact" }));
            image.Kind = VirtualDiskKind.Differencing;
            Assert.ThrowsExactly<AutomationOperations.AutomationException>(() => Validate(resize));
            image.AttachedPathError = 5;
            Assert.ThrowsExactly<IOException>(() => Validate(resize));
        }

        [TestMethod]
        public void ProgressCannotInterruptAChangeOrClaimEarlyCompletion() {
            var events = new List<int>();
            var task = new TaskPlan("image_resize", "disk.vhdx", "copy.vhdx", ImageId, 96 * MiB, false, false);
            var report = new AutomationOperations.ProgressReporter(Id, task, p => { events.Add(p.Percent); throw new IOException(); });
            report.SetPhase("Backup");
            report.Report(new VirtualDiskProgress(2, 2));
            report.SetPhase("Resize");
            report.Report(new VirtualDiskProgress(2, 2));
            report.Report(new VirtualDiskProgress(1, 2));
            report.SetPhase("Complete");
            CollectionAssert.AreEqual(new[] { 0, 50, 99, 100 }, events);
        }
    }
}
