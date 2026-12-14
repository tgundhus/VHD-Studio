using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    /// <summary>Copies before recovery; no recovery operation writes to the source container.</summary>
    internal static class VsuxRecovery {
        public static void CreateCopy(string sourcePath, string destination, IProgress<VirtualDiskProgress> progress,
            CancellationToken cancellationToken, Action replayStarting = null, bool resume = false, Func<string, long, bool> confirmTail = null,
            bool continueVerified = false, Func<bool> confirmReplay = null) {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(sourcePath);
            var target = Path.GetFullPath(destination);
            if (!VsuxOperations.IsVsuxPath(source) || !string.Equals(Path.GetExtension(target), ".vhdx", StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Choose a VSUX source and a new VHDX destination.");
            }
            using var sourceGuard = PathGuard.Open(source, directory: false, rejectHardLinks: true);
            using var targetFolder = PathGuard.Open(Path.GetDirectoryName(target), directory: true, rejectHardLinks: false);
            if (continueVerified) {
                CopyDestination.FromPath(target, ".vhdx", resume, continueVerified: true);
                ArgumentNullException.ThrowIfNull(confirmReplay);
            } else if (Path.Exists(target)) { throw new IOException("The destination already exists. Nothing will be overwritten."); }
            CopyPreflight.RequireRecoveryFolder(targetFolder.FinalPath);
            source = sourceGuard.FinalPath;
            using var input = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            if (!VsuxOperations.NeedsLogReplay(source)) {
                throw new IOException("The original VSUX no longer has a pending log. No recovery copy was changed.");
            }
            string digest = null;
            string copyIdentity = null;
            DateTime writeTime = default;
            if (!continueVerified) {
                // Capture the exact file while publication still excludes writers.
                digest = ResumableBackup.RunOperation(source, target, resume, ResumableBackup.Purpose.RecoveryCopy,
                    progress, cancellationToken, _ => {
                        copyIdentity = VsuxOperations.GetRecoveryCopyIdentity(target);
                        writeTime = File.GetLastWriteTimeUtc(target);
                    }, confirmTail);
            } else if (VirtualDiskImage.IsAttached(source) || VirtualDiskImage.IsAttached(target)) {
                throw new IOException("Safely detach both images before continuing recovery.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            using var receipt = ResumableBackup.OpenRecoveryRecord(target);
            BackupCheckpoints saved;
            using (var guard = PathGuard.Open(target, directory: false, rejectHardLinks: true))
            using (var output = VirtualDiskBackup.OpenForSequentialRead(guard.FinalPath, FileShare.Read)) {
                var current = VsuxOperations.GetRecoveryCopyIdentity(target);
                if (!continueVerified && (copyIdentity != current || writeTime != File.GetLastWriteTimeUtc(output))) {
                    throw new IOException("The verified recovery copy was replaced or changed. No replay was started.");
                }
                copyIdentity = current;
                writeTime = File.GetLastWriteTimeUtc(output);
                saved = ResumableBackup.VerifyRecoveryRecord(source, target, input, output, receipt, digest, progress, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (continueVerified && !confirmReplay()) { throw new OperationCanceledException(cancellationToken); }
            }
            cancellationToken.ThrowIfCancellationRequested();
            replayStarting?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            // Consume the record only after Windows has granted exclusive access to the same file.
            VsuxOperations.RecoverVhdxCopy(target, copyIdentity, writeTime, RandomAccess.GetLength(input), () => {
                saved.MarkReplayStarted();
                ResumableBackup.RetireRecord(receipt);
            });
        }

        public static RecoveryResult Offer(IWin32Window owner, string sourcePath) {
            try {
                var size = Ui.FormatSize(new FileInfo(sourcePath).Length);
                var message = "Attach stopped because this image has a pending VHDX log, which can follow an interrupted session.\n\n"
                    + "Recover a separate VHDX copy and attach it read-only? VHD Studio verifies the full " + size
                    + " copy before Windows replays its log. The original VSUX stays unchanged.\n\n"
                    + "The recovered copy is unprotected. Copying can be paused. Log replay cannot be interrupted. Recovery cannot restore writes that never reached the drive.";
                var choice = CopyDestination.Choose(owner, Path.ChangeExtension(sourcePath, ".recovered.vhdx"), "Recover a VHDX copy", message, recovery: true);
                if (choice == null) { return new(DialogResult.Cancel); }
                var status = VsuxForm.RunOperation(owner, "Recover", sourcePath, destination: choice.Path, resumeCopy: choice.Resume, continueVerified: choice.ContinueVerified);
                return RecoveryResult.FromOperation(status, choice.Path);
            } catch (Exception error) {
                Medo.MessageBox.ShowError(owner, "Recovery could not start. The original image was not changed.\n\n" + error.Message);
                return new(DialogResult.Abort);
            }
        }
    }
}
