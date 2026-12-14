using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using VhdAttachCommon;

namespace VhdAttach {
    internal static partial class RecoveryCenter {
        private static string ReceiptFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Branding.ProductName, "Recovery", "Receipts");
        private static readonly byte[] ReceiptPurpose = "VHD Studio verified SHA-256 backup receipt v1"u8.ToArray();

        // These short filename hints let Browse search beyond the recent list without decrypting
        // every receipt. A name alone can never establish a match, much less verify a backup.
        private static string Hint(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())).AsSpan(0, 12));

        private static bool ValidReceipt(Entry entry) {
            if (entry is not { Metadata: false, Source.Length: > 0 and <= 32767 } || entry.Time == default
                || entry.Source.Any(char.IsControl) || !IsImage(entry.Location) || !ValidHash(entry.Sha256)) { return false; }
            if (entry.Identity == null) { return true; }
            try { return PathGuard.FileIdentity.Parse(entry.Identity).Token == entry.Identity; }
            catch (ArgumentException) { return false; }
        }

        internal static bool SaveReceipt(string folder, Entry entry) {
            if (!ValidReceipt(entry)) { return false; }
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(entry, Json), ReceiptPurpose, DataProtectionScope.CurrentUser);
            PathGuard.EnsureNoReparsePoints(folder, includeLast: true);
            Directory.CreateDirectory(folder);
            using var root = PathGuard.Open(folder, directory: true, rejectHardLinks: true);
            string id = Guid.NewGuid().ToString("N");
            var temp = Path.Combine(root.FinalPath, id + ".tmp");
            var path = Path.Combine(root.FinalPath, $"{Hint(entry.Identity ?? "")}-{Hint(entry.Location)}-{id}.receipt");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            // Only publish complete records. Never replace a receipt or clean up a path after losing its handle.
            File.Move(temp, path, overwrite: false);
            return ReadReceipt(path) == entry;
        }

        private static Entry ReadReceipt(string path) {
            try {
                using var file = OpenRead(path);
                if (file.Length is <= 0 or > 512 * 1024) { return null; }
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                var plain = ProtectedData.Unprotect(bytes, ReceiptPurpose, DataProtectionScope.CurrentUser);
                var entry = JsonSerializer.Deserialize<Entry>(plain, Json);
                return ValidReceipt(entry) ? entry : null;
            } catch (Exception ex) when (Unavailable(ex) || ex is CryptographicException) { return null; }
        }

        internal static Entry FindReceipt(Entry selection, CancellationToken token) {
            if (selection.Metadata) { return selection; }
            return MatchReceipt(selection, ReadReceipts(ReceiptFolder, token, selection).Concat(Receipts()));
        }

        internal static IEnumerable<Entry> ReadReceipts(string folder, CancellationToken token, Entry selection = null) {
            // When listing history use the newest files only, without probing any recorded image path.
            // A manual selection can match any age by stable file identity or the original filename.
            token.ThrowIfCancellationRequested();
            var files = new PriorityQueue<string, DateTime>();
            var identity = selection == null ? null : IdentityHint(selection.Location);
            var prefix = identity == null ? null : Hint(identity) + "-";
            var name = selection == null ? null : "-" + Hint(selection.Location) + "-";
            try {
                using var root = PathGuard.Open(folder, directory: true, rejectHardLinks: true);
                foreach (var file in new DirectoryInfo(root.FinalPath).EnumerateFiles("*.receipt")) {
                    token.ThrowIfCancellationRequested();
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0) { continue; }
                    if (selection != null && (prefix == null || !file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        && !file.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) { continue; }
                    files.Enqueue(file.FullName, file.CreationTimeUtc);
                    if (selection == null && files.Count > 200) { files.Dequeue(); }
                }
            } catch (Exception ex) when (Unavailable(ex)) { }
            foreach (var file in files.UnorderedItems) {
                token.ThrowIfCancellationRequested();
                if (ReadReceipt(file.Element) is Entry entry) { yield return entry; }
            }
        }
    }
}
