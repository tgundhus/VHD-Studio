using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {
    internal static class App {

        // Setup checks this shared marker before replacing application files.
        internal static Mutex ProtectSetup() {
            var mutexSecurity = new MutexSecurity();
            mutexSecurity.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Allow));
            return MutexAcl.Create(false, @"Global\VhdStudio", out _, mutexSecurity);
        }

        [STAThread]
        static void Main() {
            using (var setupMutex = ProtectSetup()) {
                System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.SystemAware);
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

                Medo.Application.UnhandledCatch.ThreadException += new EventHandler<ThreadExceptionEventArgs>(UnhandledCatch_ThreadException);
                Medo.Application.UnhandledCatch.Attach();

                if (!((Environment.OSVersion.Version.Build < 7000) || (App.IsRunningOnMono))) {
                    var directory = new FileInfo(Assembly.GetExecutingAssembly().Location).Directory.FullName;
                    NativeMethods.SetCurrentProcessExplicitAppUserModelID(GetAppUserModelId(directory));
                } else {
                    Medo.MessageBox.ShowError(null, "This program requires Windows 7 or later.");
                    System.Environment.Exit(1);
                }

                Medo.Windows.Forms.TaskbarProgress.DoNotThrowNotImplementedException = true;

                var args = Medo.Application.Args.Current;
                if (args.ContainsKey(StrictSafetyForm.Switch.TrimStart('/'))) {
                    Environment.ExitCode = StrictSafetyForm.RunHelper(Environment.GetCommandLineArgs());
                    return;
                }
                if (args.ContainsKey("ConfigureExplorer")) {
                    Environment.ExitCode = ExplorerSettings.RunHelper(Environment.GetCommandLineArgs());
                    return;
                }
                if (TryRunVsuxOperation()) { return; }
                if (args.ContainsKey("Options")) {
                    using var options = new SettingsForm { StartPosition = FormStartPosition.CenterScreen };
                    options.ShowDialog();
                    return;
                }
                if (args.ContainsKey("WslCleanup")) {
                    Environment.ExitCode = WslCleanupForm.RunHelper(Environment.GetCommandLineArgs());
                    return;
                }
                if (args.ContainsKey("Temporary")) {
                    var paths = args.GetValues("");
                    if (!Ui.IsElevated || paths.Length > 1) {
                        Medo.MessageBox.ShowError(null, "Open Tools → Temporary writable disk in VHD Studio to request administrator approval.");
                        Environment.ExitCode = 1;
                        return;
                    }
                    using var temporary = new TemporaryDiskForm(paths.Length == 0 ? null : paths[0].TrimEnd('"'));
                    temporary.ShowDialog();
                    return;
                }

                var explorer = args.ContainsKey("Explorer")
                    ? ExplorerSettings.ResolveLaunch(Environment.GetCommandLineArgs(), ServiceSettings.DefaultVhdAction, ServiceSettings.DefaultIsoAction)
                    : ExplorerDefaultAction.Open;


                if (Medo.Application.Args.Current.ContainsKey("DiskManager")) {
                    var diskNumber = Medo.Application.Args.Current.GetValue("Disk", -1);
                    Application.Run(new Storage.DiskManagerForm(diskNumber >= 0 ? diskNumber : null, args.GetValue("DiskImage")) { StartPosition = FormStartPosition.CenterScreen });
                    return;
                }

                if (args.ContainsKey("Maintain") || explorer == ExplorerDefaultAction.Maintain) {
                    var maintainFiles = Medo.Application.Args.Current.GetValues("");
                    if (maintainFiles.Length == 0) { System.Environment.Exit(1); }
                    if (VhdStudio.Vsux.VsuxOperations.IsVsuxPath(maintainFiles[0].TrimEnd('\"'))) {
                        using (var form = new VsuxToolsForm(maintainFiles[0].TrimEnd('\"')) { StartPosition = FormStartPosition.CenterScreen }) {
                            Application.Run(form);
                            if (form.ResultFileName != null) {
                                Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, VhdAttachCommon.Branding.ApplicationExe), Ui.Quote(form.ResultFileName)) { UseShellExecute = true });
                            }
                        }
                        return;
                    }
                    using (var form = new MaintenanceForm(maintainFiles[0].TrimEnd('\"'), Medo.Application.Args.Current.GetValue("Task", null)) { StartPosition = FormStartPosition.CenterScreen }) {
                        Application.Run(form);
                        if (form.ProtectedFileName != null) {
                            Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, VhdAttachCommon.Branding.ApplicationExe), Ui.Quote(form.ProtectedFileName)) { UseShellExecute = true });
                        }
                    }
                    return;
                }

                bool doAttach = args.ContainsKey("Attach") || explorer is ExplorerDefaultAction.Attach or ExplorerDefaultAction.AttachReadOnly;
                bool doDetach = Medo.Application.Args.Current.ContainsKey("Detach") && (!doAttach);
                bool doDetachDrive = Medo.Application.Args.Current.ContainsKey("DetachDrive") && (!doAttach) && (!doDetach);
                bool doChangeLetter = Medo.Application.Args.Current.ContainsKey("ChangeLetter") && (!doAttach) && (!doDetach) && (!doDetachDrive);

                bool doAnything = doAttach || doDetach || doDetachDrive || doChangeLetter;

                if (doAnything) {

                    string[] argfiles = Medo.Application.Args.Current.GetValues("");

                    if (doChangeLetter) {
                        CommandLineAddon cla = new CommandLineAddon();
                        int res = cla.ChangeDriveLetter(argfiles);
                        System.Environment.Exit(res);
                        return;
                    }

                    var files = new List<FileInfo>();
                    foreach (var iFile in argfiles) {
                        files.Add(new FileInfo(iFile.TrimEnd(new char[] { '\"' })));
                    }

                    if (files.Count == 0) {
                        System.Environment.Exit(1);
                        return;
                    }

                    Form appForm = null;
                    if (doAttach) {
                        appForm = new AttachForm(files, args.ContainsKey("readonly") || explorer == ExplorerDefaultAction.AttachReadOnly, false);
                    } else if (doDetach) {
                        appForm = new DetachForm(files);
                    } else if (doDetachDrive) {
                        appForm = new DetachDriveForm(files);
                    }

                    if (appForm != null) {
                        Medo.Windows.Forms.TaskbarProgress.DefaultOwner = appForm;
                        Application.Run(appForm);
                        System.Environment.Exit(System.Environment.ExitCode);
                    } else {
                        System.Environment.Exit(1);
                    }

                } else { //open localy

                    Application.Run(new MainForm());

                }
            }
        }

        // Preserve existing taskbar groups and keep long paths distinct within the shell's ID limit.
        internal static string GetAppUserModelId(string directory) => directory.Length <= 127
            ? directory
            : "VhdStudio." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)));

        private static bool TryRunVsuxOperation() {
            string operation = null;
            foreach (var name in new[] { "Attach", "Lock", "Protect", "Create", "CreateDisk", "Portable", "Convert", "Backup", "Recover", "ReplayLog" }) {
                if (!Medo.Application.Args.Current.ContainsKey("Vsux" + name)) { continue; }
                if (operation != null) {
                    Medo.MessageBox.ShowError(null, "Specify only one VSUX operation.");
                    Environment.ExitCode = 1;
                    return true;
                }
                operation = name;
            }
            if (operation == null) { return false; }
            var files = Medo.Application.Args.Current.GetValues("");
            var hasDestination = operation == "Protect" || operation == "Convert" || operation == "Backup" || operation == "Recover" || operation == "ReplayLog";
            if (files.Length != (hasDestination ? 2 : 1)) {
                Medo.MessageBox.ShowError(null, "Specify the source file and, for protection, conversion, export or recovery, a new destination path.");
                Environment.ExitCode = 1;
                return true;
            }
            long sizeInBytes = 0;
            if ((operation == "Create" || operation == "CreateDisk") && (!long.TryParse(Medo.Application.Args.Current.GetValue("size", ""), NumberStyles.None, CultureInfo.InvariantCulture, out sizeInBytes)
                || sizeInBytes < 8L * 1024 * 1024 || sizeInBytes % 4096 != 0)) {
                Medo.MessageBox.ShowError(null, "Specify a disk size in bytes, at least 8 MiB and aligned to 4096 bytes.");
                Environment.ExitCode = 1;
                return true;
            }
            PathGuard.FileIdentity? expected = null;
            if (Medo.Application.Args.Current.ContainsKey("FileIdentity")) {
                try {
                    if (operation != "Lock") { throw new ArgumentException("Invalid removal operation."); }
                    expected = PathGuard.FileIdentity.Parse(Medo.Application.Args.Current.GetValue("FileIdentity", ""));
                } catch (ArgumentException ex) {
                    Medo.MessageBox.ShowError(null, ex.Message);
                    Environment.ExitCode = 1;
                    return true;
                }
            }
            Guid? expectedDiskId = null;
            if (Medo.Application.Args.Current.ContainsKey("ExpectedDiskId")) {
                if (!expected.HasValue || !Guid.TryParseExact(Medo.Application.Args.Current.GetValue("ExpectedDiskId", ""), "D", out var id) || id == Guid.Empty) {
                    Medo.MessageBox.ShowError(null, "Invalid disk identity for VSUX removal.");
                    Environment.ExitCode = 1;
                    return true;
                }
                expectedDiskId = id;
            }
            var resumeCopy = Medo.Application.Args.Current.ContainsKey("ResumeCopy");
            var continueVerified = Medo.Application.Args.Current.ContainsKey("ContinueVerified");
            if ((resumeCopy || continueVerified) && (operation != "Recover" || (resumeCopy && continueVerified))) {
                Medo.MessageBox.ShowError(null, "Select just one resume mode for copy recovery.");
                Environment.ExitCode = 1;
                return true;
            }
            var result = VsuxForm.RunOperation(null, operation, files[0].TrimEnd('\"'),
                Medo.Application.Args.Current.ContainsKey("readonly"), hasDestination ? files[1].TrimEnd('\"') : null,
                sizeInBytes, Medo.Application.Args.Current.ContainsKey("fixed"), Medo.Application.Args.Current.ContainsKey("singlepartition"), expected, resumeCopy, continueVerified, expectedDiskId);
            Environment.ExitCode = result == DialogResult.OK ? 0 : result == DialogResult.Cancel ? 2 : result == DialogResult.Retry ? 3 : 1;
            return true;
        }



        private static void UnhandledCatch_ThreadException(object sender, ThreadExceptionEventArgs e) {
#if !DEBUG
            Feedback.ShowUnhandledException(null, e.Exception);
#else
            throw e.Exception;
#endif
        }


        private static class NativeMethods {

            [DllImport("Shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern UInt32 SetCurrentProcessExplicitAppUserModelID(String AppID);

        }

        private static bool IsRunningOnMono {
            get {
                return (Type.GetType("Mono.Runtime") != null);
            }
        }

    }
}
