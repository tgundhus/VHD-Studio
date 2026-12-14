using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using VhdAttachCommon;

namespace VhdAttach {
    // A removal plan only lives for one confirmation. Neither the disk number nor a
    // drive letter is sufficient to identify a disk after unplugging and reconnecting.
    internal sealed class ExternalDrive : ISafeRemovalDrive {
        private const string StorageScope = @"root\Microsoft\Windows\Storage";
        private const string Devices = @"root\cimv2";
        private const string Fallback = "Keep the drive connected. Try Safely Remove Hardware in Windows.";
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        internal sealed record Disk(int Number, string Id, string DevicePath, Guid Container, string Serial, string UniqueId, ulong Size);
        internal sealed record Device(string DevicePath, string Pnp, Guid Container);

        private readonly Disk Identity;
        private readonly Dictionary<string, PathGuard.FileIdentity> ImageIds;
        internal int Number => Identity.Number;
        internal string DeviceId => Identity.Id;
        internal string Name { get; }
        internal string[] Volumes { get; }
        public string[] Images { get; }

        internal ExternalDrive(Disk disk, string name, string[] volumes, Dictionary<string, PathGuard.FileIdentity> images) {
            Identity = disk;
            Name = name;
            Volumes = volumes.Order(Paths).ToArray();
            ImageIds = images;
            Images = images.Keys.Order(Paths).ToArray();
        }

        internal bool ContainsImage(string path) {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) { return false; }
            var fullPath = Path.GetFullPath(path);
            return Volumes.Any(root => fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
        }

        // Cross-check the storage provider against virtdisk. A mounted folder
        // may name the same image differently, so compare file IDs, not aliases.
        internal void ConfirmReportedImages(string[] locations, Func<string, PathGuard.FileIdentity> identify) {
            foreach (var path in locations) {
                if (ContainsImage(path) && !ImageIds.ContainsValue(identify(path))) {
                    throw new IOException("Windows reported an additional attached image. Detach it first, then refresh.\n" + path);
                }
            }
        }

        internal PathGuard.FileIdentity GetImageIdentity(string path) =>
            ImageIds.TryGetValue(path, out var id) ? id : throw new IOException("This image was not included in the removal confirmation.");

        public void Recheck(string imagePath) => Check(imagePath, afterDetach: false);
        public void VerifyDetached(string imagePath) => Check(imagePath, afterDetach: true);

        private void Check(string path, bool afterDetach) {
            int index = Array.FindIndex(Images, p => Paths.Equals(p, path));
            if (index < 0) { throw new IOException("The image selection changed. Refresh the drive list."); }
            Validate(Discover(), index + (afterDetach ? 1 : 0), ReadIdentity);
        }

        // The attachment set must change by exactly one image at each step. A
        // reattachment, unexpected detach or replacement invalidates the entire plan.
        internal void Validate(ExternalDrive[] current, int detachedCount, Func<string, PathGuard.FileIdentity> readIdentity) {
            var match = current.SingleOrDefault(d => d.Identity == Identity);
            if (match == null || !Volumes.SequenceEqual(match.Volumes, Paths)) {
                throw new IOException("The USB disk or its volumes changed. Refresh the drive list.");
            }
            if (!Images.Skip(detachedCount).SequenceEqual(match.Images, Paths)) {
                throw new IOException("The attached images differ from the expected list. Refresh and check which images are still attached.");
            }
            foreach (var path in Images) {
                if (GetImageIdentity(path) != readIdentity(path) ||
                    (match.ImageIds.TryGetValue(path, out var id) && id != GetImageIdentity(path))) {
                    throw new IOException("An image changed since you confirmed removal. Refresh and check " + path);
                }
            }
        }

        private static PathGuard.FileIdentity ReadIdentity(string path) {
            // The service and VSUX helpers require direct local paths. Reject a
            // mount alias or junction rather than detaching a different image.
            using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
            return PathGuard.GetIdentity(guard.FinalPath);
        }

        public void Eject() {
            Validate(Discover(), Images.Length, ReadIdentity);
            if (!EligibleNode(Identity, out var node)) { throw new IOException("The USB disk is no longer available for removal. " + Fallback); }
            // Windows checks for open files and prepares the physical volumes for
            // removal. Never escalate to a controller, USB hub, parent or forced eject.
            var reason = new StringBuilder(260);
            var result = Native.CM_Request_Device_EjectW(node, out var veto, reason, reason.Capacity, 0);
            if (result != 0) { throw new IOException(VetoMessage(result, veto, reason.ToString())); }
            for (var i = 0; i < 25; i++) {
                var located = Native.CM_Locate_DevNodeW(out var present, DeviceId, 0);
                if (located == 0x0D && DiskInterfaces(DeviceId).Length == 0) { return; } // CR_NO_SUCH_DEVNODE
                if (located == 0 && present == node && Native.CM_Get_DevNode_Status(out var status, out var problem, present, 0) == 0
                    && HeldForRemoval(status, problem) && DiskInterfaces(DeviceId).Length == 0) { return; }
                Thread.Sleep(100);
            }
            throw new IOException("Windows accepted the request but did not confirm that the disk is offline. " + Fallback);
        }

