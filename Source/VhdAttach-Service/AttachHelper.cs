using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using VhdAttachCommon;

namespace VhdAttachService {

    /// <summary>
    /// Attach/detach logic shared by interactive requests (pipe) and auto-attach at boot.
    /// </summary>
    internal static class AttachHelper {

        /// <summary>
        /// Boot cannot obtain consent to repair an image or authorize a replacement. Return a
        /// skip reason in those cases. Transient failures still follow the normal boot retry policy.
        /// </summary>
        internal static bool TryAutoAttach(FileWithOptions file, out string skipReason, Func<bool> stillConfigured = null) {
            using var service = PipeCaller.ForService();
            try {
                Attach(file, service, autoAttach: true, stillConfigured: stillConfigured);
                skipReason = null;
                return true;
            } catch (Exception ex) when (ex is LogReplayRequiredException or InterruptedSessionException or ImageChangedException) {
                skipReason = ex.Message;
                return false;
            }
        }

        private static ImageChangedException AutoAttachChanged(FileWithOptions file) {
            var reason = file.NeedsIdentityConfirmation ? "has no confirmed identity" : "does not match the confirmed image";
            return new ImageChangedException($"\"{Path.GetFileName(file.FileName)}\" {reason}. Check the drive and image, then use Confirm image in Options to allow auto-mount.");
        }

        // Old clients may omit the identity. Neither an omitted nor a supplied token may
        // silently replace a saved binding, even when another option on the row changes.
        internal static void PrepareAutoAttachEntry(FileWithOptions file, FileWithOptions saved, PipeCaller caller, bool requireIdentity = false) {
            VsuxGuard.RefuseOrdinaryRoute(file.FileName);
            var displayed = file.AutoAttachIdentity;
            if (saved != null && !file.ConfirmIdentity) {
                if ((requireIdentity || displayed != null) && displayed != saved.AutoAttachIdentity) { throw AutoAttachChanged(file); }
                file.AutoAttachIdentity = saved.AutoAttachIdentity;
                if (string.Equals(file.ToString(), saved.ToString(), StringComparison.OrdinalIgnoreCase)) { return; }
                if (saved.NeedsIdentityConfirmation) { throw AutoAttachChanged(saved); }
            }

            if (file.FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) { file.ReadOnly = true; }
            using var guard = caller.GuardFile(file.FileName, file.ReadOnly ? FileAccess.Read : FileAccess.ReadWrite, strictPaths: true);
            if (!string.IsNullOrEmpty(file.MountFolder)) { using (caller.GuardMountFolder(file.MountFolder)) { } }
            if (file.IsNetworkPath) {
                file.AutoAttachIdentity = null;
            } else {
                var expected = file.ConfirmIdentity || saved == null ? displayed : saved.AutoAttachIdentity;
                if ((requireIdentity || file.ConfirmIdentity) && string.IsNullOrEmpty(expected)) { throw AutoAttachChanged(file); }
                var actual = caller.RunAsCaller(file.ReadAutoAttachIdentity);
                if (actual == null || (expected != null && expected != actual)) { throw AutoAttachChanged(file); }
                file.AutoAttachIdentity = actual;
            }
            file.ConfirmIdentity = false;
        }

        /// <param name="caller">User on whose behalf the service acts; PipeCaller.ForService() for boot-time auto-attach.</param>
        /// <param name="autoAttach">Require a saved local identity and refuse hard-linked files at boot.</param>
        /// <param name="avoidLetters">Drive letters the user uses for network or subst drives (see DriveLetterMemory).</param>
        /// <param name="refuseLogReplay">Refuse a pending VHDX log rather than replaying it during a writable attach.</param>
        /// <returns>Drive letter notices for the user (see DriveLetterMemory.Apply); empty if none.</returns>
        public static string Attach(FileWithOptions file, PipeCaller caller, bool initializeDisk = false, bool autoAttach = false, ISet<char> avoidLetters = null, bool refuseLogReplay = false, Guid? expectedImageId = null, Func<bool> stillConfigured = null) {
            VsuxGuard.RefuseOrdinaryRoute(file.FileName);
            if (!File.Exists(file.FileName)) {
                var missing = file.FileName;
                if (missing.StartsWith(@"\\", StringComparison.Ordinal)) {
                    throw new FileNotFoundException(string.Format("Network file \"{0}\" is not reachable by the service. The service runs as Local System; give the computer account access to the share or change the service log-on account.", missing), missing);
                }
                throw new FileNotFoundException(string.Format("File \"{0}\" was not found.", missing), missing);
            }
            using (var fileGuard = caller.GuardFile(file.FileName, (file.ReadOnly && !initializeDisk) ? FileAccess.Read : FileAccess.ReadWrite, strictPaths: autoAttach))
            using (var folderGuard = string.IsNullOrEmpty(file.MountFolder) ? null : caller.GuardMountFolder(file.MountFolder)) {
                return AttachPinned(file, fileGuard?.FinalPath ?? file.FileName, folderGuard?.FinalPath, initializeDisk, caller, avoidLetters ?? new HashSet<char>(), refuseLogReplay || autoAttach, expectedImageId, autoAttach && !file.IsNetworkPath, stillConfigured);
            }
        }

