using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using VhdAttachCommon;

namespace VhdAttachService {

    internal static class Service {

        private static Thread _thread;
        private static ManualResetEvent _cancelEvent;


        public static void Start() {
            if (_thread != null) { return; }

            ServiceActivity.Start();
            _cancelEvent = new ManualResetEvent(false);
            _thread = new Thread(Run);
            _thread.Name = "Service";
            _thread.IsBackground = true; //never keep the process (and its files) alive after the service stopped
            _thread.Start();
            Debug.WriteLine("Service thread started.");
        }

        public static void Stop(Action requestMoreTime = null) {
            Debug.WriteLine("Service thread stopping...");
            if (_thread == null) { return; }
            var idle = ServiceActivity.Current.StopAndWait(0);
            _cancelEvent.Set();
            while (!idle) {
                requestMoreTime?.Invoke();
                idle = ServiceActivity.Current.StopAndWait(2000);
            }
            // Only the idle pipe and final startup status reporting can remain now.
            try {
                PipeServer.Pipe.Close();
                NativeMethods.DeleteFile(PipeServer.Pipe.FullPipeName); //I have no idea why exactly this unblocks ConnectNamedPipe...
                if (!_thread.Join(5000)) { //Thread.Abort does not exist on .NET; the thread is a background thread and ends with the process
                    Debug.WriteLine("Service thread did not stop in time; process exit will end it.");
                }
                _thread = null;
            } catch { }
            Debug.WriteLine("Service thread stopped.");
        }

        private static void Run() {
            try {
                AuditLog.Succeeded("Service started", Environment.MachineName); //creates the protected log folder as early as possible
                var cancel = _cancelEvent;
                var startup = new Thread(() => RunAttachAutomatics(cancel)) { Name = "Auto-mount", IsBackground = true };
                startup.Start();

                try {
                    PipeServer.Start();
                    while (!_cancelEvent.WaitOne(0, false)) {
                        try {
                            var response = PipeServer.Receive(_cancelEvent);
                            if (response != null) {
                                PipeServer.Reply(response);
                            }
                        } catch (Exception ex) {
                            if (_cancelEvent.WaitOne(0, false)) { return; }
                            Debug.WriteLine(ex.Message);
                            PipeServer.Stop();
                            PipeServer.Start();
                            Thread.Sleep(50);
                        }
                    }
                } finally {
                    Debug.WriteLine("AppServiceThread.Run: Finally.");
                    PipeServer.Stop();
                    // Stop waits for all admitted disk work. Give a cancelled wait time
                    // to record its final status before the process exits as well.
                    if (cancel.WaitOne(0)) { startup.Join(); }
                }

            } catch (ThreadAbortException) {
                Debug.WriteLine("AppServiceThread.Run: Thread aborted.");
            }
        }

        /// <summary>
        /// Auto-attach runs once per boot. When the service is merely restarted (upgrade, manual restart),
        /// disks keep their state: attachments survive service restarts (permanent lifetime), and disks the
        /// user detached on purpose must not reappear.
        /// </summary>
        private static void RunAttachAutomatics(WaitHandle cancel) {
            try { RunStartup(cancel); }
            catch (Exception error) { AuditLog.Failed("Auto-attach startup", Environment.MachineName, error); }
        }

        private static void RunStartup(WaitHandle cancel) {
            var bootTime = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
            var lastRun = ServiceSettings.LastAutoAttachBoot;
            if ((lastRun != null) && (Math.Abs((bootTime - lastRun.Value).TotalMinutes) < 2)) {
                AuditLog.Succeeded("Auto-attach skipped", "already ran since boot " + bootTime.ToLocalTime().ToString("u", System.Globalization.CultureInfo.InvariantCulture));
                return;
            }
            ServiceSettings.LastAutoAttachBoot = bootTime;

            var settings = ServiceSettings.ReadAutoAttachSettings();
            if (settings.Error != null) {
                AuditLog.Failed("Auto-mount settings", Environment.MachineName, new System.IO.IOException(settings.Error));
            }
            var queue = new AutoAttachQueue(settings.Entries, Environment.TickCount64 + 1000);
            var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (queue.Take(Environment.TickCount64, out var request, out var delay)) {
                using var operation = cancel.WaitOne(delay) ? null : ServiceActivity.TryBeginStartup();
                if (operation == null) {
                    queue.Interrupt(request, results);
                    ServiceSettings.SaveAutoAttachResults(results);
                    return;
                }
                var file = request.File;
                string status;
                try {
                    AuditLog.Started("Auto-attach", file.ToString());
                    var outcome = request.Attempt(() => ServiceSettings.ReadAutoAttachSettings().Entries,
                        VirtualDiskImage.IsAttached, AttachHelper.IsStartupFolderMounted);
                    status = outcome.Status;
                    AuditLog.Succeeded(outcome.Attached ? "Auto-attach" : "Auto-attach skipped", file.FileName, status);
                } catch (Exception ex) {
                    bool retry = queue.Retry(request, Environment.TickCount64, ex);
                    status = (retry ? "Retrying · " : "Failed · ") + ex.Message;
                    Trace.TraceError("E: Cannot attach file \"" + file.FileName + "\". " + ex.Message);
                    AuditLog.Failed("Auto-attach", file.ToString(), ex);
                }
                results[file.FileName] = $"{status} · {DateTime.UtcNow:u}";
                ServiceSettings.SaveAutoAttachResults(results);
            }
        }



        private static class NativeMethods {

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern Boolean DeleteFile(String lpFileName);

        }

    }

}
