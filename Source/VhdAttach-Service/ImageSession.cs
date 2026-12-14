using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace VhdAttachCommon {
    internal sealed class InterruptedSessionException : InvalidOperationException {
        internal InterruptedSessionException() : base("VHD Studio did not record a safe detach for this external image. Attach it read-only, check the files, then detach safely before opening it for writing.") { }
    }

    // A marker is evidence of an unconfirmed detach, never proof of damage. A drive letter
    // alone must neither authorize a write nor associate a replacement disk with a session.
    internal sealed class ImageSession {
        private const string Subkey = Branding.SettingsSubkeyPath + @"\ImageSessions";
        private readonly PathGuard.FileIdentity Identity;
        private readonly RegistryKey Root;
        private readonly string KeyName;
        private readonly string[] Previous;

        internal ImageSession(PathGuard.FileIdentity identity, RegistryKey root, string keyName) {
            Identity = identity;
            Root = root;
            KeyName = keyName;
            using var key = root.OpenSubKey(keyName);
            Previous = key?.GetValue(identity.Token) switch {
                null => null,
                string[] { Length: 3 } record => record,
                _ => throw new IOException("The external image session record could not be read."),
            };
        }

        internal bool Unconfirmed => Previous != null;

        private static bool IsVsux(string path) => string.Equals(Path.GetExtension(path), ".vsux", StringComparison.OrdinalIgnoreCase);

        private static void ValidateExtension(string[] record, string path) {
            if (record is { Length: 3 } && IsVsux(record[2]) && !IsVsux(path)) {
                throw new IOException("This file has an unconfirmed VSUX session. Check the filename and restore its .vsux extension before using Detach & lock.");
            }
        }

        internal static ImageSession ForImage(string path) {
            if (!IsLocalImage(path)) { return null; }
            var external = IsExternal(Path.GetPathRoot(path));
            // Keep using prior records even if the bus now reports a different transport.
            using var sessions = Registry.LocalMachine.OpenSubKey(Subkey);
            if (!external && (sessions == null || sessions.ValueCount == 0)) { return null; }
            PathGuard.FileIdentity id;
            try { id = PathGuard.GetIdentity(path); }
            catch (IOException) when (!external && !StrictSafety.Enabled) { return null; }
            var session = new ImageSession(id, Registry.LocalMachine, Subkey);
            ValidateExtension(session.Previous, path);
            return external || session.Unconfirmed ? session : null;
        }

        // Never prevent a safe detach just because tracking became unavailable.
        internal static ImageSession ForDetach(string path) => ForDetach(path, out _);

        internal static ImageSession ForDetach(string path, out bool verifyDetach) {
            // An unreadable record cannot authorize the legacy best-effort path.
            verifyDetach = true;
            try {
                var session = ForImage(path);
                verifyDetach = session != null;
                return session;
            }
            catch (Exception error) when (IsStorageError(error)) { return null; }
        }

        internal void RequireReadOnly(bool readOnly) {
            if (Unconfirmed && !readOnly) { throw new InterruptedSessionException(); }
        }

        internal ImageSession Begin(string path, bool readOnly) {
            RequireReadOnly(readOnly);
            if (PathGuard.GetIdentity(path) != Identity) { throw new IOException("The selected external image changed before attachment."); }
            var volume = Volume.GetFromLetter(Path.GetPathRoot(path))?.VolumeName
                ?? throw new IOException("Could not identify the external volume. Attachment stopped.");
            using var key = Root.CreateSubKey(KeyName);
            var existing = key.GetValue(Identity.Token);
            if (!readOnly && existing != null) { throw new InterruptedSessionException(); }
            ValidateExtension(existing as string[], path);
            var record = new[] { Guid.NewGuid().ToString("N"), volume, Path.GetFullPath(path)[3..] };
            key.SetValue(Identity.Token, record, RegistryValueKind.MultiString);
            key.Flush();
            var active = new ImageSession(Identity, Root, KeyName);
            if (!record.AsSpan().SequenceEqual(active.Previous)) {
                throw new IOException("The external image session could not be recorded. Attachment stopped.");
            }
            return active;
        }

        internal void Complete(string path) {
            if (!Unconfirmed) { return; }
            try {
                ValidateExtension(Previous, path);
                if (PathGuard.GetIdentity(path) != Identity) { return; }
                using var key = Root.OpenSubKey(KeyName, writable: true);
                if (key?.GetValue(Identity.Token) is string[] record && record.AsSpan().SequenceEqual(Previous)) {
                    key.DeleteValue(Identity.Token, throwOnMissingValue: false);
                }
            } catch (Exception error) when (IsStorageError(error)) {
                // Leave a conservative warning on the next attach if the drive has already disappeared.
            }
        }

        internal readonly record struct Candidate(string Path, PathGuard.FileIdentity Identity);

        internal static Candidate[] GetLocalCandidates(string[] removalVolumes = null) {
            using var key = Registry.LocalMachine.OpenSubKey(Subkey);
            if (key == null || key.ValueCount == 0) { return []; }
            var volumes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var drive in DriveInfo.GetDrives()) {
                if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed)) { continue; }
                var volume = Volume.GetFromLetter(drive.Name);
                if (volume != null && (removalVolumes == null || Array.Exists(removalVolumes, v =>
                    string.Equals(v, volume.VolumeName, StringComparison.OrdinalIgnoreCase) || string.Equals(v, drive.Name, StringComparison.OrdinalIgnoreCase)))) {
                    volumes.TryAdd(volume.VolumeName, drive.Name);
                }
            }
            return Candidates(key, volumes, removalVolumes);
        }

        internal static Candidate[] Candidates(RegistryKey key, IReadOnlyDictionary<string, string> volumes, string[] removalVolumes = null) {
            var paths = new List<Candidate>();
            foreach (var name in key.GetValueNames()) {
                if (key.GetValue(name) is not string[] record || record.Length < 2) { continue; }
                if (record.Length != 3 || string.IsNullOrWhiteSpace(record[2])) {
                    if (removalVolumes != null && Array.Exists(removalVolumes, v => string.Equals(v, record[1], StringComparison.OrdinalIgnoreCase))) {
                        throw new IOException("A session record on this volume is incomplete. Verify the image locks before removal.");
                    }
                    continue;
                }
                bool verifyLock = removalVolumes != null && IsVsux(record[2]);
                if (!volumes.TryGetValue(record[1], out var root)) {
                    if (verifyLock && Array.Exists(removalVolumes, v => string.Equals(v, record[1], StringComparison.OrdinalIgnoreCase))) {
                        throw new IOException("A recorded VSUX volume does not have an accessible drive letter. Verify the lock before removal.");
                    }
                    continue;
                }
                try {
                    var path = Path.Join(root, record[2]);
                    if (Path.IsPathRooted(record[2]) || record[2].Contains(':') || !IsLocalImage(path)
                        || !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) {
                        throw new IOException("Invalid path in the external image session.");
                    }
                    var identity = PathGuard.FileIdentity.Parse(name);
                    if (!Matches(path, identity)) {
                        // A renamed image and a different file at its old path must never
                        // be confused. Search by ID on this volume only, without walking it.
                        path = PathGuard.FindSessionFile(root, record[1], identity);
                        ValidateExtension(record, path);
                        if (!IsLocalImage(path)) { continue; }
                    }
                    paths.Add(new Candidate(path, identity));
                } catch (Exception error) when (IsStorageError(error)) {
                    if (verifyLock) {
                        throw new IOException("Cannot confirm the lock on a previous VSUX session. Keep the drive connected. Check the file at its current location and use Detach & lock before retrying."
                            + "\n\nLast recorded location\n" + Path.Join(root, record[2]) + "\n\n" + error.Message, error);
                    }
                }
            }
            return paths.ToArray();
        }

        private static bool Matches(string path, PathGuard.FileIdentity identity) {
            try {
                using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
                return PathGuard.GetIdentity(guard.FinalPath) == identity;
            } catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static bool IsLocalImage(string path) => Path.IsPathFullyQualified(path) && path[1] == ':'
            && Path.GetExtension(path).ToLowerInvariant() is ".vhd" or ".vhdx" or ".avhd" or ".avhdx" or ".vsux";

        private static bool IsStorageError(Exception error) =>
            error is IOException or UnauthorizedAccessException or ArgumentException or SecurityException or Win32Exception or NotSupportedException;

        // USB SSDs frequently report a fixed drive. Query the backing device without requesting write access.
        private static bool IsExternal(string root) {
            var type = new DriveInfo(root).DriveType;
            if (type == DriveType.Removable) { return true; }
            if (type != DriveType.Fixed) { return false; }
            using var handle = CreateFileW(@"\\.\" + root[..2], 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            var descriptor = new byte[4096];
            if (handle.IsInvalid || !DeviceIoControl(handle, 0x002D1400, new byte[12], 12, descriptor, descriptor.Length, out int returned, IntPtr.Zero)
                    || returned < 32) {
                // Unidentified non-system volumes also get a marker rather than silently losing protection.
                return !string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
            }
            return descriptor[10] != 0 || BitConverter.ToInt32(descriptor, 28) == 7; // STORAGE_DEVICE_DESCRIPTOR, BusTypeUsb
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint control, byte[] query, int size, [Out] byte[] descriptor, int capacity, out int returned, IntPtr overlapped);
    }
}
