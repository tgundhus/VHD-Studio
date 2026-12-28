using System.Security.Cryptography;
using System.Text.Json;

namespace VhdStudio.Vsux;

/// <summary>A writer or lock prevented a reliable offline log check.</summary>
public sealed class VsuxImageInUseException : IOException {
    internal VsuxImageInUseException(IOException cause)
        : base("The image is in use. If attached, use Detach & lock first. Otherwise close programs using the image and try again.", cause) { }
}

public static class VsuxOperations {
    public static bool IsVsuxPath(string path) => string.Equals(Path.GetExtension(path), ".vsux", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks an existing file or folder against VSUX backing-volume requirements without opening an image.
    /// Returns the Windows disk numbers for its volume, or an empty list when extents are unavailable.
    /// </summary>
    public static IReadOnlyList<uint> CheckBackingVolume(string path) =>
        NativeDisk.EnsurePhysicalBackingVolume(path, includeExtents: true);

    /// <summary>Inspects the pending-log flag without opening the Windows virtual-disk provider or writing the image.</summary>
    /// <exception cref="VsuxImageInUseException">A live writer can legitimately have an active log.</exception>
    public static bool NeedsLogReplay(string containerPath) {
        const int sharingViolation = unchecked((int)0x80070020);
        const int lockViolation = unchecked((int)0x80070021);
        try {
            using var image = SignatureFile.Open(ContainerPath(containerPath), allowDamagedSignature: true,
                allowPendingLog: true, exclusive: false, readOnly: true);
            return image.NeedsLogReplay;
        } catch (IOException error) when (error.HResult is sharingViolation or lockViolation) {
            throw new VsuxImageInUseException(error);
        }
    }

    /// <summary>Captures the identity while the caller still holds its verified copy open against writes and replacement.</summary>
    public static string GetRecoveryCopyIdentity(string recoveryCopyPath) {
        using var image = SignatureFile.Open(RecoveryCopyPath(recoveryCopyPath), allowDamagedSignature: true, allowPendingLog: true, exclusive: false);
        return image.FileIdentity;
    }

    /// <summary>
    /// Repairs only a new, verified .vhdx working copy. The caller must preserve the original image.
    /// Recovery does not attach the copy, repair its filesystem or remove password metadata.
    /// </summary>
    public static void RecoverVhdxCopy(string recoveryCopyPath, string expectedFileIdentity, DateTime expectedWriteTimeUtc,
        long expectedLength, Action beforeChange) {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedFileIdentity);
        ArgumentNullException.ThrowIfNull(beforeChange);
        NativeDisk.RequireElevation();
        var path = RecoveryCopyPath(recoveryCopyPath);
        using var folder = SignatureFile.PinDirectory(path);
        NativeDisk.EnsurePhysicalBackingVolume(path);
        try {
            string identity;
            Guid diskId;
            using (var image = SignatureFile.Open(path, allowDamagedSignature: true, allowPendingLog: true)) {
                if (!string.Equals(image.FileIdentity, expectedFileIdentity, StringComparison.Ordinal)) { throw new IOException("The verified recovery copy was replaced. Recovery stopped before changing its signature."); }
                if (image.Length != expectedLength || image.LastWriteTimeUtc != expectedWriteTimeUtc || !image.NeedsLogReplay) {
                    throw new IOException("The verified recovery copy changed or no longer needs log replay. Recovery stopped before changing its signature.");
                }
                identity = image.FileIdentity;
                diskId = image.DiskId;
                beforeChange();
                image.SetLocked(false);
            }
            // Deny deletion/replacement while Windows opens the same validated copy for replay.
            using (var guard = SignatureFile.Open(path, allowDamagedSignature: true, allowPendingLog: true, exclusive: false)) {
                MatchIdentity(guard, identity, diskId);
                if (!guard.HasNormalSignature) { throw new IOException("The recovery copy's signature changed before replay."); }
                NativeDisk.ReplayLog(path);
            }
            using var recovered = SignatureFile.Open(path, allowDamagedSignature: true);
            MatchIdentity(recovered, identity, diskId);
            if (!recovered.HasNormalSignature) { throw new IOException("The recovery copy does not have the normal VHDX signature."); }
        } catch (Exception error) {
            throw new IOException($"Recovery did not finish. Keep the original image and the working copy at '{path}'. Do not attach the copy read/write or initialize or format it. {error.Message}", error);
        }
    }

    public static VsuxInfo GetInfo(string containerPath) {
        var path = ContainerPath(containerPath);
        using var image = SignatureFile.Open(path, allowPendingLog: true, exclusive: false);
        if (image.EmbeddedPasswordRecord is { } record) { PasswordDescriptor.FromEmbeddedRecord(record).Match(image); }
        var attachedPath = image.IsLocked ? null : NativeDisk.GetAttachedPath(path);
        return new VsuxInfo(image.IsLocked, attachedPath != null, attachedPath, image.DiskId, image.Length) {
            HasEmbeddedPassword = image.EmbeddedPasswordRecord != null
        };
    }

