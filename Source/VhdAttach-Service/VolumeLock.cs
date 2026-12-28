using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VhdAttachCommon {

    /// <summary>
    /// Thrown when a volume cannot be locked because files on it are open.
    /// </summary>
    internal sealed class VolumeInUseException : InvalidOperationException {
        public VolumeInUseException(IList<string> volumes, int[] processIds = null)
            : base(string.Format("Files are open on {0}. Close all programs and Explorer windows using {1} and try again; continuing anyway may lose unsaved data.", string.Join(", ", volumes), (volumes.Count == 1) ? "it" : "them")) {
            this.Volumes = volumes;
            this.ProcessIds = processIds ?? [];
        }
        public IList<string> Volumes { get; }
        internal int[] ProcessIds { get; }
    }


    /// <summary>
    /// Exclusive lock on one or more volumes: flushes, locks and dismounts them so a disk can be detached
    /// or changed without losing buffered writes. Hardware ejection is a separate operation.
    /// Dispose releases the locks.
    /// </summary>
    internal sealed class VolumeLock : IDisposable {

        private readonly List<SafeFileHandle> Handles = new List<SafeFileHandle>();

        private VolumeLock() { }

        // The ordinary drive list is best effort. For verified detach, also check Windows' partition
        // inventory for this specific virtual disk so an unavailable extent cannot hide a volume.
        internal static IList<Volume> GetVolumesForRemoval(string physicalPath) {
            var (optical, number) = ParseDevice(physicalPath);
            var volumes = Volume.GetVolumesOnPhysicalDrive(physicalPath);
            if (optical) {
                if (volumes.Count != 1 || volumes[0] == null) {
                    throw new IOException("Windows could not identify the ISO volume. Check its attachment before trying again.");
                }
                return volumes;
            }

            const string scope = @"\\.\root\Microsoft\Windows\Storage";
            var id = number.ToString(CultureInfo.InvariantCulture);
            int? count = null;
            using (var disks = new ManagementObjectSearcher(scope, "SELECT NumberOfPartitions FROM MSFT_Disk WHERE BusType = 15 AND Number = " + id))
            using (var rows = disks.Get()) {
                foreach (ManagementObject disk in rows) {
                    using (disk) {
                        if (count.HasValue || disk["NumberOfPartitions"] == null) { throw IncompleteInventory(); }
                        count = Convert.ToInt32(disk["NumberOfPartitions"], CultureInfo.InvariantCulture);
                    }
                }
            }
            if (!count.HasValue) { throw IncompleteInventory(); }
            var partitions = new List<(string GptType, string[] Paths)>();
            using (var query = new ManagementObjectSearcher(scope, "SELECT GptType, AccessPaths FROM MSFT_Partition WHERE DiskNumber = " + id))
            using (var rows = query.Get()) {
                foreach (ManagementObject partition in rows) {
                    using (partition) {
                        partitions.Add((partition["GptType"] as string, partition["AccessPaths"] as string[] ?? []));
                    }
                }
            }
            ValidateRemovalInventory(count.Value, partitions, volumes);
            return volumes;
        }

        internal static void ValidateRemovalInventory(int count, IList<(string GptType, string[] Paths)> partitions, IList<Volume> volumes) {
            var names = new HashSet<string>(volumes.Select(v => v.VolumeName), StringComparer.OrdinalIgnoreCase);
            if (partitions.Count != count || names.Count != volumes.Count) { throw IncompleteInventory(); }
            foreach (var (gptType, paths) in partitions) {
                if (paths.Length == 0 && Guid.TryParse(gptType, out var type)
                    && type == new Guid("e3c9e316-0b5c-4db8-817d-f92df00215ae")) { continue; } // MSR has no filesystem
                string volume = null;
                foreach (var path in paths) {
                    if (path?.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) != true) { continue; }
                    if (volume != null) { throw IncompleteInventory(); }
                    volume = path;
                }
                if (volume == null || !names.Remove(volume)) { throw IncompleteInventory(); }
            }
            if (names.Count != 0) { throw IncompleteInventory(); }
        }

        private static IOException IncompleteInventory() =>
            new IOException("Windows could not confirm every volume on this virtual disk. Keep the drive connected and check the disk in Windows.");

        private static (bool Optical, int Number) ParseDevice(string path) {
            const string cd = @"\\.\CdRom";
            const string disk = @"\\.\PhysicalDrive";
            bool optical = path?.StartsWith(cd, StringComparison.OrdinalIgnoreCase) == true;
            string prefix = optical ? cd : disk;
            if (path?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
                && int.TryParse(path.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && path.AsSpan(prefix.Length).SequenceEqual(number.ToString(CultureInfo.InvariantCulture))) {
                return (optical, number);
            }
            throw IncompleteInventory();
        }

        // An image can be reattached in another mode without changing its file identity.
        // Use the provider's live device path and query the current write protection.
        internal static bool IsRemovalReadOnly(string physicalPath) {
            var device = ParseDevice(physicalPath);
            if (device.Optical) { return true; } // Verified again on the volume handle before locking.
            using var disk = NativeMethods.CreateFile(physicalPath, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
            if (disk.IsInvalid) { throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not open the attached disk to check write protection."); }
            VerifyVolume(disk, device);
            const uint diskIsWritable = 0x00070024; // IOCTL_DISK_IS_WRITABLE
            int bytes = 0;
            var writable = NativeMethods.DeviceIoControl(disk, diskIsWritable, IntPtr.Zero, 0, IntPtr.Zero, 0, ref bytes, IntPtr.Zero);
            return IsWriteProtected(writable, Marshal.GetLastWin32Error());
        }

        internal static bool IsWriteProtected(bool writable, int error) {
            if (writable) { return false; }
            if (error == 19) { return true; } // ERROR_WRITE_PROTECT
            throw new Win32Exception(error, "Windows could not confirm the disk's write protection. Keep the drive connected.");
        }

        private static void VerifyVolume(SafeFileHandle volume, (bool Optical, int Number) expected) {
            // STORAGE_DEVICE_NUMBER contains device type, device number and partition number.
            const uint getDeviceNumber = 0x002d1080;
            var info = new uint[3];
            if (!NativeMethods.DeviceIoControl(volume, getDeviceNumber, IntPtr.Zero, 0, info, 12, out var bytes, IntPtr.Zero)
                || bytes != 12 || info[0] != (expected.Optical ? 2u : 7u) || info[1] != expected.Number) {
                throw IncompleteInventory();
            }
        }

        // The service and temporary maintenance mounts use the same checks. Hold every
        // volume lock through detach and require an explicit detached result afterwards.
        internal static void DetachVerified(Medo.IO.VirtualDisk disk, Action<IList<Volume>> checkVolumes = null) {
            var physicalPath = disk.GetAttachedPath();
            var readOnly = IsRemovalReadOnly(physicalPath);
            var volumes = GetVolumesForRemoval(physicalPath);
            checkVolumes?.Invoke(volumes);
            using (Acquire(volumes.Select(v => v.VolumeName).ToList(), volumes.Select(v => v.DriveLetter2 ?? v.VolumeName).ToList(),
                force: false, requireSafeRemoval: true, readOnly: readOnly, physicalPath: physicalPath)) {
                if (!string.Equals(physicalPath, disk.GetAttachedPath(), StringComparison.OrdinalIgnoreCase)
                    || readOnly != IsRemovalReadOnly(physicalPath)) {
                    throw new IOException("The virtual device changed during detach. Keep the drive connected.");
                }
                disk.Detach();
            }
            ConfirmDetached(disk.GetAttachedPath);
        }

        internal static void ConfirmDetached(Func<string> query) {
            try { query(); }
            catch (IOException) { return; } // Medo maps only ERROR_DEV_NOT_EXIST to IOException.
            throw new IOException("Windows still reports the image attached. Keep the drive connected and check the disk.");
        }

        /// <summary>
        /// Locks all given volumes (\\?\Volume{GUID}\ names).
        /// </summary>
        /// <param name="volumeNames">Volume GUID paths.</param>
        /// <param name="displayNames">Names used in error messages (same order).</param>
        /// <param name="force">If true, volumes that cannot be locked are still flushed and dismounted (open handles become invalid).</param>
        /// <param name="requireSafeRemoval">Reject missing volumes, force and unconfirmed flushes or dismounts before device removal.</param>
        /// <param name="readOnly">True only for a confirmed read-only attachment.</param>
        /// <param name="physicalPath">The path Windows returned for this attached virtual disk.</param>
        /// <exception cref="VolumeInUseException">Volume is in use and force is false.</exception>
        public static VolumeLock Acquire(IList<string> volumeNames, IList<string> displayNames, bool force,
                                         bool requireSafeRemoval = false, bool readOnly = false, string physicalPath = null) {
            if (requireSafeRemoval && force) { throw new InvalidOperationException("Safe removal never forces a detach."); }
            var device = requireSafeRemoval ? ParseDevice(physicalPath) : default;
            return AcquireCore(volumeNames, displayNames, force, requireSafeRemoval, readOnly,
                path => OpenVolume(path, requireSafeRemoval && readOnly), handle => {
                    if (requireSafeRemoval) { VerifyVolume(handle, device); }
                    return TryLock(handle);
                }, NativeMethods.FlushFileBuffers, handle => {
                    int bytes = 0;
                    return NativeMethods.DeviceIoControl(handle, NativeMethods.FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, ref bytes, IntPtr.Zero);
                }, VolumeUsage.Query);
        }

        internal static VolumeLock AcquireCore(IList<string> volumeNames, IList<string> displayNames, bool force,
                bool requireSafeRemoval, bool readOnly, Func<string, SafeFileHandle> open, Func<SafeFileHandle, bool> tryLock,
                Func<SafeFileHandle, bool> flush, Func<SafeFileHandle, bool> dismount,
                Func<SafeFileHandle, int[]> findUsers = null) {
            var result = new VolumeLock();
            var inUse = new List<string>();
            var users = new HashSet<int>();
            try {
                for (int i = 0; i < volumeNames.Count; i++) {
                    var handle = open(volumeNames[i]);
                    if (handle == null) {
                        if (requireSafeRemoval) { throw IncompleteInventory(); }
                        continue;
                    }
                    result.Handles.Add(handle);
                    if (!requireSafeRemoval) { flush(handle); } //legacy callers can include unformatted and write-protected volumes
                    if (!tryLock(handle) && (!force || requireSafeRemoval)) {
                        inUse.Add(displayNames[i]);
                        if (findUsers != null) { users.UnionWith(findUsers(handle)); }
                    }
                }
                if (inUse.Count > 0) { throw new VolumeInUseException(inUse, users.Take(32).ToArray()); }
                // Check all locks before flushing. Hold them through the detach so another writer
                // cannot invalidate the flush. Never dismount any volume after a failed flush.
                if (requireSafeRemoval && !readOnly) {
                    foreach (var handle in result.Handles) {
                        if (!flush(handle)) { throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not flush the virtual disk. Keep the drive connected."); }
                    }
                }
                foreach (var handle in result.Handles) {
                    if (!dismount(handle) && requireSafeRemoval) { throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not dismount a volume. Keep the drive connected."); }
                }
                return result;
            } catch {
                result.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Returns display names of volumes that have open files. Does not keep any lock.
        /// </summary>
        public static IList<string> FindInUse(IList<string> volumeNames, IList<string> displayNames) {
            var inUse = new List<string>();
            for (int i = 0; i < volumeNames.Count; i++) {
                using (var handle = OpenVolume(volumeNames[i])) {
                    if (handle == null) { continue; }
                    if (TryLock(handle)) {
                        int bytes = 0;
                        NativeMethods.DeviceIoControl(handle, NativeMethods.FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, ref bytes, IntPtr.Zero);
                    } else {
                        inUse.Add(displayNames[i]);
                    }
                }
            }
            return inUse;
        }

        private static SafeFileHandle OpenVolume(string volumeName, bool readOnly = false) {
            var path = volumeName.TrimEnd('\\');
            var access = NativeMethods.GENERIC_READ | (readOnly ? 0 : NativeMethods.GENERIC_WRITE);
            var handle = NativeMethods.CreateFile(path, access, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE, IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if ((error == 2) || (error == 3) || (error == 21)) { return null; } //not found / not ready
                if (error == 19) { return null; } //write-protected (read-only attach): nothing buffered that could be lost
                throw new Win32Exception(error);
            }
            return handle;
        }

        private static bool TryLock(SafeFileHandle handle) {
            for (int attempt = 0; attempt < 10; attempt++) { //Explorer, indexer and AV scanners hold short-lived handles
                int bytes = 0;
                if (NativeMethods.DeviceIoControl(handle, NativeMethods.FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, ref bytes, IntPtr.Zero)) { return true; }
                Thread.Sleep(200);
            }
            return false;
        }

        public void Dispose() {
            foreach (var handle in this.Handles) { handle.Dispose(); } //closing the handle releases the lock
            this.Handles.Clear();
        }


        private static class NativeMethods {
            public const uint GENERIC_READ = 0x80000000;
            public const uint GENERIC_WRITE = 0x40000000;
            public const uint FILE_SHARE_READ = 0x1;
            public const uint FILE_SHARE_WRITE = 0x2;
            public const uint OPEN_EXISTING = 3;
            public const uint FSCTL_LOCK_VOLUME = 0x00090018;
            public const uint FSCTL_UNLOCK_VOLUME = 0x0009001C;
            public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, int nInBufferSize, IntPtr lpOutBuffer, int nOutBufferSize, ref int lpBytesReturned, IntPtr lpOverlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, int nInBufferSize, [Out] uint[] lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool FlushFileBuffers(SafeFileHandle hFile);
        }

    }
}