        private static string AttachPinned(FileWithOptions file, string path, string mountFolder, bool initializeDisk, PipeCaller caller, ISet<char> avoidLetters, bool refuseLogReplay, Guid? expectedImageId, bool checkStartupIdentity, Func<bool> stillConfigured) {
            if (!File.Exists(path)) {
                if (path.StartsWith(@"\\", StringComparison.Ordinal)) {
                    throw new FileNotFoundException(string.Format("Network file \"{0}\" is not reachable by the service. The service runs as Local System; give the computer account access to the share or change the service log-on account.", path), path);
                }
                throw new FileNotFoundException(string.Format("File \"{0}\" was not found.", path), path);
            }

            // Attribute-only path checks cannot prevent replacement. Hold a real read handle
            // without delete sharing from the log check through the provider open.
            using var pin = checkStartupIdentity ? File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
            var identity = pin != null ? PathGuard.GetIdentity(pin) : default;
            if (pin != null && !file.NeedsIdentityConfirmation && !file.MatchesAutoAttachFile(identity)) { throw AutoAttachChanged(file); }
            var session = ImageSession.ForImage(path);
            session?.RequireReadOnly(file.ReadOnly && !initializeDisk);
            if ((refuseLogReplay || expectedImageId.HasValue || StrictSafety.Enabled || session != null) && VirtualDiskImage.IsVhdx(path)) {
                // The best-effort UI probe treats a busy or unreadable header as unknown. Never
                // turn that into permission to open the image for writing on a guarded request.
                var header = VhdxHeader.Read(path, denyWriters: true)
                    ?? throw new InvalidDataException("A valid VHDX header could not be verified. Attachment stopped before log replay.");
                if (header.HasPendingLog) {
                    throw new LogReplayRequiredException("The VHDX has a pending log. Open it in VHD Studio and use Maintenance → Repair → Replay log with a verified backup. No log replay was performed.");
                }
            } else if (VhdxHeader.NeedsLogReplay(path)) { //legacy writable attach requests
                if (file.ReadOnly) { //a read-only request must never write to the file
                    throw new InvalidOperationException(string.Format("\"{0}\" was not closed cleanly and its log must be replayed before it can be attached. Read-only attach does not change the file; use Maintenance → Repair → Replay log (takes a backup first) or attach it read/write.", Path.GetFileName(path)));
                }
                Trace.TraceInformation("Replaying VHDX log for \"" + path + "\".");
                AuditLog.Started("Replay log (attach)", path);
                try {
                    caller.RunAsCaller(() => VirtualDiskImage.ReplayLog(path)); //caller must be able to write the file
                    AuditLog.Succeeded("Replay log (attach)", path);
                } catch (Exception ex) {
                    AuditLog.Failed("Replay log (attach)", path, ex);
                    throw new InvalidOperationException(string.Format("\"{0}\" was not closed cleanly and its log could not be replayed: {1}", Path.GetFileName(path), ex.Message), ex);
                }
            }

            if (pin != null) {
                // Give a pending log priority over an unconfirmed legacy entry.
                if (file.NeedsIdentityConfirmation) { throw AutoAttachChanged(file); }
                expectedImageId = FileWithOptions.ReadAutoAttachDiskId(path);
                if (file.AutoAttachIdentity != FileWithOptions.AutoAttachToken(identity, expectedImageId)
                    || PathGuard.GetIdentity(path) != identity) { throw AutoAttachChanged(file); }
            }

            var wantsLetters = !initializeDisk && (mountFolder == null) && !file.NoDriveLetter;
            string diskPath = null;
            using (var disk = new Medo.IO.VirtualDisk(path)) {
                var access = Medo.IO.VirtualDiskAccessMask.All;
                var options = Medo.IO.VirtualDiskAttachOptions.PermanentLifetime;
                if (file.ReadOnly) {
                    if (!initializeDisk) { access = Medo.IO.VirtualDiskAccessMask.AttachReadOnly | Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach; }
                    options |= Medo.IO.VirtualDiskAttachOptions.ReadOnly;
                }
                if (file.NoDriveLetter || (mountFolder != null)) { options |= Medo.IO.VirtualDiskAttachOptions.NoDriveLetter; }

                RequireCurrentSettings(stillConfigured);
                try { //opened with the caller's token: Windows binds the handle to a file the caller may access (no path race)
                    caller.RunAsCaller(() => disk.Open(access));
                } catch (IOException ex) when (!file.ReadOnly && ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)) {
                    throw new IOException(string.Format("\"{0}\" has the read-only attribute (for example a protected differencing parent). Attach it read-only, or clear the attribute deliberately.", Path.GetFileName(path)), ex);
                }
                ValidateIdentifier(disk, expectedImageId);
                WithCurrentSettings(stillConfigured, () => {
                    session?.Begin(path, file.ReadOnly && !initializeDisk);
                    disk.Attach(options);
                });
                try {
                    if (initializeDisk || (mountFolder != null) || wantsLetters) { diskPath = disk.GetAttachedPath(); }
                    if (initializeDisk) { DiskIO.InitializeDisk(diskPath); } //refuses anything that is not blank
                    if (mountFolder != null) { MountFirstVolume(disk, diskPath, mountFolder, stillConfigured); }
                } catch (Exception error) when (mountFolder != null && stillConfigured != null) {
                    // A permanent attach already completed. A generic retry would risk
                    // remounting a disk that the user explicitly detached in the meantime.
                    throw new StartupFolderException(mountFolder, error);
                }
            }