    public static void Protect(string imagePath, string containerPath, string password) {
        PasswordDescriptor.CheckNewPassword(password);
        var source = SignatureFile.ValidatePath(imagePath);
        var target = ContainerPath(containerPath);
        if (!source.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Choose a standalone .vhdx image."); }
        SameDirectory(source, target);
        RequireNew(target);
        using var folder = SignatureFile.PinDirectory(source);
        string identity;
        Guid diskId;
        byte[] record;
        using (var image = SignatureFile.Open(source)) {
            if (image.IsLocked) { throw new InvalidDataException("The source image is already masked."); }
            if (image.EmbeddedPasswordRecord != null) { throw new InvalidDataException("The image already contains VSUX credentials. Use its VSUX operations or standalone recovery."); }
            identity = image.FileIdentity;
            diskId = image.DiskId;
            record = PasswordDescriptor.CreateEmbedded(image, password).ToEmbeddedRecord();
        }
        NativeDisk.EnsureDetached(source);
        try {
            WriteEmbedded(source, identity, diskId, record);
            using var image = SignatureFile.Open(source, allowRename: true);
            MatchIdentity(image, identity, diskId);
            RequireEmbedded(image, record).Verify(password);
            image.MoveTo(target); // Rename this verified handle, never a subsequently substituted path.
            image.SetLocked(true);
        } catch (Exception ex) {
            throw Incomplete("Protection", source, target, ex);
        }
    }

    public static void Unlock(string containerPath, string password) => UnlockAuthenticated(ContainerPath(containerPath), password);

    private static UnlockSessionReceipt UnlockAuthenticated(string path, string password, Action? beforeUnlock = null) {
        using var folder = SignatureFile.PinDirectory(path);
        using var image = SignatureFile.Open(path);
        var descriptor = PasswordDescriptor.ForImage(image, path);
        descriptor.Verify(password); // Raw bounded read and password verification happen before any write.
        var receipt = UnlockSessionReceipt.Capture(image, descriptor);
        beforeUnlock?.Invoke();
        if (image.IsLocked) { image.SetLocked(false); }
        return receipt;
    }

    public static void Attach(string containerPath, string password, bool readOnly = false, Action? beforeUnlock = null) {
        NativeDisk.RequireElevation();
        var path = ContainerPath(containerPath);
        using var folder = SignatureFile.PinDirectory(path);
        NativeDisk.EnsurePhysicalBackingVolume(path);
        var receipt = UnlockAuthenticated(path, password, beforeUnlock);
        try {
            // Hold the authenticated file in place while Windows opens it for mounting.
            using var image = SignatureFile.Open(path, allowPendingLog: true, exclusive: false);
            if (image.IsLocked || !receipt.Matches(image, PasswordDescriptor.ForImage(image, path))) {
                throw new IOException("The authenticated image changed before mounting.");
            }
            NativeDisk.Mount(path, readOnly);
            UnlockSessionStore.Save(receipt);
        }
        catch (Exception ex) {
            throw new IOException("Attach failed after the signature was restored. The image may be unlocked or attached; use Status, then Detach & lock. " + ex.Message, ex);
        }
    }

    public static bool HasUnlockSession(string containerPath) {
        try {
            var path = ContainerPath(containerPath);
            using var image = SignatureFile.Open(path, allowPendingLog: true, exclusive: false);
            var receipt = UnlockSessionStore.Read(image.DiskId);
            if (image.IsLocked) { UnlockSessionStore.Clear(image.DiskId, image.FileIdentity); return false; }
            return receipt != null && receipt.Matches(image, PasswordDescriptor.ForImage(image, path));
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or CryptographicException or JsonException or System.ComponentModel.Win32Exception or System.Security.SecurityException) {
            // An unavailable or unverifiable receipt falls back to the password prompt.
        }
        return false;
    }

    public static void Lock(string containerPath, string password) {
        ArgumentNullException.ThrowIfNull(password);
        DetachAndLock(containerPath, password);
    }

    public static void LockUsingSession(string containerPath) => DetachAndLock(containerPath, password: null);

    public static bool IsLockedForRemoval(string path) {
        using var image = SignatureFile.Open(ContainerPath(path), allowPendingLog: true, exclusive: false, readOnly: true);
        return image.IsLocked;
    }

    // Run the selection check while the authenticated file is pinned, even after a UAC or password prompt.
    public static void LockForRemoval(string path, string? password, Action verifySelection) =>
        DetachAndLock(path, password, verifySelection ?? throw new ArgumentNullException(nameof(verifySelection)));

    /// <summary>Lock using a password or, if null, a verified unlock session.</summary>
    /// <returns>True only for a verified detach followed by a successful lock. False if already detached.</returns>
    public static bool DetachAndLock(string containerPath, string? password, Action? verifySelection = null) =>
        DetachAndLock(containerPath, password, verifySelection, null);

    public static bool DetachAndLock(string containerPath, string? password, Action? verifySelection, Guid? expectedDiskId) {
        var path = ContainerPath(containerPath);
        using var folder = SignatureFile.PinDirectory(path);
        UnlockSessionReceipt receipt;
        bool didDetach;
        using (var image = SignatureFile.Open(path, allowPendingLog: true, exclusive: false)) {
            if (expectedDiskId.HasValue && image.DiskId != expectedDiskId.Value) {
                throw new IOException("The VSUX disk identifier changed. Refresh the drive list before trying again.");
            }
            var descriptor = PasswordDescriptor.ForImage(image, path);
            if (password != null) {
                descriptor.Verify(password);
                receipt = UnlockSessionReceipt.Capture(image, descriptor);
            } else {
                receipt = UnlockSessionStore.Read(image.DiskId) ?? throw new UnauthorizedAccessException("Enter the drive password to detach and lock this image.");
                if (!receipt.Matches(image, descriptor)) { throw new UnauthorizedAccessException("The unlock session does not match this image. Enter the drive password."); }
            }
            verifySelection?.Invoke();
            didDetach = !image.IsLocked && NativeDisk.Detach(path);
        }
        using var detached = SignatureFile.Open(path);
        var currentDescriptor = PasswordDescriptor.ForImage(detached, path);
        if (!receipt.Matches(detached, currentDescriptor)) { throw new IOException("The file identity or password information changed. The signature was not modified."); }
        // Recheck authentication after safe detach and under the exclusive write handle.
        if (password != null) { currentDescriptor.Verify(password); }
        if (!detached.IsLocked) { detached.SetLocked(true); }
        UnlockSessionStore.Clear(detached.DiskId, receipt.FileIdentity);
        return didDetach;
    }

    public static void MakeSelfContained(string containerPath, string password) {
        var path = ContainerPath(containerPath);
        using var folder = SignatureFile.PinDirectory(path);
        string identity;
        Guid diskId;
        bool wasLocked;
        byte[] record;
        using (var image = SignatureFile.Open(path)) {
            PasswordDescriptor.ForImage(image, path).Verify(password);
            if (image.EmbeddedPasswordRecord != null) { return; }
            identity = image.FileIdentity;
            diskId = image.DiskId;
            wasLocked = image.IsLocked;
            record = PasswordDescriptor.CreateEmbedded(image, password).ToEmbeddedRecord();
        }
        if (!wasLocked) { NativeDisk.EnsureDetached(path); }
        try {
            using (var image = SignatureFile.Open(path)) {
                MatchIdentity(image, identity, diskId);
                PasswordDescriptor.ForImage(image, path).Verify(password);
                if (wasLocked) { image.SetLocked(false); }
            }
            WriteEmbedded(path, identity, diskId, record);
            using var result = SignatureFile.Open(path);
            MatchIdentity(result, identity, diskId);
            RequireEmbedded(result, record).Verify(password);
            if (wasLocked) { result.SetLocked(true); }
            // The original recovery file is retained; it is no longer consulted.
        } catch (Exception ex) { throw Incomplete("Making VSUX self-contained", path, path, ex); }
    }

    public static void ConvertToVhdx(string containerPath, string destination, string password) {
        var path = ContainerPath(containerPath);
        var target = SignatureFile.ValidatePath(destination);
        if (!target.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Choose a new .vhdx filename."); }
        SameDirectory(path, target);
        RequireNew(target); // Destination collisions never reach authentication or an image write.
        using var folder = SignatureFile.PinDirectory(path);
        string identity;
        Guid diskId;
        bool embedded;
        using (var image = SignatureFile.Open(path, allowRename: true)) {
            PasswordDescriptor.ForImage(image, path).Verify(password);
            identity = image.FileIdentity;
            diskId = image.DiskId;
            embedded = image.EmbeddedPasswordRecord != null;
            // The exclusive file open rejects an attached image. Renaming first
            // means even a destination created after preflight cannot cause a write.
            image.MoveTo(target);
            try { if (image.IsLocked) { image.SetLocked(false); } }
            catch (Exception ex) { throw Incomplete("Conversion", path, target, ex); }
        }
        try {
            NativeDisk.EnsureDetached(target);
            if (embedded) {
                using (var guard = SignatureFile.Open(target, exclusive: false)) {
                    MatchIdentity(guard, identity, diskId);
                    PasswordDescriptor.ForImage(guard, path).Verify(password);
                    NativeDisk.DeletePasswordMetadata(target);
                }
            }
            using var result = SignatureFile.Open(target);
            MatchIdentity(result, identity, diskId);
            if (result.IsLocked || result.EmbeddedPasswordRecord != null) { throw new IOException("The converted image did not pass verification."); }
            UnlockSessionStore.Clear(diskId, identity);
            // Never delete or overwrite an original recovery file or a user's backup.
        } catch (Exception ex) { throw Incomplete("Conversion", path, target, ex); }
    }

    public static void ExportRecoveryBackup(string containerPath, string destination) {
        var path = ContainerPath(containerPath);
        var target = SignatureFile.ValidatePath(destination);
        if (!target.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Choose a new recovery filename with the .json extension."); }
        RequireNew(target);
        using var folder = SignatureFile.PinDirectory(target);
        using var image = SignatureFile.Open(path); // A stable diagnostic snapshot requires detachment and exclusivity.
        var snapshot = image.Snapshot();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new {
            format = "VSUX-recovery-backup-2", diskId = image.DiskId, imageLength = image.Length,
            createdUtc = DateTimeOffset.UtcNow, isLocked = image.IsLocked,
            headerSnapshot = snapshot, snapshotSha256 = SHA256.HashData(snapshot),
            note = "Optional diagnostics only. Never restore this snapshot over a current image. Standalone recovery does not require this file."
        }, new JsonSerializerOptions { WriteIndented = true });
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
        output.Position = 0;
        var readBack = new byte[bytes.Length];
        output.ReadExactly(readBack);
        if (output.Length != bytes.Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), SHA256.HashData(readBack))) { throw new IOException("Recovery file read-back verification failed. The image was not changed."); }
    }

