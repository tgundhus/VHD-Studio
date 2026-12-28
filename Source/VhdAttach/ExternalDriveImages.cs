using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VhdAttach.Storage;

namespace VhdAttach {
    // Enumerate the mounted devices, including CD/DVD images, then ask Windows
    // which host volume each comes from. A drive-letter prefix cannot answer
    // that question for mounted folders or volumes with multiple access paths.
    internal static class ExternalDriveImages {
        internal sealed record Attachment(string Volume, string RelativePath, bool IsParent) {
            public bool ReadOnly { get; init; }
        }

        internal static Attachment[] Attached() {
            var result = new List<Attachment>();
            foreach (var device in AttachedDevices()) {
                result.AddRange(LocalDependencies(device));
            }
            return result.ToArray();
        }

        internal static List<Attachment> LocalDependencies(string device) {
            if (!IsNumberedDevice(device, @"\\.\PhysicalDrive") && !IsNumberedDevice(device, @"\\.\CDROM")) {
                throw new IOException("Windows returned an unknown virtual device. Check mounted images before removing this drive.");
            }
            using var handle = Native.CreateFileW(device, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            if (handle.IsInvalid) { throw new Win32Exception(); }
            var result = new List<Attachment>();
            ReadDependencies(handle, result);
            return result;
        }

        private static bool IsNumberedDevice(string device, string prefix) =>
            device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(device.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _);

        internal static string[] AttachedDevices() {
            var data = new char[2048];
            while (true) {
                int bytes = data.Length * sizeof(char);
                var status = Native.GetAllAttachedVirtualDiskPhysicalPaths(ref bytes, data);
                if (status == 122 && bytes > data.Length * 2 && bytes % 2 == 0 && bytes <= 1024 * 1024) { data = new char[bytes / 2]; continue; }
                if (status != 0) { throw new Win32Exception(status, "Could not enumerate mounted disk images. Refresh and try again."); }
                if (bytes < 0 || bytes > data.Length * 2 || bytes % 2 != 0) { throw new IOException("Windows returned an invalid device list."); }
                return new string(data, 0, bytes / 2).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            }
        }

        private static void ReadDependencies(SafeFileHandle handle, List<Attachment> result) {
            int size = 4096;
            while (true) {
                var buffer = Marshal.AllocHGlobal(size);
                try {
                    Marshal.WriteInt32(buffer, 2); // STORAGE_DEPENDENCY_INFO_VERSION_2
                    Marshal.WriteInt32(buffer, 4, 0);
                    const uint hostVolumesOnDiskHandle = 1 | 2;
                    int status = Native.GetStorageDependencyInformation(handle, hostVolumesOnDiskHandle, size, buffer, out int used);
                    if (status == 122 && used > size && used <= 1024 * 1024) { size = used; continue; }
                    if (status != 0) { throw new Win32Exception(status, "Could not identify the volume hosting a mounted image. Check the attached images and try again."); }
                    var count = Marshal.ReadInt32(buffer, 4);
                    var stride = Marshal.SizeOf<Dependency>();
                    if (used < 8 || used > size || count <= 0 || count > (used - 8) / stride) {
                        throw new IOException("Windows could not confirm all image dependencies.");
                    }
                    for (int i = 0; i < count; i++) {
                        var entry = Marshal.PtrToStructure<Dependency>(buffer + 8 + stride * i);
                        if ((entry.Flags & 8) != 0) { continue; } // DEPENDENT_DISK_FLAG_REMOTE
                        var volume = ReadString(entry.HostVolume, buffer, used);
                        var relative = ReadString(entry.RelativePath, buffer, used);
                        if (!volume.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || !volume.TrimEnd('\\').EndsWith('}')
                            || string.IsNullOrWhiteSpace(relative)) {
                            throw new IOException("Windows could not identify a mounted image's local host path.");
                        }
                        result.Add(new Attachment(volume.TrimEnd('\\') + @"\", relative.TrimStart('\\'), (entry.Flags & 0x100) != 0) {
                            ReadOnly = (entry.Flags & 4) != 0,
                        });
                    }
                    return;
                } finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        private static string ReadString(IntPtr pointer, IntPtr start, int used) {
            long offset = pointer.ToInt64() - start.ToInt64();
            if (offset < 8 || offset >= used || offset % 2 != 0) { throw new IOException("Windows returned an invalid image path."); }
            for (int i = 0; i + 2 <= used - offset; i += 2) {
                if (Marshal.ReadInt16(pointer, i) == 0) { return Marshal.PtrToStringUni(pointer, i / 2); }
            }
            throw new IOException("Windows returned an incomplete image path.");
        }

        internal static string ResolvePath(PartitionInfo partition, string relative) {
            var root = partition.AccessPaths.FirstOrDefault(p => p.Length == 3 && p[1] == ':' && p[2] == '\\');
            if (root == null) {
                throw new IOException("An image is mounted from a volume without a direct drive letter. Detach it first, then refresh.\n" + relative);
            }
            if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || Path.IsPathRooted(relative)
                || relative.Split('\\', '/').Any(p => p is "" or "." or "..")
                || Path.GetExtension(relative).ToLowerInvariant() is not (".vhd" or ".vhdx" or ".avhd" or ".avhdx" or ".iso" or ".vsux")) {
                throw new IOException("The USB volume hosts an unsupported disk image. Detach it first, then refresh.\n" + relative);
            }
            return Path.GetFullPath(relative, root);
        }

        // STORAGE_DEPENDENCY_INFO_TYPE_2. The string pointers live only until
        // the native response buffer is released.
        [StructLayout(LayoutKind.Sequential)]
        private struct Dependency {
            internal uint Flags, ProviderFlags, DeviceId;
            internal Guid Vendor;
            internal uint AncestorLevel;
            internal IntPtr DeviceName, HostVolume, DependentVolume, RelativePath;
        }

        private static class Native {
            [DllImport("virtdisk.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            internal static extern int GetAllAttachedVirtualDiskPhysicalPaths(ref int size, [Out] char[] paths);
            [DllImport("virtdisk.dll", ExactSpelling = true)]
            internal static extern int GetStorageDependencyInformation(SafeFileHandle handle, uint flags, int size, IntPtr info, out int used);
            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);
        }
    }
}