            if (wantsLetters && (diskPath != null)) {
                try {
                    return DriveLetterMemory.Apply(path, diskPath, avoidLetters);
                } catch (Exception ex) { //the disk is attached; a drive letter problem must not turn that into a failure
                    Trace.TraceWarning("Drive letters of \"" + path + "\" were not checked: " + ex.Message);
                }
            }
            return "";
        }

        /// <summary>
        /// Detaches after flushing, locking and dismounting every volume of the disk, so no buffered write is lost.
        /// </summary>
        /// <param name="force">Detach even if files are open (unsaved data in open files is lost).</param>
        /// <exception cref="VolumeInUseException">Files are open and force is false.</exception>
        /// <remarks>
        /// A disk attached read/write can only be detached by users with write access to its file;
        /// detaching while files are open (force) is reserved for administrators.
        /// </remarks>
        public static void Detach(string path, bool force, PipeCaller caller, Guid? expectedImageId = null, PathGuard.FileIdentity? removalIdentity = null) {
            VsuxGuard.RefuseOrdinaryRoute(path);
            if (force) { caller.DemandAdministrator("Detaching a disk with open files"); }
            var normalized = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : PathGuard.GetLongPath(Path.GetFullPath(path));
            var attached = GetAttachedImages().FirstOrDefault(i => string.Equals(i.Location, normalized, StringComparison.OrdinalIgnoreCase) || string.Equals(i.Location, path, StringComparison.OrdinalIgnoreCase));
            var access = ((attached != null) && !attached.IsReadOnly) ? FileAccess.ReadWrite : FileAccess.Read;
            using (var guard = caller.GuardFile(path, access)) {
                var selected = guard?.FinalPath ?? path;
                using var pin = removalIdentity.HasValue ? File.OpenHandle(selected, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
                if (pin != null && (guard == null || PathGuard.GetIdentity(pin) != removalIdentity.Value)) {
                    throw new ImageChangedException("The selected image changed. Refresh before removing the drive.");
                }
                var session = ImageSession.ForDetach(selected, out var verifySession);
                DetachWithPolicy(force, removalIdentity.HasValue || expectedImageId.HasValue || StrictSafety.Enabled, verifySession,
                    verify => DetachPinned(selected, caller, access, expectedImageId, verify),
                    () => session?.Complete(selected));
            }
        }

        internal static void DetachWithPolicy(bool force, bool requireVerification, bool verifySession, Action<bool> detach, Action completeSession) {
            if (force && requireVerification) {
                throw new InvalidOperationException("Forced detach is disabled. Close files on the disk and try again.");
            }
            // Every normal detach, including automation and untracked local images, must be
            // verified. Explicit administrator force never clears an interrupted-session marker.
            detach(!force);
            if (!force && verifySession) { completeSession(); }
        }

        private static void DetachPinned(string path, PipeCaller caller, FileAccess access, Guid? expectedImageId, bool verify) {
            using (var disk = new Medo.IO.VirtualDisk(path)) {
                caller.RunAsCaller(() => { //bind to a file the caller can access before Local System acts on it
                    if (access == FileAccess.ReadWrite) {
                        try {
                            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) { }
                        } catch (IOException ex) when ((ex.HResult == unchecked((int)0x80070020)) || (ex.HResult == unchecked((int)0x80070021))) {
                            //sharing violation: access was granted, the attached disk holds the file
                        }
                    }
                    disk.Open(Medo.IO.VirtualDiskAccessMask.Detach | Medo.IO.VirtualDiskAccessMask.GetInfo);
                });
                ValidateIdentifier(disk, expectedImageId);
                if (verify) {
                    VolumeLock.DetachVerified(disk, RefuseNestedImages);
                    return;
                }

                var physicalPath = GetPathForSafeDetach(disk.GetAttachedPath);
                VolumeLock locks = null;
                if (physicalPath != null) {
                    var volumes = Volume.GetVolumesOnPhysicalDrive(physicalPath);
                    RefuseNestedImages(volumes);
                    locks = VolumeLock.Acquire(
                        volumes.Select(v => v.VolumeName).ToList(),
                        volumes.Select(v => v.DriveLetter2 ?? v.VolumeName).ToList(), force: true);
                }
                using (locks) { disk.Detach(); }
            }
        }

