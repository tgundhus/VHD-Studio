using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using VhdAttach;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttachTest {
    [TestClass]
    [DoNotParallelize]
    public sealed class ImageSessionTest {
        private string Folder;
        private readonly string Key = @"Software\VhdStudioTests\" + Guid.NewGuid().ToString("N");

        [TestInitialize]
        public void Init() => Folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("SessionCheck-").FullName);

        [TestCleanup]
        public void Cleanup() {
            Registry.CurrentUser.DeleteSubKeyTree(Key, false);
            foreach (var file in Directory.GetFiles(Folder)) { File.Delete(file); }
            Directory.Delete(Folder);
        }

        private ImageSession Open(string path) => new(PathGuard.GetIdentity(path), Registry.CurrentUser, Key);

        [TestMethod]
        public void MissingDetachSurvivesRestartAndReopenedReadOnlySessionRequiresItsOwnDetach() {
            var path = Path.Join(Folder, "archive.vhdx");
            File.WriteAllBytes(path, [1, 2, 3]);
            var first = Open(path);
            Assert.IsFalse(first.Unconfirmed);
            first.Begin(path, readOnly: false);
            var restarted = Open(path);
            Assert.IsTrue(restarted.Unconfirmed);
            Assert.ThrowsExactly<InterruptedSessionException>(() => restarted.RequireReadOnly(false));
            restarted.RequireReadOnly(true);
            var current = restarted.Begin(path, readOnly: true);
            restarted.Complete(path);
            Assert.IsTrue(Open(path).Unconfirmed, "An old completion must not remove the newer session.");
            current.Complete(path);
            Assert.IsFalse(Open(path).Unconfirmed);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        }

        [TestMethod]
        public void AlreadyLockedVsuxDoesNotClearAnInterruptedSession() {
            var path = Path.Join(Folder, "already-locked.vsux");
            const string password = "Disposable lock test password";
            VsuxCreation.Create(path, 64L * 1024 * 1024, false, password);
            Open(path).Begin(path, readOnly: false);
            var hash = ScratchDisk.HashFile(path);

            VsuxForm.LockImage(path, password, expectedIdentity: null, Open(path));

            Assert.ThrowsExactly<InterruptedSessionException>(() => Open(path).RequireReadOnly(false));
            Assert.AreEqual(hash, ScratchDisk.HashFile(path));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        public void VsuxInterruptedSessionRequiresAMountedDetachAndRelock() {
            ScratchDisk.RequireElevation();
            var path = Path.Join(Folder, "interrupted.vsux");
            const string password = "Disposable lock test password";
            VsuxCreation.Create(path, 64L * 1024 * 1024, false, password);
            Open(path).Begin(path, readOnly: false);
            VsuxOperations.Unlock(path, password);
            var identity = PathGuard.GetIdentity(path);
            VsuxForm.LockImage(path, password, identity, Open(path));
            Assert.IsTrue(VsuxOperations.IsLockedForRemoval(path));
            Assert.ThrowsExactly<InterruptedSessionException>(() => Open(path).RequireReadOnly(false));

            try {
                VsuxOperations.Attach(path, password, readOnly: true, () => Open(path).Begin(path, readOnly: true));
                Assert.ThrowsExactly<IOException>(() => VsuxForm.LockImage(path, null, default(PathGuard.FileIdentity), Open(path)));
                Assert.IsTrue(Open(path).Unconfirmed);
                Assert.IsTrue(VsuxOperations.GetInfo(path).IsAttached);
                VsuxForm.LockImage(path, null, identity, Open(path));
                Assert.IsFalse(Open(path).Unconfirmed);
                Assert.IsTrue(VsuxOperations.IsLockedForRemoval(path));
                Assert.IsFalse(VsuxOperations.HasUnlockSession(path));
            } finally {
                VsuxOperations.Lock(path, password);
            }
        }

        [TestMethod]
        public void ExclusiveUnlockCanRecordTheMarkerAndReconnectionsUseTheVolumeAndFileId() {
            var path = Path.Join(Folder, "archive.vsux");
            File.WriteAllBytes(path, [1, 2, 3]);
            var first = Open(path);
            using (var exclusive = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                first.Begin(path, readOnly: true);
            }
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            var record = (string[])key.GetValue(PathGuard.GetIdentity(path).Token);
            var currentRoot = Path.GetPathRoot(path);
            var remapped = new Dictionary<string, string> { [record[1]] = currentRoot };
            Assert.IsFalse(record[2].Contains(':'));
            Assert.AreEqual(new ImageSession.Candidate(path, PathGuard.GetIdentity(path)), ImageSession.Candidates(key, remapped).Single());
            Assert.AreEqual(0, ImageSession.Candidates(key, new Dictionary<string, string>()).Length);
            Assert.ThrowsExactly<IOException>(() => ImageSession.Candidates(key, new Dictionary<string, string>(), [record[1]]));
            File.Move(path, path + ".prior");
            File.WriteAllBytes(path, [4, 5, 6]);
            Assert.IsFalse(Open(path).Unconfirmed);
            Assert.AreEqual(0, ImageSession.Candidates(key, remapped).Length);
            Assert.ThrowsExactly<IOException>(() => ImageSession.Candidates(key, remapped, [currentRoot]));
            Assert.ThrowsExactly<IOException>(() => first.Begin(path, readOnly: true));
            CollectionAssert.AreEqual(new byte[] { 4, 5, 6 }, File.ReadAllBytes(path));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void MovedVsuxIsLocatedByIdentityAndItsRealLockIsChecked(bool replaceOldPath) {
            var source = VsuxRecoveryTest.CreatePendingImageAt(Folder, masked: false).Path;
            var original = PathGuard.GetIdentity(source);
            var hash = ScratchDisk.HashFile(source);
            var root = Path.GetPathRoot(source);
            if (new DriveInfo(root).DriveFormat is not ("NTFS" or "ReFS")) {
                Assert.Inconclusive("Requires a volume that supports file ID lookup.");
            }
            Open(source).Begin(source, readOnly: true);
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            var volume = ((string[])key.GetValue(original.Token))[1];
            var paths = new Dictionary<string, string> { [volume] = root };
            var renamed = Path.Join(Folder, "renamed archive.vsux");
            File.Move(source, renamed);
            if (replaceOldPath) { File.WriteAllBytes(source, [1, 2, 3]); }

            var records = ImageSession.Candidates(key, paths, [volume]);
            Assert.AreEqual(new ImageSession.Candidate(renamed, original), records.Single());
            Assert.AreEqual(records.Single(), ImageSession.Candidates(key, paths).Single());
            var error = Assert.ThrowsExactly<IOException>(() => SafeRemoval.CheckPreviousSessions(
                [source], _ => true, [], VsuxOperations.IsLockedForRemoval, records));
            StringAssert.Contains(error.Message, renamed);
            StringAssert.Contains(error.Message, "still unlocked");
            Assert.AreEqual(hash, ScratchDisk.HashFile(renamed));
            Assert.IsTrue(Open(renamed).Unconfirmed);
            if (replaceOldPath) { CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(source)); }
        }

        [TestMethod]
        public void MissingTrackedVsuxStopsOnlyItsOwnRemovalAndRejectsReplacementDuringInspection() {
            var source = Path.Join(Folder, "missing.vsux");
            File.WriteAllBytes(source, [1, 2, 3]);
            Open(source).Begin(source, readOnly: true);
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            var volume = ((string[])key.GetValue(PathGuard.GetIdentity(source).Token))[1];
            var paths = new Dictionary<string, string> { [volume] = Path.GetPathRoot(source) };
            var records = ImageSession.Candidates(key, paths, [volume]);
            File.Delete(source);
            Assert.AreEqual(0, ImageSession.Candidates(key, paths).Length);
            Assert.AreEqual(0, ImageSession.Candidates(key, new Dictionary<string, string>(), ["other"]).Length);
            var error = Assert.ThrowsExactly<IOException>(() => ImageSession.Candidates(key, paths, [volume]));
            StringAssert.Contains(error.Message, source);
            Assert.ThrowsExactly<FileNotFoundException>(() => SafeRemoval.CheckPreviousSessions([], _ => true, [], _ => true, records));
            File.WriteAllBytes(source, [4, 5, 6]);
            Assert.ThrowsExactly<IOException>(() => SafeRemoval.CheckPreviousSessions([], _ => true, [], _ => true, records));
        }

        [TestMethod]
        public void ChangedExtensionCannotReplaceOrClearAnUnlockedVsuxRecord() {
            var source = Path.Join(Folder, "archive.vsux");
            File.WriteAllBytes(source, [1, 2, 3]);
            var active = Open(source).Begin(source, readOnly: false);
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            var volume = ((string[])key.GetValue(PathGuard.GetIdentity(source).Token))[1];
            var paths = new Dictionary<string, string> { [volume] = Path.GetPathRoot(source) };
            var renamed = Path.ChangeExtension(source, ".vhdx");
            File.Move(source, renamed);
            Assert.ThrowsExactly<IOException>(() => ImageSession.Candidates(key, paths, [volume]));
            Assert.ThrowsExactly<IOException>(() => Open(renamed).Begin(renamed, readOnly: true));
            active.Complete(renamed);
            Assert.IsTrue(Open(renamed).Unconfirmed);
            File.Move(renamed, source);
            active.Complete(source);
            Assert.IsFalse(Open(source).Unconfirmed);
        }

        [TestMethod]
        public void TruncatedSessionOnTheSelectedVolumeRequiresManualReview() {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue("marker", new[] { "nonce", "recorded" });
            var volumes = new Dictionary<string, string> { ["recorded"] = Path.GetPathRoot(Folder) };
            Assert.AreEqual(0, ImageSession.Candidates(key, volumes).Length);
            Assert.AreEqual(0, ImageSession.Candidates(key, volumes, ["other"]).Length);
            Assert.ThrowsExactly<IOException>(() => ImageSession.Candidates(key, volumes, ["recorded"]));
        }

        [TestMethod]
        public void ASessionCannotRedirectInspectionOutsideItsVolume() {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            var volumes = new Dictionary<string, string> { ["recorded"] = Path.GetPathRoot(Folder) };
            foreach (var invalid in new[] { @"..\other.vsux", @"\\server\share\other.vsux", @"C:\other.vsux", "image:stream.vsux" }) {
                key.SetValue("marker", new[] { "nonce", "recorded", invalid });
                Assert.AreEqual(0, ImageSession.Candidates(key, volumes).Length);
                Assert.ThrowsExactly<IOException>(() => ImageSession.Candidates(key, volumes, [volumes["recorded"]]));
            }
        }

        [TestMethod]
        [DataRow(".vsux", true)]
        [DataRow(".vsux", false)]
        [DataRow(".vhdx", false)]
        public void InspectionDetectsPendingHeaderWithoutWritingOrUnlocking(string extension, bool masked) {
            var image = VsuxRecoveryTest.CreatePendingImageAt(Folder, masked).Path;
            if (extension == ".vhdx") {
                File.Move(image, Path.ChangeExtension(image, extension));
                image = Path.ChangeExtension(image, extension);
            }
            var before = ScratchDisk.HashFile(image);
            using (var pin = File.OpenHandle(image, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var status = MainForm.InspectDetachedImage(image);
                StringAssert.Contains(status, "pending");
                if (extension == ".vsux") {
                    Assert.AreEqual(masked, VsuxOperations.IsLockedForRemoval(image));
                    StringAssert.Contains(status, masked ? "is locked" : "is unlocked");
                }
            }
            Assert.AreEqual(before, ScratchDisk.HashFile(image));
        }

        [TestMethod]
        public void InspectionRejectsInvalidFootersAndHeaders() {
            foreach (var extension in new[] { ".vhd", ".vhdx" }) {
                var path = Path.Join(Folder, "bad" + extension);
                File.WriteAllBytes(path, new byte[4096]);
                Assert.ThrowsExactly<IOException>(() => MainForm.InspectDetachedImage(path));
            }
        }

        [TestMethod]
        [TestCategory("Quick")]
        public void VsuxLockRejectsAChangedDiskIdBeforeAuthenticationOrDetach() {
            var path = Path.Join(Folder, "archive.vsux");
            var fixture = VsuxRecoveryTest.CreateStructuralFixture();
            "vsuxlock"u8.CopyTo(fixture);
            File.WriteAllBytes(path, fixture);
            Assert.ThrowsExactly<IOException>(() => VsuxForm.LockImage(path, null, PathGuard.GetIdentity(path), null, Guid.NewGuid()));
            Assert.IsTrue(VsuxOperations.IsLockedForRemoval(path));
        }

        [STATestMethod]
        [TestCategory("Quick")]
        public void RemovalIdentitySurvivesElevationAndKeepsAll128Bits() {
            var id = new PathGuard.FileIdentity(ulong.MaxValue, 1, 0xFFFF0000FFFF0000);
            var diskId = Guid.NewGuid();
            using var dialog = new VsuxForm("Lock", @"X:\external images\archive.vsux", expectedIdentity: id, expectedDiskId: diskId);
            var arguments = dialog.CreateElevatedStartInfo().ArgumentList;
            var args = new Medo.Application.Args(arguments.ToArray(), 0, arguments.Count);
            Assert.AreEqual(id, PathGuard.FileIdentity.Parse(args.GetValue("FileIdentity", "")));
            Assert.AreEqual(diskId.ToString("D"), args.GetValue("ExpectedDiskId", ""));
            Assert.IsTrue(args.ContainsKey("VsuxLock"));
            Assert.AreEqual(1, args.GetValues("").Length);
            foreach (var token in new[] { null, "", new string('0', 48), new string('G', 48), id.Token + "1" }) {
                Assert.ThrowsExactly<ArgumentException>(() => PathGuard.FileIdentity.Parse(token));
            }
        }

        [STATestMethod]
        public void SafetyCommandsRemainAvailableWithNoImageSelected() {
            using var main = new MainForm();
            var menu = main.Controls.OfType<ToolStrip>().SelectMany(t => t.Items.OfType<ToolStripDropDownButton>())
                .Single(button => button.Name == "SafetyMenu");
            var commands = menu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
            Assert.AreEqual(5, commands.Length);
            Assert.IsTrue(commands.All(c => c.Enabled));
        }
    }
}
