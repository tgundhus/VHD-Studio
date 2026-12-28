using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    // A display snapshot. Only the service or the elevated VSUX helper may act on the saved file identity.
    internal sealed record AttachedImage(string Device, string FileName, bool? ReadOnly, long? Capacity,
            string Volumes, string Startup, bool Temporary, PathGuard.FileIdentity? Identity, Guid? DiskId) {
        internal bool IsVsux => FileName != null && VsuxOperations.IsVsuxPath(FileName);
        internal bool CanOpen => FileName != null && Path.IsPathFullyQualified(FileName)
            && Path.GetExtension(FileName).ToLowerInvariant() is ".vhd" or ".vhdx" or ".avhd" or ".avhdx" or ".iso" or ".vsux";
        internal bool CanDetach => CanOpen && Identity.HasValue && ReadOnly.HasValue
            && (FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || DiskId.GetValueOrDefault() != Guid.Empty);
        internal string Access => ReadOnly switch { true => "Read-only", false => "Read/write", _ => "Unknown" };

        internal static (AttachedImage[] Images, bool Partial) Scan() {
            // MSFT_Disk includes virtual disks on network shares. Optical images have no MSFT_Disk row.
            var disks = new Dictionary<string, (string Path, bool? ReadOnly, long? Size)>(StringComparer.OrdinalIgnoreCase);
            bool partial = false;
            try {
                using var query = new ManagementObjectSearcher(@"\\.\root\Microsoft\Windows\Storage",
                    "SELECT Number, Location, IsReadOnly, Size FROM MSFT_Disk WHERE BusType = 15");
                using var rows = query.Get();
                foreach (ManagementObject row in rows) {
                    using (row) {
                        if (row["Number"] is uint number) {
                            disks[@"\\.\PhysicalDrive" + number] = (row["Location"] as string, row["IsReadOnly"] as bool?,
                                row["Size"] is ulong size && size <= long.MaxValue ? (long)size : null);
                        }
                    }
                }
            } catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) {
                // Resolve local backing files through the virtual disk API below.
                partial = true;
            }

            FileWithOptions[] startup;
            try { startup = ServiceSettings.AutoAttachVhdList; }
            catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex) || ex is System.Security.SecurityException) { startup = null; }
            string[] nativeDevices;
            try { nativeDevices = ExternalDriveImages.AttachedDevices(); }
            catch (Exception ex) when (disks.Count > 0 && FileWithOptionsCollection.IsImageError(ex)) {
                nativeDevices = [];
                partial = true;
            }
            var images = new List<AttachedImage>();
            foreach (var device in nativeDevices.Union(disks.Keys, StringComparer.OrdinalIgnoreCase)) {
                disks.TryGetValue(device, out var disk);
                images.Add(Inspect(device, disk.Path, disk.ReadOnly, disk.Size, startup));
            }
            return (images.OrderBy(image => image.FileName ?? image.Device, StringComparer.OrdinalIgnoreCase).ToArray(), partial);
        }

        private static AttachedImage Inspect(string device, string fileName, bool? readOnly, long? capacity, FileWithOptions[] startup) {
            var optical = device.StartsWith(@"\\.\CDROM", StringComparison.OrdinalIgnoreCase);
            if (optical) { readOnly = true; }
            string volumes;
            try {
                var paths = Volume.GetVolumesOnPhysicalDrive(device).SelectMany(v =>
                    Volume.GetAccessPaths(v.VolumeName).DefaultIfEmpty(v.VolumeName)).Distinct(StringComparer.OrdinalIgnoreCase);
                volumes = string.Join(", ", paths.DefaultIfEmpty("None reported"));
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) { volumes = "Unavailable"; }

            PathGuard.FileIdentity? identity = null;
            Guid? diskId = null;
            bool temporary = false;
            try {
                if (string.IsNullOrWhiteSpace(fileName)) {
                    var local = MountedFile(ExternalDriveImages.LocalDependencies(device));
                    if (local != null) {
                        readOnly ??= local.ReadOnly;
                        var paths = Volume.GetAccessPaths(local.Volume);
                        fileName = Path.Join(paths.OrderBy(p => p.Length).FirstOrDefault() ?? local.Volume, local.RelativePath);
                    }
                }
                if (!string.IsNullOrWhiteSpace(fileName) && Path.IsPathFullyQualified(fileName)) {
                    if (optical) { capacity = new FileInfo(fileName).Length; }
                    if (fileName[1] == ':') {
                        identity = PathGuard.GetIdentity(fileName);
                        temporary = TemporaryDisk.IsTemporary(fileName);
                        diskId = VsuxOperations.IsVsuxPath(fileName)
                            ? VsuxOperations.GetInfo(fileName).DiskId
                            : FileWithOptions.ReadAutoAttachDiskId(fileName);
                    }
                }
            } catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) {
                // An inaccessible image must not hide the remaining mounted devices.
                identity = null;
            }
            if (identity.HasValue && !capacity.HasValue) {
                try { capacity = VirtualDiskImage.GetDetails(fileName).VirtualSize; }
                catch (Exception ex) when (FileWithOptionsCollection.IsImageError(ex)) { }
            }
            return new AttachedImage(device, fileName, readOnly, capacity, volumes, StartupMode(fileName, identity, diskId, startup), temporary, identity, diskId);
        }

        // A differencing chain can report several parent dependencies. Never offer an action on one of them.
        internal static ExternalDriveImages.Attachment MountedFile(IEnumerable<ExternalDriveImages.Attachment> dependencies) {
            var mounted = dependencies.Where(item => !item.IsParent).Distinct().Take(2).ToArray();
            return mounted.Length == 1 ? mounted[0] : null;
        }

        internal static string StartupMode(string fileName, PathGuard.FileIdentity? identity, Guid? diskId, FileWithOptions[] entries) {
            if (string.IsNullOrWhiteSpace(fileName) || entries == null) { return "Unknown"; }
            if (VsuxOperations.IsVsuxPath(fileName)) { return "Not supported"; }
            var entry = entries.FirstOrDefault(e => string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            if (entry == null) { return "Off"; }
            if (!entry.IsNetworkPath) {
                if (entry.NeedsIdentityConfirmation) { return "Paused"; }
                if (!identity.HasValue) { return "Check image"; }
                if (!fileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && diskId.GetValueOrDefault() == Guid.Empty) { return "Check image"; }
                if (entry.AutoAttachIdentity != FileWithOptions.AutoAttachToken(identity.Value, diskId)) { return "Paused"; }
            }
            return entry.ReadOnly || fileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? "Read-only" : "Read/write";
        }

        internal void Recheck() {
            // Release inspection handles before locking volumes or relocking a VSUX.
            var identity = PathGuard.GetIdentity(FileName);
            if (IsVsux) {
                var info = VsuxOperations.GetInfo(FileName);
                RequireCurrent(identity, info.AttachedPath, info.DiskId);
            } else {
                using var image = new Medo.IO.VirtualDisk(FileName);
                image.Open(Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach);
                RequireCurrent(identity, image.GetAttachedPath(), FileWithOptions.ReadAutoAttachDiskId(image));
            }
        }

        internal void RequireCurrent(PathGuard.FileIdentity current, string device, Guid? diskId) {
            if (!CanDetach || current != Identity || diskId != DiskId || !string.Equals(device, Device, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("The selected attachment changed. Refresh the list and check the image.");
            }
        }
    }
}
