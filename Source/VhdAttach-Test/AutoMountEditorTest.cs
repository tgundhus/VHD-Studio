using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class AutoMountEditorTest {
        [TestMethod]
        public void EditingMountAndRetryKeepsIdentityAndDoesNotChangeSavedList() {
            var saved = new FileWithOptions(Path.Combine(AppContext.BaseDirectory, "absent.vhdx")) { AutoAttachIdentity = "original" };
            var before = saved.ToString();
            var item = new ListViewVhdItem(saved, lastStartup: "Skipped · image changed");
            const string folder = @"D:\Media, work\Mount";
            item.EditMount(StartupMountTarget.Folder, folder, 30, readOnly: true);
            var edited = new FileWithOptions(item.GetSettingFileName());
            Assert.AreEqual("original", edited.AutoAttachIdentity);
            Assert.IsFalse(edited.ConfirmIdentity);
            Assert.AreEqual(folder, edited.MountFolder);
            Assert.AreEqual(30, edited.RetryDelaySeconds);
            Assert.IsTrue(edited.ReadOnly);
            Assert.AreEqual("Skipped · image changed", item.LastStartup);
            item.EditMount(StartupMountTarget.NoDriveLetter, folder, 0, readOnly: true);
            Assert.IsNull(item.MountFolder);
            Assert.IsTrue(new FileWithOptions(item.GetSettingFileName()).NoDriveLetter);
            Assert.AreEqual(before, saved.ToString());
            item.EditMount(StartupMountTarget.DriveLetter, folder, 0, readOnly: false);
            Assert.AreEqual(before, item.GetSettingFileName());
        }

        [TestMethod]
        public void InvalidEditsLeaveAllOptionsIntact() {
            var saved = new FileWithOptions(@"\\server\share\disk.vhdx");
            var item = new ListViewVhdItem(saved);
            foreach (var path in new[] { "", @"relative\dir", @"\\other\share", @"E:relative" }) {
                Assert.ThrowsExactly<ArgumentException>(() => item.EditMount(StartupMountTarget.Folder, path, 5, true));
            }
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => item.EditMount(StartupMountTarget.NoDriveLetter, null, 301, true));
            Assert.AreEqual(saved.ToString(), item.GetSettingFileName());
        }

        [TestMethod]
        public void IsoEditorShowsHistoricalFailureAndCannotGrantWrites() {
            VsuxCreationTest.RunSta(() => {
                var item = new ListViewVhdItem(new FileWithOptions(@"\\server\share\image.iso") { RetryDelaySeconds = 45 },
                    lastStartup: "Failed · network unavailable");
                item.EditMount(StartupMountTarget.NoDriveLetter, null, 45, readOnly: false);
                using var dialog = new AutoMountEditorForm(item);
                var fields = dialog.Controls.OfType<TableLayoutPanel>().Single().Controls;
                Assert.IsTrue(new FileWithOptions(item.GetSettingFileName()).ReadOnly);
                Assert.IsFalse(fields.OfType<CheckBox>().Single().Enabled);
                Assert.AreEqual(45m, fields.OfType<NumericUpDown>().Single().Value);
                Assert.AreEqual(item.LastStartup, fields.OfType<TextBox>().Single(box => box.Multiline).Text);
                Assert.AreEqual(Ui.IsElevated, ((Button)dialog.AcceptButton).Enabled);
            });
        }

        [TestMethod]
        [DataRow(true, "ValidateAutoAttachSettingsV3")]
        [DataRow(false, "WriteAutoAttachSettingsV3")]
        public void AServiceWithoutDelaySupportCannotSilentlyDropTheSetting(bool validateOnly, string expected) {
            var entry = new FileWithOptions(@"\\server\share\work.vhdx") { RetryDelaySeconds = 30 }.ToString();
            var calls = 0;
            var reply = PipeClient.SendAutoAttachSettings([entry], validateOnly, (operation, data, _) => {
                calls++;
                Assert.AreEqual(expected, operation);
                Assert.AreEqual(entry, data["AutoAttachList"]);
                return new PipeResponse(true, "Unknown command.", "OperationFailed");
            });
            Assert.AreEqual(1, calls);
            Assert.AreEqual("UnsupportedService", reply.ErrorCode);
        }
    }
}