        private static void RefuseNestedImages(IList<Volume> volumes) {
            var roots = volumes.SelectMany(v => Volume.GetAccessPaths(v.VolumeName).Prepend(v.VolumeName)).ToList();
            var nested = GetAttachedImages().FirstOrDefault(i => roots.Any(r => i.Location.StartsWith(r, StringComparison.OrdinalIgnoreCase)));
            if (nested != null) {
                throw new InvalidOperationException(string.Format("Virtual disk {0} (\"{1}\") is stored on this disk. Detach it first.", nested.Number, nested.Location));
            }
        }

        private static void ValidateIdentifier(Medo.IO.VirtualDisk disk, Guid? expectedImageId) {
            if (expectedImageId.HasValue && (disk.DiskType == Medo.IO.VirtualDiskType.Vhdx ? disk.GetVirtualDiskId() : disk.GetIdentifier()) != expectedImageId.Value) {
                throw new ImageChangedException("The image identifier changed before the service could act. Inspect the image again; no attach or detach was performed.");
            }
        }

        internal static string GetPathForSafeDetach(Func<string> query) {
            try { return query(); }
            catch (IOException) { return null; } // The native wrapper maps only ERROR_DEV_NOT_EXIST here.
            // Other native query failures abort before any detach can bypass volume locking.
        }