    public static string Status(string containerPath) {
        var info = GetInfo(containerPath);
        var credentials = info.HasEmbeddedPassword ? " Password information is stored inside this file." : " Earlier format: keep the original recovery file for password use until you make the image self-contained.";
        if (info.IsLocked) { return "Locked VSUX signature. Data is not encrypted." + credentials; }
        return (info.IsAttached ? $"Attached at {info.AttachedPath}. Use Detach & lock to lock it." : "Unlocked and detached. The standard VHDX signature is present.") + credentials;
    }

    private static void WriteEmbedded(string path, string identity, Guid diskId, byte[] record) {
        using (var guard = SignatureFile.Open(path, exclusive: false)) {
            MatchIdentity(guard, identity, diskId);
            if (guard.IsLocked) { throw new IOException("Windows metadata requires the ordinary VHDX signature."); }
            if (guard.EmbeddedPasswordRecord != null) { throw new IOException("The image acquired an embedded VSUX record during the operation. It was not overwritten."); }
            NativeDisk.SetPasswordMetadata(path, record);
        }
        using var verified = SignatureFile.Open(path);
        MatchIdentity(verified, identity, diskId);
        RequireEmbedded(verified, record);
    }

    private static PasswordDescriptor RequireEmbedded(SignatureFile image, byte[] expected) {
        if (image.EmbeddedPasswordRecord is not { } bytes || !bytes.AsSpan().SequenceEqual(expected)) { throw new IOException("The embedded VSUX record did not pass raw read-back verification."); }
        var descriptor = PasswordDescriptor.FromEmbeddedRecord(bytes);
        descriptor.Match(image);
        return descriptor;
    }

