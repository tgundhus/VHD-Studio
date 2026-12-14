using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace VhdAttach {
    /// <summary>Two independently authenticated checkpoints. The caller owns and locks the receipt handle.</summary>
    internal sealed class BackupCheckpoints {
        private const int PageSize = 4096;
        private const int DigestSize = SHA256.HashSizeInBytes;
        private static ReadOnlySpan<byte> Magic => "VHDCHK02"u8;
        private static readonly byte[] Empty = SHA256.HashData(Array.Empty<byte>());

        private sealed record Checkpoint(int Slot, long Offset, byte[] Digest);
        private readonly SafeFileHandle Receipt;
        private readonly byte[] Binding;
        private Checkpoint Current;

        private BackupCheckpoints(SafeFileHandle receipt, byte[] binding, Checkpoint current) {
            Receipt = receipt;
            Binding = binding;
            Current = current;
        }

        internal long Offset => Current?.Offset ?? 0;
        internal bool Legacy => Binding == null;

        internal static BackupCheckpoints Open(SafeFileHandle receipt, byte[] identity, bool resume, bool allowLegacy) {
            var identityHash = SHA256.HashData(identity);
            long length = RandomAccess.GetLength(receipt);
            if (!resume) {
                if (length != 0) { throw new IOException("A new backup requires an empty resume record."); }
                var header = new byte[PageSize];
                Magic.CopyTo(header);
                Seal(header.AsSpan(Magic.Length), identityHash, null);
                RandomAccess.SetLength(receipt, 3 * PageSize);
                RandomAccess.Write(receipt, header, 0);
                new BackupCheckpoints(receipt, SHA256.HashData(header), null).Save(0, Empty);
                // Verify the immutable identity page as well as the initial checkpoint.
                return Open(receipt, identity, resume: true, allowLegacy: false);
            }

            if (length is <= 0 or > 512 * 1024) { throw InvalidReceipt(); }
            var page = Read(receipt, 0, (int)Math.Min(PageSize, length));
            if (!page.AsSpan().StartsWith(Magic)) {
                // Version 1 only protected the full identity. It has no durable offset, so its entire
                // partial file must still be compared to the original. Never update it in place.
                if (!allowLegacy || !Matches(Unprotect(Read(receipt, 0, (int)length), null), identity)) { throw InvalidReceipt(); }
                return new BackupCheckpoints(receipt, null, null);
            }
            if (length is < 2 * PageSize or > 3 * PageSize ||
                !Matches(Unseal(page.AsSpan(Magic.Length), null), identityHash)) { throw InvalidReceipt(); }

            // The protected header has a fresh DPAPI salt. Binding each slot to the entire header
            // also prevents copying a checkpoint between receipts for the same source.
            var result = new BackupCheckpoints(receipt, SHA256.HashData(page), null);
            var first = result.ReadSlot(0);
            var second = length == 3 * PageSize ? result.ReadSlot(1) : null;
            if (first == null && second == null) { throw InvalidReceipt(); }
            if (first != null && second != null && first.Offset == second.Offset && !Matches(first.Digest, second.Digest)) {
                throw InvalidReceipt();
            }
            result.Current = first == null || second?.Offset > first.Offset ? second : first;
            return result;
        }

        /// <summary>Called after the corresponding output bytes have been flushed to storage.</summary>
        internal void Save(long offset, byte[] prefixSha256) {
            if (Legacy) { return; }
            if (offset < Offset || prefixSha256?.Length != DigestSize) { throw InvalidReceipt(); }
            if (Current != null && offset == Offset) { ValidatePrefix(prefixSha256); return; }

            // Offsets only advance, so the highest authenticated offset is the newest. Leave the
            // previously flushed slot untouched until the next full page is durable and verified.
            int slot = Current?.Slot == 0 ? 1 : 0;
            var data = new byte[sizeof(long) + DigestSize];
            BinaryPrimitives.WriteInt64LittleEndian(data, offset);
            prefixSha256.CopyTo(data, sizeof(long));
            var page = new byte[PageSize];
            Seal(page, data, Binding);
            RandomAccess.Write(Receipt, page, (slot + 1) * PageSize);
            RandomAccess.FlushToDisk(Receipt);
            var saved = ReadSlot(slot);
            if (saved?.Offset != offset || !Matches(saved.Digest, prefixSha256)) { throw InvalidReceipt(); }
            Current = saved;
        }

        internal void ValidatePrefix(byte[] prefixSha256) {
            if (!Legacy && !Matches(Current.Digest, prefixSha256)) {
                throw new IOException("The saved backup data does not match its verified checkpoint. Choose a new backup name.");
            }
        }

        internal void Confirm(byte[] identity) {
            var saved = Open(Receipt, identity, resume: true, allowLegacy: Legacy);
            if (saved.Legacy != Legacy || saved.Offset != Offset || (!Legacy && !Matches(saved.Binding, Binding))) { throw InvalidReceipt(); }
            if (!Legacy) { ValidatePrefix(saved.Current.Digest); }
        }

        // Irreversibly retire this one-shot checkpoint before any signature change or log write.
        // A crash or a failed cleanup must never leave a reusable replay authorization.
        internal void MarkReplayStarted() {
            if (Legacy || Offset == 0) { throw InvalidReceipt(); }
            var started = new byte[PageSize];
            "STARTED!"u8.CopyTo(started);
            RandomAccess.Write(Receipt, started, 0);
            RandomAccess.FlushToDisk(Receipt);
            if (!Matches(started, Read(Receipt, 0, started.Length))) { throw InvalidReceipt(); }
        }

        private Checkpoint ReadSlot(int slot) {
            var page = Read(Receipt, (slot + 1) * PageSize, PageSize);
            var data = Unseal(page, Binding);
            if (data?.Length != sizeof(long) + DigestSize) { return null; }
            long offset = BinaryPrimitives.ReadInt64LittleEndian(data);
            var digest = data[sizeof(long)..];
            if (offset < 0 || (offset == 0 && !Matches(digest, Empty))) { return null; }
            return new Checkpoint(slot, offset, digest);
        }

        private static void Seal(Span<byte> page, byte[] data, byte[] binding) {
            byte[] blob;
            try { blob = ProtectedData.Protect(data, binding, DataProtectionScope.CurrentUser); }
            catch (CryptographicException error) { throw new IOException("Could not protect the backup resume record.", error); }
            if (blob.Length > page.Length - sizeof(int)) { throw InvalidReceipt(); }
            BinaryPrimitives.WriteInt32LittleEndian(page, blob.Length);
            blob.CopyTo(page[sizeof(int)..]);
        }

        private static byte[] Unseal(ReadOnlySpan<byte> page, byte[] binding) {
            int count = BinaryPrimitives.ReadInt32LittleEndian(page);
            var payload = page[sizeof(int)..];
            if (count <= 0 || count > payload.Length || payload[count..].ContainsAnyExcept((byte)0)) { return null; }
            return Unprotect(payload[..count].ToArray(), binding);
        }

        private static byte[] Unprotect(byte[] data, byte[] binding) {
            try { return ProtectedData.Unprotect(data, binding, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { return null; }
        }

        private static byte[] Read(SafeFileHandle handle, long offset, int length) {
            var buffer = new byte[length];
            for (int done = 0; done < length;) {
                int count = RandomAccess.Read(handle, buffer.AsSpan(done), offset + done);
                if (count == 0) { throw InvalidReceipt(); }
                done += count;
            }
            return buffer;
        }

        private static bool Matches(byte[] first, byte[] second) =>
            first != null && second != null && CryptographicOperations.FixedTimeEquals(first, second);

        private static IOException InvalidReceipt() =>
            new("Could not verify the partial backup record. Use the original files, Windows account and computer, or choose a new backup name.");
    }
}