        /// <summary>
        /// The mount folder must already exist, be empty, and must not be a junction or symbolic link.
        /// The service never creates folders on behalf of a client (it runs as Local System).
        /// </summary>
        public static void ValidateMountFolder(string folder) {
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) {
                throw new ArgumentException(string.Format("Mount folder \"{0}\" must be a full path on a local drive.", folder));
            }
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists) { throw new DirectoryNotFoundException(string.Format("Mount folder \"{0}\" does not exist. Create an empty folder first.", folder)); }
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) { throw new InvalidOperationException(string.Format("Mount folder \"{0}\" is a junction, link or existing mount point.", folder)); }
            if (directory.EnumerateFileSystemInfos().Any()) { throw new InvalidOperationException(string.Format("Mount folder \"{0}\" is not empty.", folder)); }
        }

        internal sealed class AttachedImage {
            public int Number;
            public string Location;
            public bool IsReadOnly;
        }

        /// <summary>
        /// Currently attached file-backed virtual disks.
        /// </summary>
        public static System.Collections.Generic.IList<AttachedImage> GetAttachedImages() {
            var list = new System.Collections.Generic.List<AttachedImage>();
            using (var searcher = new System.Management.ManagementObjectSearcher(@"\\.\root\Microsoft\Windows\Storage", "SELECT Number, Location, IsReadOnly FROM MSFT_Disk WHERE BusType = 15")) {
                foreach (System.Management.ManagementObject mo in searcher.Get()) {
                    using (mo) {
                        if (mo["Location"] is string location) {
                            list.Add(new AttachedImage { Number = Convert.ToInt32(mo["Number"], System.Globalization.CultureInfo.InvariantCulture), Location = location, IsReadOnly = (bool)(mo["IsReadOnly"] ?? false) });
                        }
                    }
                }
            }
            return list;
        }

        private static void RequireCurrentSettings(Func<bool> stillConfigured) {
            if (stillConfigured?.Invoke() == false) {
                throw new ImageChangedException("The startup entry was removed or changed. The previous settings will not be applied.");
            }
        }

        // Network probes and provider opens can take time. Check again at commit, without
        // holding the settings lock while waiting for a disk or volume to become available.
        internal static void WithCurrentSettings(Func<bool> stillConfigured, Action commit) {
            if (stillConfigured == null) { commit(); return; }
            lock (ServiceSettings.AutoAttachSync) {
                RequireCurrentSettings(stillConfigured);
                commit();
            }
        }

        internal static bool HasMountFolder(IEnumerable<string> paths, string folder) =>
            paths.Any(path => string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(folder),
                StringComparison.OrdinalIgnoreCase));

        // A previous attach may have succeeded while assigning the folder failed. Verify
        // the actual provider device and first volume. Never change someone else's mount.
        internal static bool IsStartupFolderMounted(FileWithOptions file) {
            using var caller = PipeCaller.ForService();
            using var guard = caller.GuardFile(file.FileName, FileAccess.Read, strictPaths: true);
            var path = guard?.FinalPath ?? file.FileName;
            using var disk = new Medo.IO.VirtualDisk(path);
            disk.Open(Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach);
            if (!file.IsNetworkPath && file.AutoAttachIdentity != FileWithOptions.AutoAttachToken(
                    PathGuard.GetIdentity(path), FileWithOptions.ReadAutoAttachDiskId(disk))) { throw AutoAttachChanged(file); }
            var device = disk.GetAttachedPath();
            var volume = Volume.GetVolumesOnPhysicalDrive(device).FirstOrDefault();
            return volume != null && HasMountFolder(Volume.GetAccessPaths(volume.VolumeName), file.MountFolder)
                && string.Equals(disk.GetAttachedPath(), device, StringComparison.OrdinalIgnoreCase);
        }

        private static void MountFirstVolume(Medo.IO.VirtualDisk disk, string diskPath, string folder, Func<bool> stillConfigured) {
            for (int i = 0; i < 20; i++) { //volumes show up shortly after the disk arrives
                var volumes = Volume.GetVolumesOnPhysicalDrive(diskPath);
                if (volumes.Count > 0) {
                    WithCurrentSettings(stillConfigured, () => {
                        if (!string.Equals(disk.GetAttachedPath(), diskPath, StringComparison.OrdinalIgnoreCase)) {
                            throw new IOException("The attached device changed before the folder could be mounted.");
                        }
                        ValidateMountFolder(folder);
                        PathGuard.EnsureNoReparsePoints(folder, includeLast: true);
                        volumes[0].AddMountFolder(folder);
                    });
                    if (!HasMountFolder(Volume.GetAccessPaths(volumes[0].VolumeName), folder)) {
                        throw new IOException($"Disk attached but the mount at \"{folder}\" could not be confirmed.");
                    }
                    return;
                }
                Thread.Sleep(250);
            }
            throw new InvalidOperationException(string.Format("Disk was attached but no volume appeared to mount at \"{0}\".", folder));
        }

    }

    internal sealed class LogReplayRequiredException : InvalidOperationException {
        public LogReplayRequiredException(string message) : base(message) { }
    }

    internal sealed class StartupFolderException(string folder, Exception error = null) : IOException(
        $"Disk attached, but the mount at \"{folder}\" was not confirmed. Check the attached disk in Disk Manager."
        + (error == null ? "" : " " + error.Message), error);

    internal sealed class ImageChangedException : InvalidOperationException {
        public ImageChangedException(string message) : base(message) { }
    }

}
