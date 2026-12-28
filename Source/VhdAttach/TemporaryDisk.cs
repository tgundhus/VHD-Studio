using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using VhdAttachCommon;

namespace VhdAttach {
    // The intent is durable before creation. Only a completed record, bound to the provider's
    // create-new handle and the file ID, can authorize operations on the child.
    internal sealed record TemporaryDisk(Guid Id, string Parent, string ParentIdentity, string ChildIdentity = null, Guid DiskId = default) {
        private static string SessionKey {
            get {
                using var user = WindowsIdentity.GetCurrent();
                return Branding.SettingsSubkeyPath + @"\TemporaryDisks\" + user.User.Value;
            }
        }

        internal string Child => Path.Combine(Path.GetDirectoryName(Parent),
            $"{Path.GetFileNameWithoutExtension(Parent)}.temporary-{Id:N}{Path.GetExtension(Parent)}");
        internal bool Ready => ChildIdentity != null && DiskId != Guid.Empty;
        private string Name => Id.ToString("N");

        internal static bool Supported(string path) =>
            !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0])
            && path[1] == ':' && !path.AsSpan(2).Contains(':') && !path.Any(char.IsControl)
            && Path.GetExtension(path).ToLowerInvariant() is ".vhd" or ".vhdx";

        internal static TemporaryDisk Plan(string path) {
            if (!Supported(path) || new DriveInfo(Path.GetPathRoot(path)).DriveType is not (DriveType.Fixed or DriveType.Removable)) {
                throw new IOException("Select a detached VHD or VHDX on a local drive.");
            }
            using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
            return new TemporaryDisk(Guid.NewGuid(), guard.FinalPath, PathGuard.GetIdentity(guard.FinalPath).Token);
        }

        internal static TemporaryDisk Decode(string name, string json) {
            if (json == null || json.Length > 128 * 1024) { return null; }
            try {
                var disk = JsonSerializer.Deserialize<TemporaryDisk>(json);
                if (disk == null || disk.Id == Guid.Empty || disk.Name != name || !Supported(disk.Parent)
                    || Path.GetFullPath(disk.Parent) != disk.Parent
                    || (disk.ChildIdentity == null) != (disk.DiskId == Guid.Empty)) { return null; }
                PathGuard.FileIdentity.Parse(disk.ParentIdentity);
                if (disk.Ready) {
                    var child = PathGuard.FileIdentity.Parse(disk.ChildIdentity);
                    if (child == PathGuard.FileIdentity.Parse(disk.ParentIdentity)) { return null; }
                }
                return disk;
            } catch (Exception error) when (error is ArgumentException or JsonException or IOException or NotSupportedException) {
                return null;
            }
        }

        private static TemporaryDisk Read(RegistryKey key, string name) =>
            Decode(name, key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);

        internal static TemporaryDisk[] Sessions() {
            using var key = Registry.LocalMachine.OpenSubKey(SessionKey);
            return key == null ? [] : key.GetValueNames().Select(name => Read(key, name))
                .Where(disk => disk != null).OrderBy(disk => disk.Parent, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static bool IsTemporary(string path) {
            if (path?.Contains(".temporary-", StringComparison.OrdinalIgnoreCase) != true) { return false; }
            try {
                return Sessions().Any(disk => disk.Ready && string.Equals(disk.Child, path, StringComparison.OrdinalIgnoreCase)
                    && disk.ChildIdentity == PathGuard.GetIdentity(path).Token);
            }
            catch (Exception error) when (FileWithOptionsCollection.IsImageError(error) || error is System.Security.SecurityException) { return false; }
        }

        private void Save(RegistryKey key) {
            key.SetValue(Name, JsonSerializer.Serialize(this), RegistryValueKind.String);
            key.Flush();
            if (Read(key, Name) != this) { throw new IOException("Could not verify the temporary disk record."); }
        }

        // Keep two copies of the manager from racing a Keep against an old Discard dialog.
        private void Run(string operation, Action<RegistryKey> execute, bool create = false) {
            if (!Ui.IsElevated) { throw new UnauthorizedAccessException("Restart Temporary disks as administrator."); }
            using var mutex = new Mutex(false, @"Global\VhdStudio.Temporary." + Name);
            try {
                if (!mutex.WaitOne(0)) { throw new IOException("This session is already being changed."); }
            } catch (AbandonedMutexException) { }
            try {
                using var key = Registry.LocalMachine.CreateSubKey(SessionKey);
                if (create ? key.GetValue(Name) != null : Read(key, Name) != this) {
                    throw new IOException("The temporary disk record changed. Refresh and check the selection.");
                }
                AuditLog.Started(operation, Child, Parent);
                try {
                    execute(key);
                    AuditLog.Succeeded(operation, Child, Parent);
                } catch (Exception error) {
                    AuditLog.Failed(operation, Child, error);
                    throw;
                }
            } finally { mutex.ReleaseMutex(); }
        }

        private static void CheckLog(string path) {
            if (VirtualDiskImage.IsVhdx(path) && VhdxHeader.Read(path, denyWriters: true)?.HasPendingLog != false) {
                throw new IOException("A clean VHDX log could not be confirmed. Check the disk in Maintenance.");
            }
        }

        private void CheckParent() {
            if (PathGuard.GetIdentity(Parent).Token != ParentIdentity) { throw new IOException("The selected parent changed."); }
            MaintenanceSelection.RequireCleanSession(Parent);
            CheckLog(Parent);
            var details = VirtualDiskImage.GetDetails(Parent);
            VirtualDiskImage.RequireDetached(details);
            if (details.Kind is not (VirtualDiskKind.Fixed or VirtualDiskKind.Dynamic)
                || details.Format != (VirtualDiskImage.IsVhdx(Parent) ? "VHDX" : "VHD")) {
                throw new IOException("Use a standalone VHD or VHDX with the matching file extension.");
            }
        }

        internal string CreateAndAttach() {
            string notices = null;
            Run("Create temporary disk", key => {
                using var directory = PathGuard.Open(Path.GetDirectoryName(Parent), directory: true, rejectHardLinks: false);
                using var guard = PathGuard.Open(Parent, directory: false, rejectHardLinks: true);
                using var parent = File.OpenHandle(Parent, FileMode.Open, FileAccess.Read, FileShare.Read);
                CheckParent();
                if (File.Exists(Child) || Directory.Exists(Child)) { throw new IOException("The destination already exists."); }
                if (VirtualDiskBackup.GetFreeSpace(Child) < 256L * 1024 * 1024) {
                    throw new IOException("Free at least 256 MiB on the parent drive before creating a temporary disk.");
                }
                Save(key);
                TemporaryDisk created = null;
                VirtualDiskImage.CreateDifferencing(Parent, Child, protectParent: true,
                    expectedParent: PathGuard.FileIdentity.Parse(ParentIdentity), created: id => {
                        if (id == Guid.Empty) { throw new IOException("The new virtual disk ID is unavailable."); }
                        created = this with { ChildIdentity = PathGuard.GetIdentity(Child).Token, DiskId = id };
                    });
                if (created == null) { throw new IOException("Creation was not verified."); }
                using var pin = File.OpenHandle(Child, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                created.CheckChild();
                created.Save(key); // Retain a usable session even when the service cannot reply.
                notices = created.AttachChild();
            }, create: true);
            return notices;
        }

        internal void ValidateIdentity(string identity, VirtualDiskDetails details) {
            if (!Ready || identity != ChildIdentity || details.Kind != VirtualDiskKind.Differencing
                || details.ParentResolved != true || !string.Equals(details.ParentLocations.FirstOrDefault(), Parent, StringComparison.OrdinalIgnoreCase)
                || (VirtualDiskImage.IsVhdx(Child) ? details.VirtualDiskId : details.Identifier) != DiskId) {
                throw new IOException("Cannot verify the original temporary disk and parent. Keep both files and inspect them in Maintenance.");
            }
        }

        internal void ValidateChild(string identity, VirtualDiskDetails details) {
            ValidateIdentity(identity, details);
            VirtualDiskImage.RequireDetached(details);
            if (details.NeedsLogReplay) { throw new IOException("Check the pending log in Maintenance first."); }
        }

        private void CheckChild() {
            using var guard = PathGuard.Open(Child, directory: false, rejectHardLinks: true);
            MaintenanceSelection.RequireCleanSession(Child);
            CheckLog(Child);
            ValidateChild(PathGuard.GetIdentity(Child).Token, VirtualDiskImage.GetDetails(Child));
        }

        private string AttachChild() {
            if (!File.GetAttributes(Parent).HasFlag(FileAttributes.ReadOnly)) {
                throw new IOException("Mark the parent read-only before attaching the temporary disk.");
            }
            var capabilities = PipeClient.AutomationCapabilities();
            if (capabilities.IsError || capabilities.AutomationProtocol != Branding.AutomationProtocol) {
                throw new IOException("Install the matching VHD Studio service before attaching the temporary disk.");
            }
            var response = PipeClient.Attach(Child, mountReadOnly: false, initializeDisk: false,
                avoidLetters: DriveLetters.GetSessionLetters(), refuseLogReplay: true, expectedImageId: DiskId);
            if (response.IsError) { throw new IOException(response.Message); }
            return string.Join(Environment.NewLine, DriveLetters.FormatNotices(response.DriveLetters));
        }

        internal string Attach() {
            string notices = null;
            Run("Reattach temporary disk", _ => {
                using var guard = PathGuard.Open(Parent, directory: false, rejectHardLinks: true);
                using var parent = File.OpenHandle(Parent, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var child = File.OpenHandle(Child, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                CheckParent();
                CheckChild();
                notices = AttachChild();
            });
            return notices;
        }

        internal void Detach() => Run("Detach temporary disk", _ => {
            using var guard = PathGuard.Open(Child, directory: false, rejectHardLinks: true);
            ValidateIdentity(PathGuard.GetIdentity(Child).Token, VirtualDiskImage.GetDetails(Child));
            var response = PipeClient.SafeDetach(Child, PathGuard.FileIdentity.Parse(ChildIdentity), DiskId);
            if (response.IsError) { throw new IOException(response.Message); }
        });

        internal void Keep() => Run("Keep temporary disk files", key => key.DeleteValue(Name));

        internal void CheckForMerge() => Run("Check temporary disk for merge", _ => {
            using var parent = PathGuard.Open(Parent, directory: false, rejectHardLinks: true);
            CheckParent();
            CheckChild();
        });

        // Hold the session lock across the entire review. Maintenance additionally checks both
        // identities after opening its own non-writable guards, before any backup or merge.
        internal void ReviewMerge(Action review) => Run("Review temporary merge", _ => review());

        internal void VerifyMergeSelection(string child, string parent) {
            if (!string.Equals(Child, child, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Parent, parent, StringComparison.OrdinalIgnoreCase)
                || PathGuard.GetIdentity(parent).Token != ParentIdentity) {
                throw new IOException("The temporary disk or parent changed. The merge was stopped.");
            }
            CheckChild();
        }

        internal void Discard() => Run("Discard temporary disk", key => {
            using var parent = PathGuard.Open(Parent, directory: false, rejectHardLinks: true);
            using var pin = File.OpenHandle(Parent, FileMode.Open, FileAccess.Read, FileShare.Read);
            CheckParent();
            using var owner = File.OpenHandle(Child, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (PathGuard.GetIdentity(owner).Token != ChildIdentity) { throw new IOException("The temporary disk changed."); }
            CheckChild();
            if (ServiceSettings.AutoAttachVhdList.Any(f => string.Equals(f.FileName, Child, StringComparison.OrdinalIgnoreCase))) {
                throw new IOException("Remove this child from auto-mount first.");
            }
            VirtualDiskImage.ScanDependents(Child, MaintenanceForm.KnownImages()).RequireNoDependents();
            CheckChild();
            // The checked handle prevents writes. Reopen for DELETE with the owner ID checked
            // on the exact handle to be removed. Never delete by filename.
            VirtualDiskBackup.RemovePartialOutput(Child, owner);
            key.DeleteValue(Name);
        });
    }
}
