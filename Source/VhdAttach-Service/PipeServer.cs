using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text.Json;
using Microsoft.Win32;
using Medo.Net;
using VhdAttachCommon;

namespace VhdAttachService {
    internal static class PipeServer {

        public static Medo.IO.NamedPipe Pipe = new Medo.IO.NamedPipe(Branding.PipeName);

        /// <summary>
        /// Network logons denied; SYSTEM/Administrators full; authenticated local users may read and write data only
        /// (no FILE_CREATE_PIPE_INSTANCE, so nobody else can serve this pipe name).
        /// </summary>
        private const string PipeSecurity = "D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x12018b;;;AU)";

        public static void Start() {
            Pipe.CreateSecure(PipeSecurity); //remote clients rejected; first instance only (no squatting)
        }

        /// <summary>
        /// Waits for one request. Returns null (and disconnects) if the client sends nothing within a few seconds
        /// or the service is stopping, so a silent or vanished client can never hang the service.
        /// </summary>
        public static TinyPacket Receive(WaitHandle cancel) {
            Pipe.Connect();

            var waited = Stopwatch.StartNew();
            while (Pipe.HasBytesToRead == false) {
                if (cancel.WaitOne(100) || (waited.ElapsedMilliseconds > 10000)) {
                    try { Pipe.Disconnect(); } catch (IOException) { } catch (InvalidOperationException) { }
                    return null;
                }
            }
            var buffer = Pipe.ReadAvailable();

            var packet = TinyPacket.Parse(buffer);
            if (packet != null) {
                if (packet.Product != Branding.PacketProduct) { return null; }
                using var activity = ServiceActivity.Current.TryBegin(ServiceActivity.Request);
                if (activity == null) {
                    return GetResponse(packet, new InvalidOperationException("The service is stopping for an update. No operation was started."));
                }
                PipeCaller caller = null;
                try {
                    caller = PipeCaller.FromPipe(Pipe.GetHandle());
                } catch (Win32Exception ex) {
                    return GetResponse(packet, new InvalidOperationException("Cannot identify the calling user.", ex));
                }
                using (caller)
                try {
                    caller.AuthorizeExplorerChange(packet.Operation);
                    switch (packet.Operation) {
                        case "AutomationCapabilities":
                            return GetResponse(packet);

                        case "CreateImage":
                            ReceivedCreateImage(packet, caller);
                            return GetResponse(packet);

                        case "Attach":
                            return GetResponse(packet, ReceivedAttach(packet, caller));

                        case "Detach":
                        case "VerifiedDetach":
                        case "SafeDetach":
                            ReceivedDetach(packet, caller);
                            return GetResponse(packet);

                        case "DetachDrive":
                        case "VerifiedDetachDrive":
                            ReceivedDetachDrive(packet, caller);
                            return GetResponse(packet);

                        case "WriteExplorerSettings":
                        case "RepairExplorer":
                        case "WriteContextMenuVhdSettings":
                        case "WriteContextMenuIsoSettings":
                        case "RegisterExtensionVhd":
                        case "RegisterExtensionIso":
                            ReceivedExplorerSettings(packet);
                            return GetResponse(packet);

                        case "ValidateAutoAttachSettings":
                        case "WriteAutoAttachSettings":
                            ReceivedWriteAutoAttachSettings(packet, caller, validateOnly: packet.Operation == "ValidateAutoAttachSettings", requireIdentity: false);
                            return GetResponse(packet);

                        case "ValidateAutoAttachSettingsV2":
                        case "WriteAutoAttachSettingsV2":
                        case "ValidateAutoAttachSettingsV3":
                        case "WriteAutoAttachSettingsV3":
                            ReceivedWriteAutoAttachSettings(packet, caller, validateOnly: packet.Operation is "ValidateAutoAttachSettingsV2" or "ValidateAutoAttachSettingsV3", requireIdentity: true);
                            return GetResponse(packet);

                        case "ChangeDriveLetter":
                            ReceivedChangeDriveLetter(packet, caller);
                            return GetResponse(packet);

                        default: throw new InvalidOperationException("Unknown command.");
                    }
                } catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException) {
                    return GetResponse(packet, ex);
                }
            } else {
                return null;
            }
        }



