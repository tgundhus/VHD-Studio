using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using VhdAttachCommon;

namespace VhdAttach {
    internal static class WslCleanup {
        internal sealed record Image(string Name, string Path, PathGuard.FileIdentity Identity, long Length);
        internal sealed record Job(Image Image, string Backup);
        internal sealed record Result(long Before, long After, long Length, string ReceiptWarning) {
            internal long Saved => Before - After;
        }

        private const string Distributions = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

        internal static string DistributionPath(string folder, string file) {
            if (string.IsNullOrWhiteSpace(folder)) { return null; }
            if (folder.StartsWith(@"\\?\", StringComparison.Ordinal)) { folder = folder[4..]; }
            if (string.IsNullOrWhiteSpace(file)) { file = "ext4.vhdx"; }
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)
                || file != Path.GetFileName(file) || file.Contains(':') || !file.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) { return null; }
            return Path.Combine(folder, file);
        }

        internal static List<Image> Discover() {
            var images = new List<Image>();
            void Add(string name, string path) {
                if (path == null || images.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))) { return; }
                try { images.Add(InspectFile(name, path)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException) {
                    // Missing Docker versions, moved images and inaccessible distros can be selected explicitly via Browse.
                }
            }
            using var root = Registry.CurrentUser.OpenSubKey(Distributions);
            foreach (var key in root?.GetSubKeyNames() ?? []) {
                using var distribution = root.OpenSubKey(key);
                if (distribution?.GetValue("Version") is 1 || distribution?.GetValue("DistributionName") is not string name
                    || name.Equals("docker-desktop", StringComparison.OrdinalIgnoreCase)) { continue; }
                Add(name, DistributionPath(distribution.GetValue("BasePath") as string, distribution.GetValue("VhdFileName") as string));
            }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var file in new[] { @"wsl\disk\docker_data.vhdx", @"wsl\data\ext4.vhdx", @"wsl\data\docker_data.vhdx", @"vm-data\docker_data.vhdx" }) {
                Add("Docker Desktop", Path.Combine(local, "Docker", file));
            }
            return images;
        }

        // Only inspect attributes while a distribution may be running. No virtual disk open until it is offline.
        internal static Image InspectFile(string name, string path) {
            if (!path.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path)
                || path.StartsWith(@"\\", StringComparison.Ordinal) || path.AsSpan(2).Contains(':') || !VirtualDiskBackup.CanResume(path)) {
                throw new IOException("Choose a local WSL or Docker VHDX file.");
            }
            using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
            var file = new FileInfo(guard.FinalPath);
            if (file.IsReadOnly) { throw new IOException("The image is marked read-only."); }
            return new Image(name, guard.FinalPath, PathGuard.GetIdentity(guard.FinalPath), file.Length);
        }

        internal static Job[] Plan(IEnumerable<Image> selection, string folder, long freeBytes) {
            var images = selection.DistinctBy(i => i.Identity).ToArray();
            if (images.Length == 0) { throw new InvalidOperationException("Select at least one image."); }
            if (freeBytes - 256L * 1024 * 1024 < images.Sum(i => i.Length)) {
                throw new IOException("Choose a drive with room for all selected backups plus 256 MiB.");
            }
            return images.Select(i => new Job(i, Path.Combine(folder,
                $"{Path.GetFileNameWithoutExtension(i.Path)}.backup-{Guid.NewGuid():N}.vhdx"))).ToArray();
        }

        internal static Image CheckSelection(Image image) {
            var current = InspectFile(image.Name, image.Path);
            if (current.Identity != image.Identity) {
                throw new IOException($"The selected image changed. Reopen the wizard and check {image.Path}.");
            }
            MaintenanceSelection.RequireCleanSession(image.Path);
            return current;
        }

        internal static void ShutDown() {
            const string action = "WSL shutdown";
            AuditLog.Started(action, Environment.UserName);
            try {
                using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe"), "--shutdown") {
                    CreateNoWindow = true, UseShellExecute = false,
                });
                if (process == null || !process.WaitForExit(60000) || process.ExitCode != 0) {
                    throw new IOException("WSL shutdown was not confirmed. Close Docker Desktop and stop WSL before retrying.");
                }
                AuditLog.Succeeded(action, Environment.UserName);
            } catch (Exception error) {
                AuditLog.Failed(action, Environment.UserName, error);
                throw;
            }
        }

        internal static void RequireEligible(VirtualDiskDetails details) {
            VirtualDiskImage.RequireDetached(details);
            if (details.Format != "VHDX" || details.Kind != VirtualDiskKind.Dynamic || details.NeedsLogReplay || details.IsLoaded == true) {
                throw new IOException("Choose a detached, standalone dynamic VHDX with no pending log.");
            }
        }

        private static long InspectOffline(Image image) {
            if (PathGuard.GetIdentity(image.Path) != image.Identity || VhdxHeader.Read(image.Path, denyWriters: true)?.HasPendingLog != false) {
                throw new IOException("Could not verify a clean, unchanged VHDX. Close Docker Desktop and WSL, then check the image in Maintenance.");
            }
            RequireEligible(VirtualDiskImage.GetDetails(image.Path));
            // File length alone can overstate the savings on a sparse WSL image.
            var low = GetCompressedFileSizeW(@"\\?\" + image.Path, out var high);
            if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) { throw new Win32Exception(); }
            return ((long)high << 32) | low;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint GetCompressedFileSizeW(string path, out uint high);

        internal static Result Compact(Job job, IProgress<VirtualDiskProgress> progress, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var path = job.Image.Path;
            CheckSelection(job.Image);
            using var selection = new MaintenanceSelection(path);
            var before = InspectOffline(job.Image);
            VirtualDiskImage.ScanDependents(path).RequireNoDependents();
            string warning = null;
            var operation = "Backup";
            AuditLog.Started(operation, path, job.Backup);
            try {
                selection.CreateBackup(path, job.Backup, progress, token, recordHash: digest => {
                    if (!RecoveryCenter.RecordMaintenance(path, job.Backup, digest)) {
                        warning = $"The receipt could not be saved. Keep this SHA-256 checksum for {job.Backup}.\n\n{digest}";
                    }
                });
                operation = "WSL/Docker compact";
                token.ThrowIfCancellationRequested();
                if (!selection.HasVerifiedBackup) { throw new IOException("A verified backup is required before compacting."); }
                VirtualDiskImage.ScanDependents(path).RequireNoDependents();
                AuditLog.Started(operation, path, job.Backup);
                VirtualDiskImage.Compact(path, false, progress, token, selection);
                using var reader = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var after = InspectOffline(job.Image);
                var result = new Result(before, after, RandomAccess.GetLength(reader), warning);
                AuditLog.Succeeded(operation, path, job.Backup);
                return result;
            } catch (Exception error) {
                AuditLog.Failed(operation, path, error);
                if (warning != null) { throw new IOException(error.Message + "\n\n" + warning, error); }
                throw;
            }
        }
    }
}