        internal static bool HeldForRemoval(uint status, uint problem) =>
            (status & 0x408) == 0x400 && problem == 47; // DN_HAS_PROBLEM without DN_STARTED, CM_PROB_HELD_FOR_EJECT

        internal static string VetoMessage(uint result, uint veto, string name) {
            string detail = veto switch {
                2 or 3 or 4 or 5 => "Close files, apps and Explorer windows using this drive.",
                12 => "Windows denied permission to remove the drive.",
                _ => "Windows declined the removal request.",
            };
            return $"{detail} (0x{result:X}, veto {veto})" + (string.IsNullOrWhiteSpace(name) ? "" : "\n" + name) + "\n" + Fallback;
        }

        internal static ExternalDrive[] Discover() {
            var usb = Query(StorageScope, "SELECT * FROM MSFT_Disk WHERE BusType = 7", d => new {
                Number = d["Number"] is uint n && n <= int.MaxValue ? (int)n : -1,
                Name = d["FriendlyName"] as string, Path = d["Path"] as string,
                Serial = d["SerialNumber"] as string, UniqueId = d["UniqueId"] as string,
                Size = d["Size"] as ulong? ?? 0, Partitions = d["NumberOfPartitions"] as uint?,
                Allowed = d["IsBoot"] is false && d["IsSystem"] is false && d["IsClustered"] is false
                    && d["IsOffline"] is false && d["BootFromDisk"] is not true,
            }).Where(d => d.Allowed && d.Number >= 0 && d.Size > 0 && d.Partitions > 0 && !string.IsNullOrWhiteSpace(d.Path)).ToArray();
            if (usb.Length == 0) { return []; }

            // Reject multi-disk enclosures. A successful request for one LUN does
            // not mean its siblings are ready for the whole cable to be unplugged.
            var hardware = Query(Devices, "SELECT DeviceID, PNPDeviceID FROM Win32_DiskDrive", ReadDevice)
                .Concat(Query(Devices, "SELECT DeviceID, PNPDeviceID FROM Win32_CDROMDrive", ReadDevice)).ToArray();
            var virtualDisks = Query(StorageScope, "SELECT Number, Location FROM MSFT_Disk WHERE BusType = 15",
                d => (Path: d["Number"] is uint n ? @"\\.\PHYSICALDRIVE" + n : null, Location: d["Location"] as string));
            RequireCompleteInventory(hardware, virtualDisks.Select(d => d.Path).Where(p => p != null).ToHashSet(Paths));
            var attachments = ExternalDriveImages.Attached();
            var reported = virtualDisks.Select(d => d.Location).ToArray();
            return InspectCandidates(usb, d => {
                var match = hardware.SingleOrDefault(item => Paths.Equals(item.DevicePath, @"\\.\PHYSICALDRIVE" + d.Number));
                if (match == null || match.Container == Guid.Empty || match.Container == new Guid("00000000-0000-0000-ffff-ffffffffffff")
                    || hardware.Count(item => item.Container == match.Container) != 1) { return null; }
                var disk = new Disk(d.Number, match.Pnp, d.Path, match.Container, d.Serial, d.UniqueId, d.Size);
                if (!EligibleNode(disk, out _)) { return null; }
                var partitions = Storage.StorageManager.GetPartitions(d.Number);
                if (partitions.Count != d.Partitions || partitions.Any(p => p.IsSystem || p.IsBoot || p.IsOffline ||
                    p.IsProtected && !p.ProtectedReason.StartsWith("holds the image file", StringComparison.Ordinal))) { return null; }
                var roots = partitions.Where(p => p.VolumeGuidPath != null).ToArray();
                var actual = Volume.GetVolumesOnPhysicalDrive(d.Number).Select(v => v.VolumeName).ToHashSet(Paths);
                if (roots.Length == 0 || !actual.SetEquals(roots.Select(p => p.VolumeGuidPath))
                    || partitions.Any(p => p.VolumeGuidPath == null && (p.AccessPaths.Count > 0 || p.VolumeObjectPath != null))) { return null; }
                var paths = roots.SelectMany(p => p.AccessPaths).Select(path => path.TrimEnd('\\') + @"\").Distinct(Paths).ToArray();
                if (paths.Contains(Path.GetPathRoot(Environment.SystemDirectory), Paths)) { return null; }
                var images = new Dictionary<string, PathGuard.FileIdentity>(Paths);
                foreach (var partition in roots) {
                    foreach (var item in attachments.Where(a => Paths.Equals(partition.VolumeGuidPath, a.Volume))) {
                        if (item.IsParent) { throw new IOException("An attached image depends on another image on this USB disk. Detach the child first."); }
                        var path = ExternalDriveImages.ResolvePath(partition, item.RelativePath);
                        var id = ReadIdentity(path);
                        if (id != PathGuard.GetIdentity(Path.Join(partition.VolumeGuidPath, item.RelativePath))) {
                            throw new IOException("The drive letter no longer maps to the selected USB volume. Refresh the drive list.");
                        }
                        images[path] = id;
                    }
                }
                var drive = new ExternalDrive(disk, d.Name ?? "USB disk", paths, images);
                drive.ConfirmReportedImages(reported, PathGuard.GetIdentity);
                return drive;
            });
        }

        // Failure to inspect one candidate disqualifies that entire disk, not
        // other independent devices. Global inventory failures propagate above.
        internal static ExternalDrive[] InspectCandidates<T>(T[] candidates, Func<T, ExternalDrive> inspect) {
            var disks = new List<ExternalDrive>();
            Exception failure = null;
            foreach (var candidate in candidates) {
                try {
                    if (inspect(candidate) is { } drive) { disks.Add(drive); }
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                    ManagementException or InvalidOperationException or NotSupportedException or ArgumentException or COMException) {
                    failure ??= ex;
                }
            }
            if (disks.Count == 0 && failure != null) {
                throw new IOException("No USB drive could be verified for removal. " + Fallback + "\n\n" + failure.Message, failure);
            }
            return disks.OrderBy(d => d.Number).ToArray();
        }

        private static T[] Query<T>(string scope, string query, Func<ManagementObject, T> convert) {
            var list = new List<T>();
            using var search = new ManagementObjectSearcher(scope, query);
            using var results = search.Get();
            foreach (ManagementObject row in results) {
                using (row) { list.Add(convert(row)); }
            }
            return list.ToArray();
        }

        // An unidentified disk or CD drive could be another logical unit in
        // the enclosure. Only independently identified file-backed disks can
        // be excluded from this physical-device check.
        internal static void RequireCompleteInventory(Device[] devices, HashSet<string> virtualDisks) {
            if (devices.Any(d => d.Container == Guid.Empty && (d.DevicePath == null || !virtualDisks.Contains(d.DevicePath)))) {
                throw new IOException("Windows could not identify every physical storage device. Another drive may share the same USB enclosure. " + Fallback);
            }
        }

        private static Device ReadDevice(ManagementObject row) {
            var device = row["DeviceID"] as string;
            var id = row["PNPDeviceID"] as string;
            if (string.IsNullOrWhiteSpace(id) || Native.CM_Locate_DevNodeW(out var node, id, 0) != 0) { return new(device, id, Guid.Empty); }
            var key = new PropertyKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2); // DEVPKEY_Device_ContainerId
            uint size = 16;
            if (Native.CM_Get_DevNode_PropertyW(node, ref key, out var type, out var container, ref size, 0) != 0
                || type != 13 || size != 16) { return new(device, id, Guid.Empty); } // DEVPROP_TYPE_GUID
            return new(device, id, container);
        }

