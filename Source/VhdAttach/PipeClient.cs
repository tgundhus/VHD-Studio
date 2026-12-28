using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Text.Json;

namespace VhdAttach {
    internal static class PipeClient {

        /// <summary>Read-only handshake used before automation sends any mutation to the service.</summary>
        public static PipeResponse AutomationCapabilities() => Send("AutomationCapabilities", new Dictionary<string, string>());

        /// <summary>Creates a new VHDX as the caller, then optionally prepares only that new disk as GPT/NTFS.</summary>
        public static PipeResponse CreateImage(string path, long sizeBytes, bool fixedSize = false, bool createSinglePartition = true) {
            var data = new Dictionary<string, string>();
            data.Add("Path", PathHelper.ToServicePath(path));
            data.Add("SizeBytes", sizeBytes.ToString(CultureInfo.InvariantCulture));
            data.Add("FixedSize", fixedSize.ToString(CultureInfo.InvariantCulture));
            data.Add("CreateSinglePartition", createSinglePartition.ToString(CultureInfo.InvariantCulture));
            return Send("CreateImage", data, 300000);
        }

        /// <param name="avoidLetters">Letters the user uses for network or subst drives, which the service can't see.</param>
        public static PipeResponse Attach(string path, bool mountReadOnly, bool initializeDisk, bool noDriveLetter = false, string mountFolder = null, string avoidLetters = null, bool refuseLogReplay = false, System.Guid? expectedImageId = null) {
            var data = new Dictionary<string, string>();
            data.Add("Path", PathHelper.ToServicePath(path));
            data.Add("MountReadOnly", mountReadOnly.ToString(CultureInfo.InvariantCulture));
            data.Add("InitializeDisk", initializeDisk.ToString(CultureInfo.InvariantCulture));
            data.Add("NoDriveLetter", noDriveLetter.ToString(CultureInfo.InvariantCulture));
            data.Add("MountFolder", mountFolder ?? "");
            data.Add("AvoidLetters", avoidLetters ?? "");
            data.Add("RefuseLogReplay", refuseLogReplay.ToString(CultureInfo.InvariantCulture));
            data.Add("ExpectedImageId", expectedImageId?.ToString("D") ?? "");
            return Send("Attach", data, 30000); //log replay and mount folders can take a while
        }

        /// <param name="force">Detach even if files on the disk are open (unsaved data in them is lost).</param>
        public static PipeResponse Detach(string path, bool force = false, System.Guid? expectedImageId = null) {
            var data = new Dictionary<string, string>();
            data.Add("Path", PathHelper.ToServicePath(path));
            data.Add("Force", force.ToString(CultureInfo.InvariantCulture));
            data.Add("ExpectedImageId", expectedImageId?.ToString("D") ?? "");
            return Send(force ? "Detach" : "VerifiedDetach", data, 60000);
        }

        public static PipeResponse DetachDrive(string path, bool force = false) {
            var data = new Dictionary<string, string>();
            data.Add("Path", path);
            data.Add("Force", force.ToString(CultureInfo.InvariantCulture));
            return Send(force ? "DetachDrive" : "VerifiedDetachDrive", data, 60000);
        }

        // A previous service must reject the new request instead of silently ignoring the checks.
        public static PipeResponse SafeDetach(string path, VhdAttachCommon.PathGuard.FileIdentity identity) =>
            SafeDetach(path, identity, null);

        internal static PipeResponse SafeDetach(string path, VhdAttachCommon.PathGuard.FileIdentity identity, System.Guid? expectedImageId) =>
            Send("SafeDetach", new Dictionary<string, string> {
                ["Path"] = PathHelper.ToServicePath(path), ["FileIdentity"] = identity.Token,
                ["ExpectedImageId"] = expectedImageId?.ToString("D") ?? "",
            }, 60000);

        public static PipeResponse WriteExplorerSettings(ExplorerSettings changes) {
            var data = new Dictionary<string, string>();
            if (changes.Repair) { return Send("RepairExplorer", data); }
            if (changes.Vhd != null) { data.Add("Vhd", JsonSerializer.Serialize(changes.Vhd)); }
            if (changes.Iso != null) { data.Add("Iso", JsonSerializer.Serialize(changes.Iso)); }
            return Send("WriteExplorerSettings", data);
        }

        public static PipeResponse ValidateAutoAttachSettings(string[] files) =>
            SendAutoAttachSettings(files, validateOnly: true, Send);

        public static PipeResponse WriteAutoAttachSettings(string[] files) =>
            SendAutoAttachSettings(files, validateOnly: false, Send);