        private static void ReceivedCreateImage(TinyPacket packet, PipeCaller caller) {
            if (!long.TryParse(packet["SizeBytes"], NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || !bool.TryParse(packet["FixedSize"], out var fixedSize)
                || !bool.TryParse(packet["CreateSinglePartition"], out var createSinglePartition)) {
                throw new InvalidOperationException("Invalid image creation parameters.", new ArgumentException("SizeBytes, FixedSize and CreateSinglePartition are required."));
            }
            ImageCreation.Create(packet["Path"], size, fixedSize, createSinglePartition, caller);
        }

        private static string ReceivedAttach(TinyPacket packet, PipeCaller caller) {
            try {
                var file = new FileWithOptions(packet["Path"]) {
                    ReadOnly = packet["MountReadOnly"].Equals("True", StringComparison.OrdinalIgnoreCase),
                    NoDriveLetter = string.Equals(packet["NoDriveLetter"], "True", StringComparison.OrdinalIgnoreCase),
                    MountFolder = string.IsNullOrEmpty(packet["MountFolder"]) ? null : packet["MountFolder"],
                };
                var shouldInitialize = packet["InitializeDisk"].Equals("True", StringComparison.OrdinalIgnoreCase);
                var avoid = new HashSet<char>((packet["AvoidLetters"] ?? "").ToUpperInvariant().Where(c => (c >= 'A') && (c <= 'Z'))); //the user's network and subst drives
                AuditLog.Started("Attach", file.ToString(), shouldInitialize ? "initialize new disk" : null, caller.Name);
                var refuseLogReplay = string.Equals(packet["RefuseLogReplay"], "True", StringComparison.OrdinalIgnoreCase);
                var driveLetters = AttachHelper.Attach(file, caller, shouldInitialize, avoidLetters: avoid, refuseLogReplay: refuseLogReplay, expectedImageId: ExpectedImageId(packet));
                AuditLog.Succeeded("Attach", file.ToString(), string.IsNullOrEmpty(driveLetters) ? null : "drive letters " + driveLetters, caller.Name);
                return driveLetters;
            } catch (Exception ex) {
                AuditLog.Failed("Attach", packet["Path"], ex, caller.Name);
                throw new InvalidOperationException(string.Format("Virtual disk file \"{0}\" cannot be attached.", (new FileInfo(packet["Path"])).Name), ex);
            }
        }

        private static void ReceivedDetach(TinyPacket packet, PipeCaller caller) {
            try {
                var path = packet["Path"];
                var force = string.Equals(packet["Force"], "True", StringComparison.OrdinalIgnoreCase);
                PathGuard.FileIdentity? identity = packet.Operation == "SafeDetach" ? PathGuard.FileIdentity.Parse(packet["FileIdentity"]) : null;
                AuditLog.Started("Detach", path, force ? "force" : null, caller.Name);
                AttachHelper.Detach(path, force, caller, expectedImageId: ExpectedImageId(packet), removalIdentity: identity);
                AuditLog.Succeeded("Detach", path, null, caller.Name);
            } catch (Exception ex) {
                AuditLog.Failed("Detach", packet["Path"], ex, caller.Name);
                throw new InvalidOperationException(string.Format("Virtual disk file \"{0}\" cannot be detached.", (new FileInfo(packet["Path"])).Name), ex);
            }
        }

        private static Guid? ExpectedImageId(TinyPacket packet) {
            var value = packet["ExpectedImageId"];
            if (string.IsNullOrEmpty(value)) { return null; }
            if (!Guid.TryParseExact(value, "D", out var id)) { throw new ArgumentException("ExpectedImageId must be a GUID in D format."); }
            return id;
        }

        private static void ReceivedDetachDrive(TinyPacket packet, PipeCaller caller) {
            try {
                DetachDrive(packet["Path"], caller, string.Equals(packet["Force"], "True", StringComparison.OrdinalIgnoreCase));
            } catch (Exception ex) {
                throw new InvalidOperationException(string.Format("Drive \"{0}\" cannot be detached.", packet["Path"]), ex);
            }
        }

        private static void ReceivedExplorerSettings(TinyPacket packet) {
            try {
                using var classes = Registry.LocalMachine.OpenSubKey(ServiceSettings.Classes, writable: true)
                    ?? throw new IOException("The Windows application registry is unavailable.");
                switch (packet.Operation) {
                    case "RepairExplorer":
                        ServiceSettings.RepairExplorer(classes);
                        return;
                    case "WriteExplorerSettings":
                        ServiceSettings.WriteMenus(classes, Menu("Vhd"), Menu("Iso"));
                        return;
                    case "RegisterExtensionVhd":
                    case "RegisterExtensionIso":
                        ServiceSettings.RegisterExtensions(classes, iso: packet.Operation == "RegisterExtensionIso");
                        return;
                }

                // Older clients send one group of flags at a time.
                bool iso = packet.Operation == "WriteContextMenuIsoSettings";
                var current = ServiceSettings.ReadMenu(classes, iso);
                var action = packet["DefaultAction"] == null ? current.Action
                    : ServiceSettings.ParseDefaultExplorerAction(packet["DefaultAction"], iso);
                var menu = new ExplorerMenu(action, bool.Parse(packet["Open"]), bool.Parse(packet["AttachReadOnly"]),
                    bool.Parse(packet["Detach"]), !iso && bool.Parse(packet["Attach"]),
                    !iso && (packet["Maintain"] == null ? current.Maintain : bool.Parse(packet["Maintain"])));
                ServiceSettings.WriteMenus(classes, iso ? null : menu, iso ? menu : null);

                ExplorerMenu Menu(string name) => packet[name] == null ? null : JsonSerializer.Deserialize<ExplorerMenu>(packet[name]);
            } catch (InvalidOperationException) {
                throw;
            } catch (Exception ex) {
                throw new InvalidOperationException(packet.Operation == "RepairExplorer"
                    ? "Explorer repair did not finish. Some commands may have been refreshed. Check the listed actions in Options."
                    : "Explorer settings could not be saved.", ex);
            }
        }

        private static void ReceivedWriteAutoAttachSettings(TinyPacket packet, PipeCaller caller, bool validateOnly, bool requireIdentity) {
            try {
                var oldList = ServiceSettings.AutoAttachVhdList;
                var newList = GetFwoArray(packet["AutoAttachList"]);
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var fwo in newList) {
                    if (!paths.Add(fwo.FileName)) { throw new ArgumentException("An image can only be listed once for auto-mount."); }
                    var saved = Array.Find(oldList, x => string.Equals(x.FileName, fwo.FileName, StringComparison.OrdinalIgnoreCase));
                    if (saved != null && packet["AutoAttachRetrySettings"] != "True") {
                        fwo.RetryDelaySeconds = saved.RetryDelaySeconds;
                    }
                    AttachHelper.PrepareAutoAttachEntry(fwo, saved, caller, requireIdentity);
                }
                foreach (var fwo in oldList) { //cannot remove other users' entries for files that still exist
                    if (!paths.Contains(fwo.FileName) && File.Exists(fwo.FileName)) {
                        using (caller.GuardFile(fwo.FileName, FileAccess.Read)) { }
                    }
                }
                // Only the original caller can validate file and mount-folder access. Check again on save.
                if (validateOnly) { return; }
                ServiceSettings.AutoAttachVhdList = newList;
                AuditLog.Succeeded("Auto-mount list", string.Join(" | ", Array.ConvertAll(newList, x => x.ToString())), null, caller.Name);
            } catch (Exception ex) when (ex is UnauthorizedAccessException or ImageChangedException) {
                throw new InvalidOperationException("Auto-attach list cannot be written.", ex);
            } catch (Exception ex) {
                Medo.Diagnostics.ErrorReport.SaveToTemp(ex);
                throw new InvalidOperationException("Auto-attach list cannot be written.", ex);
            }
        }