        private static bool EligibleNode(Disk disk, out uint node) {
            uint size = sizeof(uint);
            return Native.CM_Locate_DevNodeW(out node, disk.Id, 0) == 0
                && Native.CM_Get_DevNode_Status(out var status, out _, node, 0) == 0 && (status & 0x408) == 8
                && Native.CM_Get_DevNode_Registry_PropertyW(node, 0x20, out var type, out var policy, ref size, 0) == 0
                && type == 4 && size == 4 && policy is 2 or 3 // CM_DRP_REMOVAL_POLICY, orderly or surprise removal
                && DiskInterfaces(disk.Id) is [var path] && Paths.Equals(path, disk.DevicePath);
        }

        private static string[] DiskInterfaces(string deviceId) {
            var diskClass = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b"); // GUID_DEVINTERFACE_DISK
            var data = new char[32768];
            if (Native.CM_Get_Device_Interface_ListW(ref diskClass, deviceId, data, data.Length, 0) != 0) {
                throw new IOException("Could not verify the USB disk interface. " + Fallback);
            }
            return new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct PropertyKey(Guid Key, uint Id);

        private static class Native {
            [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            internal static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling = true)]
            internal static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling = true)]
            internal static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, out uint value, ref uint size, uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling = true)]
            internal static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, out Guid value, ref uint size, uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            internal static extern uint CM_Get_Device_Interface_ListW(ref Guid interfaceClass, string id, [Out] char[] buffer, int length, uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            internal static extern uint CM_Request_Device_EjectW(uint node, out uint veto, StringBuilder name, int length, uint flags);
        }
    }
}