    private static void MatchIdentity(SignatureFile image, string identity, Guid diskId) {
        if (image.FileIdentity != identity || image.DiskId != diskId) { throw new IOException("The image identity changed. The operation was stopped."); }
    }

    private static void SameDirectory(string source, string target) {
        if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Choose a destination in the same folder. This operation renames the image without copying its data."); }
    }

    private static void RequireNew(string target) {
        if (File.Exists(target) || Directory.Exists(target)) { throw new IOException("The destination already exists. Nothing will be overwritten."); }
    }

    private static IOException Incomplete(string operation, string source, string target, Exception error) => new(
        $"{operation} did not finish. Keep any files at '{source}' and '{target}' and any original recovery file. Do not assume the image is locked; check its signature/status or use standalone recovery. {error.Message}", error);

    private static string ContainerPath(string path) {
        var full = SignatureFile.ValidatePath(path);
        if (!full.EndsWith(".vsux", StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Choose a .vsux container."); }
        return full;
    }

    private static string RecoveryCopyPath(string path) {
        var full = SignatureFile.ValidatePath(path);
        if (!full.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Recovery requires a separate verified .vhdx copy; the original VSUX must be preserved.", nameof(path)); }
        return full;
    }
}

public sealed record VsuxInfo(bool IsLocked, bool IsAttached, string? AttachedPath, Guid DiskId, long Length) {
    public bool HasEmbeddedPassword { get; init; }
    public bool RequiresCompanion => !HasEmbeddedPassword;
}
