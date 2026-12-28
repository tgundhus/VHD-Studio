using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    [DoNotParallelize]
    public class MainFormRefreshTest {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [TestMethod]
        public void OnlyExplicitDeviceAbsenceAllowsAttachment() {
            Assert.IsNull(ImageInspection.ReadDevice(() => throw new IOException("Device absent.")));
            Assert.AreEqual(@"\\.\PhysicalDrive4", ImageInspection.ReadDevice(() => @"\\.\PhysicalDrive4"));
            Assert.ThrowsExactly<Win32Exception>(() => ImageInspection.ReadDevice(() => throw new Win32Exception(5)));
            Assert.ThrowsExactly<InvalidDataException>(() => ImageInspection.ReadDevice(() => ""));
        }

        [TestMethod]
        public void ExternalAttachmentChangesAndFailedQueriesRefreshDetailsAndActionsTogether() {
            VsuxCreationTest.RunSta(() => {
                using var form = new MainForm();
                var status = new ImageInspection(@"D:\test.vhdx");
                form.InspectImage = (_, _) => status;
                Select(form, status.FileName);
                Wait(form.RefreshTask);
                Assert.IsTrue(Command(form, "mnuAttach").Enabled);
                Assert.IsTrue(Command(form, "mnuProtectVsux").Enabled);
                var volume = new Volume(@"\\?\Volume{synthetic}\");
                status = new ImageInspection(status.FileName) { Device = @"\\.\PhysicalDrive42", Volumes = [(volume, @"M:\")] };
                Tick(form);
                Wait(form.RefreshTask);
                Assert.IsTrue(Command(form, "mnuDetach").Enabled);
                Assert.IsTrue(Command(form, "mnuDiskManager").Enabled);
                Assert.IsFalse(Command(form, "mnuAttach").Enabled);
                Assert.IsTrue(Rows(form).Contains(status.Device));
                Assert.AreEqual(@"M:\", Command(form, "mnuDrive").Text);
                status = new ImageInspection(status.FileName) { Device = status.Device, Volumes = [(volume, @"N:\")] };
                Tick(form);
                Wait(form.RefreshTask);
                Assert.AreEqual(@"N:\", Command(form, "mnuDrive").Text);
                Assert.IsTrue(Rows(form).Contains(@"N:\"));
                Assert.IsFalse(Rows(form).Contains(@"M:\"));
                status = new ImageInspection(status.FileName) { Error = new Win32Exception(5) };
                Tick(form);
                Wait(form.RefreshTask);
                Assert.IsTrue(Rows(form).Any(text => text.Contains("Attachment unknown")));
                Assert.IsFalse(Rows(form).Contains(@"\\.\PhysicalDrive42"));
                foreach (var name in new[] { "mnuAttach", "mnuDetach", "mnuMaintenance", "mnuProtectVsux", "mnuDrive", "mnuAutomount", "mnuDiskManager" }) {
                    Assert.IsFalse(Command(form, name).Enabled, name);
                }
                Assert.IsTrue(Command(form, "mnuRefresh").Enabled);
                status = new ImageInspection(status.FileName);
                Tick(form);
                Wait(form.RefreshTask);
                Assert.IsTrue(Command(form, "mnuAttach").Enabled);
                Assert.IsTrue(Rows(form).Contains("Detached"));
            });
        }

        [TestMethod]
        public void CommandLineSkipsUnavailableImagesBeforeAddingToRecentFiles() {
            var previous = Medo.Configuration.RecentFiles.NoRegistryWrites;
            try {
                Medo.Configuration.RecentFiles.NoRegistryWrites = true;
                VsuxCreationTest.RunSta(() => {
                    using var form = new MainForm();
                    var unavailable = $@"D:\{Guid.NewGuid()}.vhdx";
                    var accessible = @"D:\accessible.vhdx";
                    var failure = new Win32Exception(5);
                    form.InspectImage = (path, _) => path == unavailable
                        ? new ImageInspection(path) { Error = failure }
                        : new ImageInspection(path) { StartupProblem = "Auto-mount settings unavailable." };
                    Exception reported = null;
                    string launched = null;
                    var selection = form.OpenCommandLineImagesAsync([unavailable, accessible, @"D:\next.vhdx"],
                        (_, error) => reported = error, path => { launched = path; return Task.CompletedTask; });
                    Wait(selection);
                    Assert.AreSame(failure, reported);
                    Assert.AreEqual(@"D:\next.vhdx", launched);
                    var recent = (Medo.Configuration.RecentFiles)typeof(MainForm).GetField("Recent", Private).GetValue(form);
                    Assert.AreEqual(accessible, recent.Items.First().FileName);
                    Assert.IsFalse(recent.Items.Any(item => item.FileName == unavailable));
                    Assert.IsTrue(Command(form, "mnuAttach").Enabled);
                    Assert.IsFalse(Command(form, "mnuAutomount").Enabled);
                });
            } finally { Medo.Configuration.RecentFiles.NoRegistryWrites = previous; }
        }

        [TestMethod]
        public void SwitchingImagesDuringStartupStillOpensRemainingFilesInOrder() {
            VsuxCreationTest.RunSta(() => {
                using var form = new MainForm();
                using var release = new ManualResetEventSlim();
                const string first = @"D:\first.vhdx";
                form.InspectImage = (path, _) => {
                    if (path == first && !release.Wait(TimeSpan.FromSeconds(5))) { throw new TimeoutException(); }
                    return new ImageInspection(path);
                };
                var launched = new System.Collections.Generic.List<string>();
                var startup = form.OpenCommandLineImagesAsync([first, @"D:\next.vhdx", @"D:\last.vhdx"],
                    (_, error) => Assert.Fail(error.Message), path => { launched.Add(path); return Task.CompletedTask; });
                try { Select(form, @"D:\chosen.vhdx"); }
                finally { release.Set(); }
                Wait(startup);
                Wait(form.RefreshTask);
                CollectionAssert.AreEqual(new[] { @"D:\next.vhdx", @"D:\last.vhdx" }, launched);
                Assert.IsTrue(Rows(form).Contains("chosen.vhdx"));
            });
        }

        [TestMethod]
        public void MissingVolumesNeverRecommendPartitioningOrSendOpticalMediaToDiskManager() {
            VsuxCreationTest.RunSta(() => {
                using var form = new MainForm();
                var image = new ImageInspection(@"D:\image.vhdx") { Device = @"\\.\PhysicalDrive2" };
                form.InspectImage = (_, _) => image;
                Select(form, image.FileName);
                Wait(form.RefreshTask);
                Assert.IsFalse(Rows(form).Any(row => row.Contains("create a partition")));
                Assert.IsTrue(Command(form, "mnuDiskManager").Enabled);
                image = new ImageInspection(@"D:\image.iso") { IsIso = true, Device = @"\\.\CDROM1" };
                Select(form, image.FileName);
                Wait(form.RefreshTask);
                Assert.IsFalse(Rows(form).Any(row => row.Contains("Disk Manager")));
                Assert.IsFalse(Command(form, "mnuDiskManager").Enabled);
            });
        }

        [TestMethod]
        public void SlowShareCannotBlockTheUiStackPollsOrReplaceANewerSelection() {
            VsuxCreationTest.RunSta(() => {
                using var form = new MainForm();
                using var release = new ManualResetEventSlim();
                var ui = Environment.CurrentManagedThreadId;
                var calls = 0;
                form.InspectImage = (path, _) => {
                    Interlocked.Increment(ref calls);
                    if (path.StartsWith(@"\\")) {
                        if (Environment.CurrentManagedThreadId == ui || !release.Wait(TimeSpan.FromSeconds(5))) {
                            throw new InvalidOperationException("The UI could not advance.");
                        }
                        return new ImageInspection(path) { Device = @"\\.\PhysicalDrive1" };
                    }
                    return new ImageInspection(path);
                };
                var manager = Command(form, "mnuDiskManager");
                Assert.IsTrue(manager.Enabled);
                var path = @"\\offline\share\slow.vhdx";
                typeof(MainForm).GetMethod("BeginOpen", Private).Invoke(form, [path]);
                Assert.IsFalse(manager.Enabled);
                Select(form, path);
                var slow = form.RefreshTask;
                try {
                    Assert.IsFalse(slow.IsCompleted);
                    Assert.IsFalse(manager.Enabled);
                    Tick(form);
                    Assert.AreSame(slow, form.RefreshTask);
                    Select(form, @"D:\local.vhdx");
                    Wait(form.RefreshTask);
                } finally { release.Set(); }
                Wait(slow);
                Assert.AreEqual(2, calls);
                Assert.IsTrue(Rows(form).Contains("local.vhdx"));
                Assert.IsTrue(Command(form, "mnuAttach").Enabled);
                Assert.IsFalse(Command(form, "mnuDetach").Enabled);
                Assert.IsFalse(manager.Enabled);
                Select(form, null);
                Assert.IsTrue(manager.Enabled);
            });
        }

        private static ToolStripItem Command(MainForm form, string name) =>
            (ToolStripItem)typeof(MainForm).GetField(name, Private).GetValue(form);
        private static string[] Rows(MainForm form) =>
            ((ListView)typeof(MainForm).GetField("list", Private).GetValue(form))
                .Items.Cast<ListViewItem>().Select(item => item.SubItems[1].Text).ToArray();
        private static void Select(MainForm form, string path) {
            typeof(MainForm).GetField("VhdFileName", Private).SetValue(form, path);
            typeof(MainForm).GetMethod("UpdateData", Private).Invoke(form, [path]);
        }
        private static void Tick(MainForm form) =>
            typeof(MainForm).GetMethod("tmrUpdateMenu_Tick", Private).Invoke(form, [null, EventArgs.Empty]);

        // These tests instantiate a form on an STA thread without showing it or running
        // Application.Run. Pump its posted continuations without depending on fixed delays.
        internal static void Wait(Task refresh) {
            var elapsed = Stopwatch.StartNew();
            while (!refresh.IsCompleted) {
                Application.DoEvents();
                if (elapsed.Elapsed > TimeSpan.FromSeconds(5)) { Assert.Fail("Image inspection timed out."); }
                Thread.Yield();
            }
            refresh.GetAwaiter().GetResult();
        }
    }
}
