using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Permissions;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VhdAttachCommon {

    [DebuggerDisplay("{VolumeName} at {DriveLetter3}")]
    internal class Volume {

        internal Volume(string volumeName) {
            this.VolumeName = volumeName;
        }

        public string VolumeName { get; private set; }

        private string VolumeNameWithoutSlash {
            get {
                return RemoveLastBackslash(this.VolumeName);
            }
        }

        /// <summary>
        /// Returns drive letter with colon (:) and trailing backslash (\).
        /// </summary>
        public string DriveLetter3 {
            get {
                try {
                    foreach (var path in GetAccessPaths(this.VolumeName)) {
                        if (path.Length == 3 && path[1] == ':') { return path; }
                    }
                } catch (Win32Exception) { } // Display is best effort. Detach checks the full list independently.
                return null;
            }
        }

        // Windows returns a MULTI_SZ. StringBuilder would stop at the first mount point.
        internal static IList<string> GetAccessPaths(string volumeName) {
            var paths = new char[512];
            while (true) {
                if (NativeMethods.GetVolumePathNamesForVolumeName(volumeName, paths, paths.Length, out var length)) {
                    return ParseAccessPaths(paths, length);
                }
                var error = Marshal.GetLastWin32Error();
                if (error != 234 || length <= paths.Length) { // ERROR_MORE_DATA
                    throw new Win32Exception(error, "Windows could not identify all drive letters and folder mounts for " + volumeName);
                }
                paths = new char[length];
            }
        }

        internal static string[] ParseAccessPaths(char[] paths, int length) =>
            new string(paths, 0, length).Split('\0', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>
        /// Returns drive letter with colon (:) but without trailing backslash (\).
        /// </summary>
        public string DriveLetter2 {
            get {
                var letter = this.DriveLetter3;
                return (letter != null) ? letter.Substring(0, 2) : null;
            }
        }

        /// <exception cref="InvalidOperationException">The new letter is already in use; the current letter is kept.</exception>
        public void ChangeLetter(string newLetter) {
            var letter = ParseDriveLetter(newLetter);
            if (letter == null) { throw new ArgumentOutOfRangeException(nameof(newLetter), "Drive letter expected."); }
            var oldLetter = this.DriveLetter3;
            if (letter == oldLetter) { return; } //nothing to do
            if (IsLetterInUse(letter[0])) {
                throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, "Drive letter {0} is already in use.", letter.Substring(0, 2)));
            }

            this.RemoveLetter();
            if (NativeMethods.SetVolumeMountPoint(letter, this.VolumeName) == false) {
                var error = new Win32Exception();
                if (oldLetter != null) { NativeMethods.SetVolumeMountPoint(oldLetter, this.VolumeName); } //keep the volume reachable
                throw error;
            }
        }

        /// <summary>
        /// True if the drive letter exists in this process's view: global drives plus this logon session's own
        /// (mapped network and subst drives). The service sees only global drives.
        /// </summary>
        public static bool IsLetterInUse(char letter) {
            return NativeMethods.QueryDosDevice(letter + ":", new StringBuilder(1024), 1024) > 0;
        }

        public void RemoveLetter() {
            if (this.DriveLetter3 != null) {
                if (NativeMethods.DeleteVolumeMountPoint(this.DriveLetter3) == false) {
                    throw new Win32Exception();
                }
            }
        }

        /// <summary>
        /// Mounts volume into an empty NTFS folder (e.g. C:\Mounts\Data).
        /// </summary>
        /// <param name="folder">Existing empty folder on an NTFS/ReFS volume.</param>
        public void AddMountFolder(string folder) {
            if (string.IsNullOrEmpty(folder)) { throw new ArgumentNullException(nameof(folder)); }
            var mountPoint = folder.EndsWith("\\", StringComparison.Ordinal) ? folder : folder + "\\";
            if (!System.IO.Directory.Exists(mountPoint)) { throw new System.IO.DirectoryNotFoundException(string.Format(CultureInfo.InvariantCulture, "Mount folder \"{0}\" does not exist.", folder)); }
            if (System.IO.Directory.GetFileSystemEntries(mountPoint).Length > 0) {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Mount folder \"{0}\" is not empty.", folder));
            }
            if (NativeMethods.SetVolumeMountPoint(mountPoint, this.VolumeName) == false) {
                throw new Win32Exception();
            }
        }


        private int? _physicalDriveNumber;
        public int? PhysicalDriveNumber {
            get {
                FillExtentInfo();
                return this._physicalDriveNumber;
            }
        }

        private long? _physicalDriveExtentOffset;
        public long? PhysicalDriveExtentOffset {
            get {
                FillExtentInfo();
                return this._physicalDriveExtentOffset;
            }
        }

        private long? _physicalDriveExtentLength;
        public long? PhysicalDriveExtentLength {
            get {
                FillExtentInfo();
                return this._physicalDriveExtentLength;
            }
        }


        private bool _hasExtentInfo = false;
        private void FillExtentInfo() {
            if (_hasExtentInfo) { return; }

            int diskNumber;
            long startingOffset;
            long extentLength;
            if (GetExtentInfo(this.VolumeNameWithoutSlash, out diskNumber, out startingOffset, out extentLength)) {
                this._physicalDriveNumber = diskNumber;
                this._physicalDriveExtentOffset = startingOffset;
                this._physicalDriveExtentLength = extentLength;
            }

            _hasExtentInfo = true;
        }

        private static bool GetExtentInfo(string volumeNameWithoutSlash, out int diskNumber, out long startingOffset, out long extentLength) {
            using (var volumeHandle = NativeMethods.CreateFile(volumeNameWithoutSlash, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE, IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero)) {
                if (volumeHandle.IsInvalid == false) {
                    var de = new NativeMethods.VOLUME_DISK_EXTENTS();
                    int bytesReturned = 0;
                    if (NativeMethods.DeviceIoControl(volumeHandle, NativeMethods.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, IntPtr.Zero, 0, ref de, Marshal.SizeOf(de), ref bytesReturned, IntPtr.Zero)) {
                        // Never treat the first extent of a spanned volume as its entire device.
                        // Verified detach cross-checks this list against every partition.
                        if (de.NumberOfDiskExtents == 1 && bytesReturned == Marshal.SizeOf(de)) {
                            diskNumber = de.Extents.DiskNumber;
                            startingOffset = de.Extents.StartingOffset;
                            extentLength = de.Extents.ExtentLength;
                            return true;
                        }
                    }
                }
            }

            diskNumber = 0;
            startingOffset = 0;
            extentLength = 0;
            return false;
        }


        public static Volume GetFromLetter(string driveLetter) {
            if (driveLetter == null) { throw new ArgumentNullException("driveLetter", "Argument cannot be null."); }
            driveLetter = ParseDriveLetter(driveLetter);
            if (driveLetter == null) { throw new ArgumentOutOfRangeException("driveLetter", "Drive letter expected."); }

            StringBuilder volumeName = new StringBuilder(50);
            if (NativeMethods.GetVolumeNameForVolumeMountPoint(driveLetter, volumeName, volumeName.Capacity)) {
                return new Volume(volumeName.ToString());
            } else {
                return null;
            }
        }


        public static IList<Volume> GetVolumesOnPhysicalDrive(string physicalDrive) {
            int driveNumber;
            if ((physicalDrive != null) && physicalDrive.StartsWith(@"\\.\PHYSICALDRIVE", StringComparison.InvariantCultureIgnoreCase) && int.TryParse(physicalDrive.Substring(17), NumberStyles.Integer, CultureInfo.InvariantCulture, out driveNumber)) {
                return GetVolumesOnPhysicalDrive(driveNumber);
            } else if ((physicalDrive != null) && physicalDrive.StartsWith(@"\\.\CDROM", StringComparison.InvariantCultureIgnoreCase) && int.TryParse(physicalDrive.Substring(9), NumberStyles.Integer, CultureInfo.InvariantCulture, out driveNumber)) {
                return GetVolumesOnCdDrive(driveNumber);
            } else {
                return new List<Volume>().AsReadOnly();
            }
        }

        public static IList<Volume> GetVolumesOnPhysicalDrive(int driveNumber) {
            var volumes = new List<Volume>();

            var sb = new StringBuilder(50);
            using (var volumeSearchHandle = NativeMethods.FindFirstVolume(sb, sb.Capacity)) {
                if (volumeSearchHandle.IsInvalid == false) {
                    do {
                        var volume = new Volume(sb.ToString());
                        if (volume.PhysicalDriveNumber == driveNumber) {
                            volumes.Add(volume);
                        }
                    } while (NativeMethods.FindNextVolume(volumeSearchHandle, sb, sb.Capacity));
                }
            }

            volumes.Sort(
                delegate(Volume volume1, Volume volume2) {
                    if ((volume1.PhysicalDriveExtentOffset ?? -1) < (volume2.PhysicalDriveExtentOffset ?? -1)) {
                        return -1;
                    } else if ((volume1.PhysicalDriveExtentOffset ?? -1) > (volume2.PhysicalDriveExtentOffset ?? -1)) {
                        return +1;
                    } else {
                        return 0;
                    }
                }
            );

            return volumes.AsReadOnly();
        }

        public static IList<Volume> GetVolumesOnCdDrive(int driveNumber) {
            var volumes = new List<Volume>();
            // An ISO can have no drive letter. Resolve the volume GUID directly, then
            // verified detach checks the live device number again on the lock handle.
            var name = new StringBuilder(50);
            using var search = NativeMethods.FindFirstVolume(name, name.Capacity);
            if (!search.IsInvalid) {
                var device = new StringBuilder(1024);
                do {
                    var path = name.ToString();
                    if (IsOpticalVolume(path, driveNumber, alias =>
                        NativeMethods.QueryDosDevice(alias, device, device.Capacity) > 0 ? device.ToString() : null)) {
                        volumes.Add(new Volume(path));
                    }
                } while (NativeMethods.FindNextVolume(search, name, name.Capacity));
            }
            return volumes.AsReadOnly();
        }

        internal static bool IsOpticalVolume(string path, int number, Func<string, string> query) =>
            path.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) && path.EndsWith(@"}\", StringComparison.Ordinal)
            && string.Equals(query(path[4..^1]), @"\Device\CdRom" + number.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);


        private static string ParseDriveLetter(string driveLetter) {
            if (driveLetter == null) { return null; }
            driveLetter = driveLetter.Trim().ToUpperInvariant();
            if (!(driveLetter.EndsWith("\\", StringComparison.Ordinal))) { driveLetter += "\\"; }
            if ((driveLetter.Length != 3) || (driveLetter[0] < 'A') || (driveLetter[0] > 'Z') || (driveLetter[1] != ':') || (driveLetter[2] != '\\')) { return null; }
            return driveLetter;
        }

        private static string RemoveLastBackslash(string text) {
            if (text.EndsWith("\\", StringComparison.Ordinal)) {
                return text.Remove(text.Length - 1);
            } else {
                return text;
            }
        }


        private static class NativeMethods {

            public const UInt32 FILE_SHARE_READ = 0x1;
            public const UInt32 FILE_SHARE_WRITE = 0x2;
            public const UInt32 OPEN_EXISTING = 0x3;
            public const UInt32 IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;


            [StructLayout(LayoutKind.Sequential)]
            public struct DISK_EXTENT {
                public Int32 DiskNumber;
                public Int64 StartingOffset;
                public Int64 ExtentLength;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct VOLUME_DISK_EXTENTS {
                public Int32 NumberOfDiskExtents;
                public DISK_EXTENT Extents;
            }


            [DllImportAttribute("kernel32.dll", EntryPoint = "DeleteVolumeMountPointW", SetLastError = true)]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            public static extern Boolean DeleteVolumeMountPoint([InAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] String lpszVolumeMountPoint);

            [DllImportAttribute("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true)]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            public static extern Boolean GetVolumeNameForVolumeMountPoint([InAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] String lpszVolumeMountPoint, [OutAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] StringBuilder lpszVolumeName, Int32 cchBufferLength);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            public static extern bool GetVolumePathNamesForVolumeName(string volumeName, [Out] char[] paths, int capacity, out int length);

            [DllImportAttribute("kernel32.dll", EntryPoint = "SetVolumeMountPointW", SetLastError = true)]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            public static extern Boolean SetVolumeMountPoint([InAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] String lpszVolumeMountPoint, [InAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] String lpszVolumeName);


            [DllImportAttribute("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true)]
            public static extern VolumeSafeHandle CreateFile([InAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] String lpFileName, UInt32 dwDesiredAccess, UInt32 dwShareMode, [InAttribute()] IntPtr lpSecurityAttributes, UInt32 dwCreationDisposition, UInt32 dwFlagsAndAttributes, [InAttribute()] IntPtr hTemplateFile);

            [DllImportAttribute("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            public static extern bool DeviceIoControl([InAttribute()] VolumeSafeHandle hDevice, UInt32 dwIoControlCode, [InAttribute()] IntPtr lpInBuffer, Int32 nInBufferSize, ref VOLUME_DISK_EXTENTS lpOutBuffer, Int32 nOutBufferSize, ref Int32 lpBytesReturned, IntPtr lpOverlapped);


            [DllImportAttribute("kernel32.dll", EntryPoint = "FindFirstVolumeW", SetLastError = true)]
            public static extern SearchSafeHandle FindFirstVolume([OutAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] StringBuilder lpszVolumeName, Int32 cchBufferLength);

            [DllImportAttribute("kernel32.dll", EntryPoint = "FindNextVolumeW", SetLastError = true)]
            [return: MarshalAsAttribute(UnmanagedType.Bool)]
            public static extern Boolean FindNextVolume(SearchSafeHandle hFindVolume, [OutAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] StringBuilder lpszVolumeName, Int32 cchBufferLength);


            [DllImportAttribute("kernel32.dll", EntryPoint = "QueryDosDeviceW", SetLastError = true)]
            public static extern Int32 QueryDosDevice([InAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] String lpDeviceName, [OutAttribute()] [MarshalAsAttribute(UnmanagedType.LPWStr)] StringBuilder lpTargetPath, Int32 ucchMax);


            #region SafeHandles

            [SecurityPermission(SecurityAction.Demand)]
            public class VolumeSafeHandle : SafeHandleMinusOneIsInvalid {

                public VolumeSafeHandle()
                    : base(true) { }


                protected override bool ReleaseHandle() {
                    return CloseHandle(this.handle);
                }

                public override string ToString() {
                    return this.handle.ToString();
                }

                [DllImportAttribute("kernel32.dll", SetLastError = true)]
                [return: MarshalAsAttribute(UnmanagedType.Bool)]
                public static extern Boolean CloseHandle(IntPtr hObject);

            }

            [SecurityPermission(SecurityAction.Demand)]
            public class SearchSafeHandle : SafeHandleMinusOneIsInvalid {

                public SearchSafeHandle()
                    : base(true) { }


                protected override bool ReleaseHandle() {
                    return FindVolumeClose(this.handle);
                }

                public override string ToString() {
                    return this.handle.ToString();
                }

                [DllImportAttribute("kernel32.dll", EntryPoint = "FindVolumeClose")]
                [return: MarshalAsAttribute(UnmanagedType.Bool)]
                public static extern bool FindVolumeClose([InAttribute()] IntPtr hFindVolume);

            }

            #endregion

        }

    }
}
