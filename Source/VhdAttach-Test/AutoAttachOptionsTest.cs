using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public class AutoAttachOptionsTest {
        [TestMethod]
        [DataRow(true, "ValidateAutoAttachSettingsV2")]
        [DataRow(false, "WriteAutoAttachSettingsV2")]
        public void OlderServiceCannotSilentlyDiscardIdentity(bool validateOnly, string command) {
            var entry = new FileWithOptions(ScratchDisk.NewPath(".iso")) {
                AutoAttachIdentity = new PathGuard.FileIdentity(1, 2, 3).Token, ConfirmIdentity = true,
            }.ToString();
            var calls = 0;
            var result = PipeClient.SendAutoAttachSettings([entry], validateOnly, (operation, data, _) => {
                calls++;
                Assert.AreEqual(command, operation);
                Assert.AreEqual(entry, data["AutoAttachList"]);
                return new PipeResponse(true, "Unknown command.", "OperationFailed");
            });
            Assert.AreEqual(1, calls);
            Assert.IsTrue(result.IsError);
            Assert.AreEqual("UnsupportedService", result.ErrorCode);
        }

        [TestMethod]
        public void IdentityMismatchFromServiceRetainsRecoveryInstructions() {
            var mismatch = new PipeResponse(true, "Check the drive and image, then use Confirm image in Options.", "ImageChanged");
            var result = PipeClient.SendAutoAttachSettings([], false, (_, _, _) => mismatch);
            Assert.AreSame(mismatch, result);
        }

        [TestMethod]
        public void MainWindowChangesOnlyReadOnlyInPlace() {
            var first = new FileWithOptions(ScratchDisk.NewPath());
            var middle = new FileWithOptions(ScratchDisk.NewPath()) {
                NoDriveLetter = true, MountFolder = Path.Combine(Path.GetTempPath(), "folder, with spaces"),
                AutoAttachIdentity = FileWithOptions.AutoAttachToken(new PathGuard.FileIdentity(1, 2, 3), Guid.NewGuid()),
            };
            var last = new FileWithOptions(ScratchDisk.NewPath());
            var list = new FileWithOptionsCollection([first, middle, last]);
            var initial = middle.ToString();
            list.SetReadOnly(middle.FileName.ToUpperInvariant(), true);
            Assert.AreEqual(3, list.Count);
            Assert.AreSame(first, list[0]);
            Assert.AreSame(last, list[2]);
            var expected = new FileWithOptions(initial) { ReadOnly = true };
            Assert.AreEqual(expected.ToString(), list[1].ToString());
            list.SetReadOnly(middle.FileName, false);
            Assert.AreEqual(initial, list[1].ToString());
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void LegacyOrReplacedImageNeedsConsentForExactlyTheDisplayedFile(bool legacy) {
            // A tiny file is enough to exercise volume/file identity. No provider, registry or service access.
            var path = ScratchDisk.NewPath(".iso");
            File.WriteAllText(path, "test");
            try {
                var saved = new FileWithOptions(path) {
                    NoDriveLetter = true, MountFolder = Path.Combine(Path.GetTempPath(), "mount"),
                    AutoAttachIdentity = legacy ? null : new PathGuard.FileIdentity(1, 2, 3).Token,
                };
                var before = saved.ToString();
                var row = new ListViewVhdItem(saved);
                Assert.IsTrue(row.CanConfirmIdentity);
                StringAssert.Contains(row.SubItems[1].Text, legacy ? "Confirm image" : "Image changed");
                var id = PathGuard.GetIdentity(path).Token;
                row.ConfirmImage(question => {
                    StringAssert.Contains(question, path);
                    StringAssert.Contains(question, id);
                    return false;
                });
                Assert.AreEqual(before, row.GetSettingFileName());
                row.IsReadOnly = true;
                var edited = new FileWithOptions(row.GetSettingFileName());
                Assert.IsFalse(edited.ConfirmIdentity);
                Assert.AreEqual(saved.AutoAttachIdentity, edited.AutoAttachIdentity);
                row.ConfirmImage(_ => true);
                Assert.IsFalse(row.CanConfirmIdentity);
                var pending = new FileWithOptions(row.GetSettingFileName());
                Assert.IsTrue(pending.ConfirmIdentity);
                Assert.AreEqual(id, pending.AutoAttachIdentity);
                Assert.IsTrue(pending.ReadOnly && pending.NoDriveLetter);
                Assert.AreEqual(saved.MountFolder, pending.MountFolder);
                Assert.AreEqual(before, saved.ToString(), "Closing Options without saving must leave the initial settings unchanged.");
            } finally { File.Delete(path); }
        }

        [TestMethod]
        public void SwappingAnImageDuringConfirmationLeavesEntryPaused() {
            var path = ScratchDisk.NewPath(".iso");
            var moved = ScratchDisk.NewPath(".iso");
            File.WriteAllText(path, "initial");
            try {
                var row = new ListViewVhdItem(new FileWithOptions(path));
                Assert.ThrowsExactly<IOException>(() => row.ConfirmImage(_ => {
                    File.Move(path, moved);
                    File.WriteAllText(path, "other");
                    return true;
                }));
                Assert.AreEqual(path, row.GetSettingFileName());
            } finally {
                File.Delete(path);
                File.Delete(moved);
            }
        }

        [TestMethod]
        public void NewEntryCapturesIdentityAndMissingImagesCannotBeConfirmed() {
            var path = ScratchDisk.NewPath(".iso");
            File.WriteAllText(path, "test");
            try {
                var list = new FileWithOptionsCollection([]);
                list.SetReadOnly(path, false);
                Assert.IsTrue(list[0].ReadOnly, "ISO auto-mount must be read-only even from the toolbar default action.");
                Assert.AreEqual(PathGuard.GetIdentity(path).Token, list[0].AutoAttachIdentity);
                var row = new ListViewVhdItem(list[0]);
                Assert.IsFalse(row.CanConfirmIdentity);
                Assert.AreEqual(list[0].ToString(), row.GetSettingFileName());
                var missing = new ListViewVhdItem(new FileWithOptions(ScratchDisk.NewPath(".iso")));
                Assert.IsFalse(missing.CanConfirmIdentity);
                missing.ConfirmImage(_ => throw new AssertFailedException("A missing image cannot be confirmed."));
            } finally { File.Delete(path); }
        }
    }
}
