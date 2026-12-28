using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using VhdAttachCommon;

namespace VhdAttach {
    internal static partial class RecoveryCenter {
        internal sealed record Entry(DateTimeOffset Time, string Location, string Source, string Status, bool Metadata,
            string Sha256 = null, string Identity = null);
        private const string HistoryKey = "VerifiedBackupHistory";
        private const string ManualBackup = "Resumable backup";
        private const string MaintenanceBackup = "Backup";
        private const string ManifestName = "manifest-before.json";
        private static readonly JsonSerializerOptions Json = new() {
            AllowDuplicateProperties = false, MaxDepth = 8, RespectRequiredConstructorParameters = true,
        };

        internal static bool RecordBackup(string source, string destination, string sha256) =>
            RecordVerified(ManualBackup, source, destination, sha256);

        internal static bool RecordMaintenance(string source, string destination, string sha256) =>
            RecordVerified(MaintenanceBackup, source, destination, sha256);

        // The machine audit is not writable by all desktop users. Keep a protected receipt
        // for each verified backup independently of both the recent cache and the audit.
        private static bool RecordVerified(string operation, string source, string destination, string sha256) {
            try { AuditLog.Succeeded(operation, source, destination + "|" + sha256); }
            catch (Exception) { } // A logging error cannot undo a completed backup.
            if (!IsImage(destination) || !ValidHash(sha256)) { return false; }
            var entry = new Entry(DateTimeOffset.Now, destination, source, "SHA-256 matched at creation", false, sha256, IdentityHint(destination));
            bool saved = false;
            try { saved = SaveReceipt(ReceiptFolder, entry); }
            catch (Exception) { } // The caller will show the hash for independent safekeeping.
            try {
                var history = Receipts().Prepend(entry).DistinctBy(e => e.Identity ?? e.Location, StringComparer.OrdinalIgnoreCase).Take(32);
                using var key = Registry.CurrentUser.CreateSubKey(Branding.SettingsSubkeyPath);
                key.SetValue(HistoryKey, JsonSerializer.Serialize(history));
            } catch (Exception) { }
            return saved;
        }