        private static void ReceivedChangeDriveLetter(TinyPacket packet, PipeCaller caller) {
            try {
                var volume = new Volume(packet["VolumeName"]);
                var backingFile = GetVirtualDiskFile(volume.PhysicalDriveNumber);
                if (!caller.IsAdministrator) { //non-admins may only re-letter volumes of virtual disks they can access
                    if (backingFile == null) { throw new UnauthorizedAccessException("Only volumes on virtual disks can be changed without administrator rights."); }
                    using (caller.GuardFile(backingFile, FileAccess.Read)) { }
                }
                var newDriveLetter = packet["NewDriveLetter"];
                if (string.IsNullOrEmpty(newDriveLetter)) {
                    volume.RemoveLetter();
                } else {
                    volume.ChangeLetter(newDriveLetter);
                }
                if (backingFile != null) { DriveLetterMemory.Remember(backingFile, volume); } //the user's choice is the disk's letter from now on
            } catch (Exception ex) {
                Medo.Diagnostics.ErrorReport.SaveToTemp(ex);
                throw new InvalidOperationException("Cannot change drive letter.", ex);
            }
        }


        private static FileWithOptions[] GetFwoArray(string lines) {
            var files = new List<FileWithOptions>();
            foreach (var line in lines.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries)) {
                files.Add(new FileWithOptions(line));
            }
            return files.ToArray();
        }

        public static void Reply(TinyPacket response) {
            var buffer = response.GetBytes();
            Pipe.Write(buffer);
            Pipe.Flush();
            Pipe.Disconnect();
        }

        public static void Stop() {
            Pipe.Close();
        }


        /// <param name="driveLetters">Drive letter notices of an attach (see DriveLetterMemory.Apply).</param>
        public static TinyPacket GetResponse(TinyPacket packet, string driveLetters = null) {
            var data = new Dictionary<string, string>();
            data.Add("IsError", false.ToString(CultureInfo.InvariantCulture));
            data.Add("Message", "");
            data.Add("AutomationProtocol", Branding.AutomationProtocol);
            if (!string.IsNullOrEmpty(driveLetters)) { data.Add("DriveLetters", driveLetters); }
            return new TinyPacket(packet.Product, packet.Operation, data);
        }

        public static TinyPacket GetResponse(TinyPacket packet, Exception ex) {
            var data = new Dictionary<string, string>();
            data.Add("IsError", true.ToString(CultureInfo.InvariantCulture));
            data.Add("AutomationProtocol", Branding.AutomationProtocol);
            string errorCode = null;
            for (var inner = ex; inner != null; inner = inner.InnerException) {
                if (inner is ImageChangedException) { errorCode = "ImageChanged"; break; }
                if (inner is LogReplayRequiredException) { errorCode = "LogReplayRequired"; break; }
                if (inner is VolumeInUseException busy) {
                    errorCode = "InUse";
                    if (busy.ProcessIds.Length != 0) { data.Add("BusyProcesses", string.Join(",", busy.ProcessIds)); }
                    break;
                }
                if (inner is UnauthorizedAccessException || (inner is Win32Exception native && native.NativeErrorCode == 5)) { errorCode = "AccessDenied"; break; }
                if (inner is FileNotFoundException || inner is DirectoryNotFoundException) { errorCode = "NotFound"; }
                if (inner is ArgumentException) { errorCode = "InvalidArgument"; }
                if (inner is Win32Exception exists && (exists.NativeErrorCode == 80 || exists.NativeErrorCode == 183)) { errorCode = "AlreadyExists"; }
            }
            data.Add("ErrorCode", errorCode ?? "OperationFailed");
            if (ex.InnerException != null) {
                data.Add("Message", ex.Message + "\r\n" + ex.InnerException.Message);
            } else {
                data.Add("Message", ex.Message);
            }
            return new TinyPacket(packet.Product, packet.Operation, data);
        }



        /// <summary>
        /// Returns backing file of a virtual disk or null for physical disks.
        /// </summary>
        private static string GetVirtualDiskFile(int? diskNumber) {
            if (diskNumber == null) { return null; }
            var query = "SELECT BusType, Location FROM MSFT_Disk WHERE Number = " + diskNumber.Value.ToString(CultureInfo.InvariantCulture);
            using (var searcher = new System.Management.ManagementObjectSearcher(@"\\.\root\Microsoft\Windows\Storage", query)) {
                foreach (System.Management.ManagementObject disk in searcher.Get()) {
                    using (disk) {
                        if (Convert.ToInt32(disk["BusType"], CultureInfo.InvariantCulture) == 15) { return disk["Location"] as string; } //15 = file backed virtual
                    }
                }
            }
            return null;
        }

        private static void DetachDrive(string path, PipeCaller caller, bool force) {
            var device = DeviceFromPath.GetDevice(path);

            #region VDS COM

            FileInfo vhdFile = null;

            VdsServiceLoader loaderClass = new VdsServiceLoader();
            IVdsServiceLoader loader = (IVdsServiceLoader)loaderClass;

            IVdsService service;
            loader.LoadService(null, out service);

            service.WaitForServiceReady();

            IEnumVdsObject providerEnum;
            service.QueryProviders(VDS_QUERY_PROVIDER_FLAG.VDS_QUERY_VIRTUALDISK_PROVIDERS, out providerEnum);

            while (true) {
                uint fetchedProvider;
                object unknownProvider;
                providerEnum.Next(1, out unknownProvider, out fetchedProvider);

                if (fetchedProvider == 0) break;
                IVdsVdProvider provider = (IVdsVdProvider)unknownProvider;
                Console.WriteLine("Got VD Provider");

                IEnumVdsObject diskEnum;
                provider.QueryVDisks(out diskEnum);

                while (true) {
                    uint fetchedDisk;
                    object unknownDisk;
                    diskEnum.Next(1, out unknownDisk, out fetchedDisk);
                    if (fetchedDisk == 0) break;
                    IVdsVDisk vDisk = (IVdsVDisk)unknownDisk;

                    VDS_VDISK_PROPERTIES vdiskProperties;
                    vDisk.GetProperties(out vdiskProperties);

                    try {
                        IVdsDisk disk;
                        provider.GetDiskFromVDisk(vDisk, out disk);

                        VDS_DISK_PROP diskProperties;
                        disk.GetProperties(out diskProperties);

                        if (diskProperties.pwszName.Equals(device, StringComparison.OrdinalIgnoreCase)) {
                            vhdFile = new FileInfo(vdiskProperties.pPath);
                            break;
                        } else {
                            Trace.TraceError(diskProperties.pwszName + " = " + vdiskProperties.pPath);
                        }
                        Console.WriteLine("-> Disk Name=" + diskProperties.pwszName);
                        Console.WriteLine("-> Disk Friendly=" + diskProperties.pwszFriendlyName);
                    } catch (COMException) { }
                }
                if (vhdFile != null) { break; }
            }

            #endregion

            if (vhdFile != null) {
                AuditLog.Started("Detach drive", vhdFile.FullName, path + (force ? ", force" : ""), caller.Name);
                try {
                    AttachHelper.Detach(vhdFile.FullName, force, caller);
                    AuditLog.Succeeded("Detach drive", vhdFile.FullName, path, caller.Name);
                } catch (Exception ex) {
                    AuditLog.Failed("Detach drive", vhdFile.FullName, ex, caller.Name);
                    throw;
                }
            } else {
                throw new FormatException(string.Format("Drive \"{0}\" is not a virtual hard disk.", path));
            }
        }


        private static class NativeMethods {

            public const uint FILE_ATTRIBUTE_NORMAL = 0;
            public const uint GENERIC_READ = 0x80000000;
            public const uint GENERIC_WRITE = 0x40000000;
            public const int INVALID_HANDLE_VALUE = -1;
            public const uint NMPWAIT_USE_DEFAULT_WAIT = 0x00000000;
            public const uint OPEN_EXISTING = 3;
            public const uint PIPE_ACCESS_DUPLEX = 0x00000003;
            public const uint PIPE_READMODE_BYTE = 0x00000000;
            public const uint PIPE_TYPE_BYTE = 0x00000000;
            public const uint PIPE_UNLIMITED_INSTANCES = 255;
            public const uint PIPE_WAIT = 0x00000000;


            public class FileSafeHandle : SafeHandle {
                private static IntPtr minusOne = new IntPtr(-1);


                public FileSafeHandle()
                    : base(minusOne, true) { }


                public override bool IsInvalid {
                    get { return (this.IsClosed) || (base.handle == minusOne); }
                }

                protected override bool ReleaseHandle() {
                    return CloseHandle(this.handle);
                }

                public override string ToString() {
                    return this.handle.ToString();
                }

            }


            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool CloseHandle(System.IntPtr hObject);

        }


    }
}