        internal static PipeResponse SendAutoAttachSettings(string[] files, bool validateOnly,
            System.Func<string, Dictionary<string, string>, int, PipeResponse> send) {
            // Older services silently discard unknown options. Never downgrade a request with a custom retry delay.
            var customDelay = System.Array.Exists(files, line => new VhdAttachCommon.FileWithOptions(line).RetryDelaySeconds > 0);
            var operation = (validateOnly ? "ValidateAutoAttachSettings" : "WriteAutoAttachSettings") + (customDelay ? "V3" : "V2");
            var response = send(operation, new Dictionary<string, string> {
                ["AutoAttachList"] = string.Join("|", files),
                ["AutoAttachRetrySettings"] = "True", // Distinguish an explicit return to automatic from a legacy edit.
            }, 30000);
            if (response.IsError && (response.Message == "Unknown command." || response.ErrorCode == "UnknownCommand")) {
                var reason = customDelay ? "save custom retry delays" : "verify startup images";
                return new PipeResponse(true, $"The installed service cannot {reason}. Update the VHD Studio service before saving auto-mount changes.", "UnsupportedService");
            }
            return response;
        }

        public static PipeResponse ChangeDriveLetter(string volumeName, string newDriveLetter) {
            var data = new Dictionary<string, string>();
            data.Add("VolumeName", volumeName);
            data.Add("NewDriveLetter", newDriveLetter);
            return Send("ChangeDriveLetter", data);
        }

        private static Medo.IO.NamedPipe Pipe = new Medo.IO.NamedPipe(VhdAttachCommon.Branding.PipeName);

        /// <summary>
        /// Refuses to talk to anything but the installed service process (protects against a rogue pipe server).
        /// </summary>
        private static void VerifyServer() {
            if (!NativeMethods.GetNamedPipeServerProcessId(Pipe.GetHandle(), out var serverPid)) { throw new System.IO.IOException("Cannot identify the service process."); }
            using (var searcher = new System.Management.ManagementObjectSearcher("SELECT ProcessId FROM Win32_Service WHERE Name = '" + VhdAttachCommon.Branding.ServiceName + "'")) {
                foreach (System.Management.ManagementObject service in searcher.Get()) {
                    using (service) {
                        if (System.Convert.ToUInt32(service["ProcessId"], CultureInfo.InvariantCulture) == serverPid) { return; }
                    }
                }
            }
            //interactive (/Interactive) instance of our own service executable, e.g. during development
            var expected = System.IO.Path.Combine(System.AppContext.BaseDirectory, VhdAttachCommon.Branding.ServiceExe);
            var process = NativeMethods.OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, serverPid);
            if (process != System.IntPtr.Zero) {
                try {
                    var image = new System.Text.StringBuilder(1024);
                    var size = image.Capacity;
                    if (NativeMethods.QueryFullProcessImageName(process, 0, image, ref size) && string.Equals(image.ToString(), expected, System.StringComparison.OrdinalIgnoreCase)) { return; }
                } finally {
                    NativeMethods.CloseHandle(process);
                }
            }
            throw new System.IO.IOException("The command pipe is not served by the " + VhdAttachCommon.Branding.ProductName + " service.");
        }

        private static class NativeMethods {
            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool GetNamedPipeServerProcessId(System.IntPtr pipe, out uint serverProcessId);

            [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
            public static extern System.IntPtr OpenProcess(uint access, bool inherit, uint processId);

            [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool QueryFullProcessImageName(System.IntPtr process, uint flags, System.Text.StringBuilder name, ref int size);

            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool CloseHandle(System.IntPtr handle);
        }

        private static PipeResponse Send(string operation, Dictionary<string, string> data, int timeout = 5000) {
            var packetOut = new Medo.Net.TinyPacket(VhdAttachCommon.Branding.PacketProduct, operation, data);
            try {
                try {
                    Pipe.Open();
                    VerifyServer();
                } catch (System.Exception error) when (error is System.IO.IOException || error is System.ComponentModel.Win32Exception
                    || error is System.UnauthorizedAccessException || error is System.Management.ManagementException) {
                    // No request bytes have been sent. This is a definite connection failure,
                    // unlike a timeout or broken pipe after Write, whose outcome is unknown.
                    return new PipeResponse(true, "Cannot connect to the verified VHD Studio service. " + error.Message, "ServiceUnavailable");
                }
                Pipe.Write(packetOut.GetBytes());
                var timer = new Stopwatch();
                timer.Start();
                while (timer.ElapsedMilliseconds < timeout) {
                    if (Pipe.HasBytesToRead) { break; }
                    Thread.Sleep(100);
                }
                timer.Stop();
                if (Pipe.HasBytesToRead) {
                    var buffer = Pipe.ReadAvailable();
                    var packetIn = Medo.Net.TinyPacket.Parse(buffer);
                    var message = packetIn["Message"];
                    if (packetIn["ErrorCode"] == "InUse") {
                        message += VhdAttachCommon.VolumeUsage.Describe(packetIn["BusyProcesses"]);
                    } else if ((operation is "VerifiedDetach" or "VerifiedDetachDrive") && message == "Unknown command.") {
                        message = "Update the VHD Studio service to verify safe detach. The disk has not been detached.";
                    }
                    return new PipeResponse(bool.Parse(packetIn["IsError"]), message, packetIn["ErrorCode"], packetIn["DriveLetters"], packetIn["AutomationProtocol"]);
                } else {
                    return new PipeResponse(true, "The service did not answer in time. The operation may still finish; refresh before trying again.", "Timeout");
                }
            } finally {
                Pipe.Close();
            }
        }

    }
}