        internal static Entry[] Receipts() {
            try {
                using var key = Registry.CurrentUser.OpenSubKey(Branding.SettingsSubkeyPath);
                if (key?.GetValue(HistoryKey, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string data && data.Length <= 256 * 1024) {
                    return JsonSerializer.Deserialize<Entry[]>(data, Json)?.Take(32)
                        .Where(e => e != null && IsImage(e.Location) && ValidHash(e.Sha256))
                        .Select(e => e with { Metadata = false, Status = "SHA-256 recorded" }).ToArray() ?? [];
                }
            } catch (Exception ex) when (Unavailable(ex)) { }
            return [];
        }

        internal static Entry[] Recent(CancellationToken token) {
            var entries = new List<Entry>(Receipts());
            entries.AddRange(ReadReceipts(ReceiptFolder, token));
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Branding.ProductName, "Recovery");
            try {
                using var root = PathGuard.Open(folder, directory: true, rejectHardLinks: true);
                entries.AddRange(RecentSnapshots(root.FinalPath, token));
            } catch (Exception ex) when (Unavailable(ex)) { }

            // Read the ends of recent, protected logs only. Never probe a path from a log
            // while listing history, especially when a removable volume may be offline.
            try {
                using var root = PathGuard.Open(AuditLog.Directory, directory: true, rejectHardLinks: true);
                var directory = new DirectoryInfo(root.FinalPath);
                if (TrustedOwner(directory.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) {
                    var now = DateTime.Now;
                    for (int i = 0; i < 12; i++) {
                        token.ThrowIfCancellationRequested();
                        var month = now.AddMonths(-i).ToString("yyyy-MM", CultureInfo.InvariantCulture);
                        try { AddLog(entries, Path.Combine(root.FinalPath, "audit-" + month + ".log")); }
                        catch (Exception ex) when (Unavailable(ex)) { }
                    }
                }
            } catch (Exception ex) when (Unavailable(ex)) { }
            return RecentEntries(entries);
        }

        internal static Entry[] RecentEntries(IEnumerable<Entry> records) =>
            records.OrderByDescending(e => e.Sha256 != null).ThenByDescending(e => e.Time)
                .DistinctBy(e => e.Location, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(e => e.Time).Take(200).ToArray();

        internal static IEnumerable<Entry> RecentSnapshots(string folder, CancellationToken token) {
            // Directory enumeration follows filename order on some volumes. A random GUID
            // says nothing about recency. Keep a fixed-size heap while streaming the names.
            var latest = new PriorityQueue<Entry, DateTimeOffset>();
            foreach (var directory in new DirectoryInfo(folder).EnumerateDirectories("VhdxMetadata-*")) {
                token.ThrowIfCancellationRequested();
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) { continue; }
                var entry = new Entry(directory.CreationTimeUtc, directory.FullName, null, "Inspect snapshot and report", true);
                latest.Enqueue(entry, entry.Time);
                if (latest.Count > 100) { latest.Dequeue(); }
            }
            return latest.UnorderedItems.Select(pair => pair.Element).OrderByDescending(entry => entry.Time);
        }

        private static string IdentityHint(string path) {
            try {
                if (!IsImage(path) || new DriveInfo(Path.GetPathRoot(path)).DriveType is not (DriveType.Fixed or DriveType.Removable)) { return null; }
                using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
                return PathGuard.GetIdentity(guard.FinalPath).Token;
            } catch (Exception ex) when (Unavailable(ex)) { return null; }
        }

        // Only probe a manually chosen local file, never the paths in history. IDs may be
        // reused, so a match selects a checksum to compare and cannot establish integrity.
        internal static Entry MatchReceipt(Entry selected, IEnumerable<Entry> receipts) {
            if (selected.Metadata) { return selected; }
            var identity = IdentityHint(selected.Location);
            var match = receipts.Where(e => ValidHash(e.Sha256) && ((identity != null && e.Identity == identity)
                || string.Equals(selected.Location, e.Location, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(e => identity != null && e.Identity == identity).ThenByDescending(e => e.Time).FirstOrDefault();
            return match == null ? selected : match with { Location = selected.Location, Status = "Saved SHA-256 available" };
        }

        private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException or JsonException or NotSupportedException;

        private static bool TrustedOwner(IdentityReference owner) => owner is SecurityIdentifier sid &&
            (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));

        private static void AddLog(List<Entry> entries, string path) {
            using var guard = PathGuard.Open(path, directory: false, rejectHardLinks: true);
            using var file = new FileStream(guard.FinalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!TrustedOwner(file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) { return; }
            int count = (int)Math.Min(file.Length, 512 * 1024);
            file.Position = file.Length - count;
            var partial = file.Position > 0;
            var tail = new byte[count];
            file.ReadExactly(tail);
            foreach (var line in Encoding.UTF8.GetString(tail).Split('\n').Skip(partial ? 1 : 0).Reverse().Take(2048)) {
                if (ParseAuditLine(line) is Entry entry) { entries.Add(entry); }
            }
        }

        private sealed record AuditEntry(DateTimeOffset time, string result, string operation, string target, string details);

        internal static Entry ParseAuditLine(string line) {
            if (line.Length > 32768 || !line.Contains("succeeded", StringComparison.Ordinal)) { return null; }
            try {
                var item = JsonSerializer.Deserialize<AuditEntry>(line, Json);
                if (item?.result != "succeeded" || item.details == null) { return null; }
                var parts = item.details.Split('|', 2);
                if (!IsLocalPath(parts[0])) { return null; }
                if ((item.operation is ManualBackup or MaintenanceBackup) && parts.Length == 2 && IsImage(parts[0]) && ValidHash(parts[1])) {
                    return new Entry(item.time, parts[0], item.target, "SHA-256 matched at creation", false, parts[1]);
                }
                if (parts.Length != 1) { return null; }
                return item.operation switch {
                    MaintenanceBackup when IsImage(item.details) => new Entry(item.time, item.details, item.target, "Verified at creation", false),
                    "VSUX Recover a VHDX copy" or "VHDX Recover a VHDX copy" when IsImage(item.details) =>
                        new Entry(item.time, item.details, item.target, "Replay completed on copy", false),
                    "VSUX Repair original with metadata backup" or "VHDX Repair original with metadata backup" =>
                        new Entry(item.time, item.details, item.target, "Replay completed", true),
                    _ => null,
                };
            } catch (JsonException) { return null; }
        }

        internal static Entry FromSelection(string path) {
            if (IsImage(path)) { return new Entry(default, path, null, "No saved checksum", false); }
            if (IsLocalPath(path) && Path.GetFileName(path).ToLowerInvariant() is ManifestName or "replay-result.json" or "replay-failure.json"
                or "replay-started.json" or "metadata-before.bin" or "metadata-after.bin") {
                return new Entry(default, Path.GetDirectoryName(path), null, "Inspect snapshot and report", true);
            }
            throw new ArgumentException("Choose a local disk image, metadata snapshot, manifest or replay report.");
        }

        private static bool IsLocalPath(string path) => path is { Length: >= 3 and <= 32767 } && char.IsAsciiLetter(path[0])
            && path[1] == ':' && path[2] == '\\' && !path.AsSpan(2).Contains(':') && !path.Any(char.IsControl);
        private static bool IsImage(string path) => IsLocalPath(path) && Path.GetExtension(path).ToLowerInvariant() is ".vhd" or ".vhdx" or ".avhd" or ".avhdx" or ".vsux";
        private static bool ValidHash(string hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    }
}
