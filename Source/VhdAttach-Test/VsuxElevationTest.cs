using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace VhdAttachTest {
    [TestClass]
    public class VsuxElevationTest {
        [STATestMethod]
        public void VerifiedContinuationIsDistinctFromResumingAPartial() {
            const string source = @"F:\Disk images\archive.vsux";
            const string destination = @"D:\Working copies\archive.vhdx";
            using var form = new VhdAttach.VsuxForm("Recover", source, destination: destination, continueVerified: true);
            var start = form.CreateElevatedStartInfo();
            var args = new Medo.Application.Args(start.ArgumentList.ToArray(), 0, start.ArgumentList.Count);
            Assert.IsTrue(args.ContainsKey("VsuxRecover") && args.ContainsKey("ContinueVerified"));
            Assert.IsFalse(args.ContainsKey("ResumeCopy"));
            CollectionAssert.AreEqual(new[] { source, destination }, args.GetValues(""));
            Assert.ThrowsExactly<System.ArgumentException>(() => new VhdAttach.VsuxForm("Attach", source, continueVerified: true).Dispose());
            Assert.ThrowsExactly<System.ArgumentException>(() => new VhdAttach.VsuxForm("Recover", source, resumeCopy: true, continueVerified: true).Dispose());
        }

        [STATestMethod]
        public void ResumeIsExplicitAndLimitedToRecoveryAcrossElevation() {
            const string source = @"F:\Disk images\archive.vsux";
            const string destination = @"D:\Working copies\archive.vhdx";
            using var form = new VhdAttach.VsuxForm("Recover", source, destination: destination, resumeCopy: true);
            var start = form.CreateElevatedStartInfo();
            var args = new Medo.Application.Args(start.ArgumentList.ToArray(), 0, start.ArgumentList.Count);
            Assert.IsTrue(args.ContainsKey("VsuxRecover") && args.ContainsKey("ResumeCopy"));
            CollectionAssert.AreEqual(new[] { source, destination }, args.GetValues(""));
            Assert.ThrowsExactly<System.ArgumentException>(() => new VhdAttach.VsuxForm("Attach", source, resumeCopy: true).Dispose());
        }

        [STATestMethod]
        [DataRow(@"C:\")]
        [DataRow(@"D:\Recovery snapshots\")]
        public void ReplayLog_PreservesAbsoluteBackupFolderAcrossElevation(string backupFolder) {
            const string source = @"F:\Disk images\archive.vhdx";
            using var form = new VhdAttach.VsuxForm("ReplayLog", source, destination: backupFolder);
            var start = form.CreateElevatedStartInfo();

            Assert.IsTrue(start.UseShellExecute);
            Assert.AreEqual("runas", start.Verb);
            Assert.AreEqual(string.Empty, start.Arguments);
            var args = new Medo.Application.Args(start.ArgumentList.ToArray(), 0, start.ArgumentList.Count);
            Assert.IsTrue(args.ContainsKey("VsuxReplayLog"));
            var paths = args.GetValues("");
            CollectionAssert.AreEqual(new[] { source, backupFolder }, paths);
            Assert.IsTrue(Path.IsPathFullyQualified(paths[1]));
        }

        [STATestMethod]
        public void Attach_PreservesReadOnlySwitch() {
            const string source = @"F:\Disk images\archive.vsux";
            using var form = new VhdAttach.VsuxForm("Attach", source, readOnly: true);
            var start = form.CreateElevatedStartInfo();
            var args = new Medo.Application.Args(start.ArgumentList.ToArray(), 0, start.ArgumentList.Count);
            Assert.IsTrue(args.ContainsKey("VsuxAttach"));
            Assert.IsTrue(args.ContainsKey("readonly"));
            CollectionAssert.AreEqual(new[] { source }, args.GetValues(""));
        }

        [STATestMethod]
        [DataRow("Create", @"F:\Disk images\new.vsux")]
        [DataRow("CreateDisk", @"F:\Disk images\new.vhdx")]
        public void Create_PreservesSizeAndPartitionSwitches(string operation, string path) {
            using var form = new VhdAttach.VsuxForm(operation, path, sizeInBytes: 67108864, fixedSize: true, createSinglePartition: true);
            var start = form.CreateElevatedStartInfo();
            var args = new Medo.Application.Args(start.ArgumentList.ToArray(), 0, start.ArgumentList.Count);
            Assert.IsTrue(args.ContainsKey("Vsux" + operation));
            CollectionAssert.AreEqual(new[] { path }, args.GetValues(""));
            Assert.AreEqual("67108864", args.GetValue("size"));
            Assert.IsTrue(args.ContainsKey("fixed"));
            Assert.IsTrue(args.ContainsKey("singlepartition"));
        }
    }
}
