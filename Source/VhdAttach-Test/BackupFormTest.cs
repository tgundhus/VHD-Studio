using System;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    public class BackupFormTest {
        [TestMethod]
        [DataRow(null, false)]
        [DataRow(@"E:\unsupported.iso", false)]
        [DataRow(@"E:\image.vsux", true)]
        public void InitialSelectionNeverStartsCopyOrReusesAnEarlierDestination(string source, bool supported) {
            VsuxCreationTest.RunSta(() => {
                using var form = new BackupForm(source);
                Assert.IsFalse(((Button)form.AcceptButton).Enabled);
                Control Find(string name) => form.Controls.Find(name, true).Single();
                Assert.AreEqual(supported ? source : "", Find("Original image").Text);
                Assert.AreEqual("", Find("Final backup").Text);
                Assert.AreEqual(supported, Find("OpenPartial").Enabled);
                Assert.AreEqual(supported, Find("BackupScope").Text.Contains(".vsux.json"));
            });
        }

        [TestMethod]
        [DataRow(@"E:\a.vhdx", @"F:\My backups\a.vhdx", false, @"F:\My backups\a.vhdx")]
        [DataRow(@"E:\a.VSUX", @"F:\a.backup.vsux.partial", true, @"F:\a.backup.vsux")]
        [DataRow(@"E:\a.avhdx", @"G:\a.partial.avhdx.PARTIAL", true, @"G:\a.partial.avhdx")]
        public void ResumeStripsOnlyTheTrailingPartialSuffix(string source, string selection, bool resume, string expected) {
            Assert.AreEqual(expected, BackupForm.FinalPath(source, selection, resume));
        }

        [TestMethod]
        [DataRow(@"E:\original.vhdx", false)]
        [DataRow(@"e:\ORIGINAL.vhdx.partial", true)]
        [DataRow(@"F:\copy.vhdx", true)]
        [DataRow(@"F:\copy.vhdx.partial.resume", true)]
        [DataRow(@"F:\copy.vhdx.partial", false)]
        [DataRow(@"F:\copy.vhd.partial", true)]
        public void RefusesOriginalOrWrongBackupType(string selection, bool resume) {
            Assert.ThrowsExactly<ArgumentException>(() => BackupForm.FinalPath(@"E:\original.vhdx", selection, resume));
        }

        [TestMethod]
        public void PhaseEstimateKeepsHoursBeyondOneDayAndOmitsUnavailableMetrics() {
            var progress = BackupForm.DescribeProgress(new("Checking saved data", 1024, 4096, 512, new TimeSpan(28, 3, 4)));
            StringAssert.Contains(progress, "Checking saved data");
            StringAssert.Contains(progress, "25%");
            StringAssert.Contains(progress, "/s");
            StringAssert.Contains(progress, "28:03:04 left in this step");
            var starting = BackupForm.DescribeProgress(new("Verifying", 0, 4096, 0, null));
            StringAssert.Contains(starting, "Verifying");
            Assert.IsFalse(starting.Contains("/s"));
            Assert.IsFalse(starting.Contains("left"));
        }
    }
}
