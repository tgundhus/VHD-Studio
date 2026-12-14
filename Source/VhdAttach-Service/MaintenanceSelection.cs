using System;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VhdAttachCommon {

    /// <summary>
    /// Keeps the selected image and any parent unchanged while confirming an in-place operation
    /// and copying and verifying its backup. Windows needs write sharing only at the final handoff.
    /// </summary>
    internal sealed class MaintenanceSelection : IDisposable {
        private readonly Image Source;
        private readonly Image Parent;
        private readonly Func<string, ImageSession> GetSession;
        private SafeFileHandle Backup;
        private string BackupPath;
        private Image BackupOf;
        private bool BackupReady;
        internal bool HasVerifiedBackup => this.BackupReady && this.Backup is { IsClosed: false };
        private bool Started;

        internal MaintenanceSelection(string source, string parent = null, bool waitForShutdown = false, Func<string, ImageSession> getSession = null) {
            this.Source = new Image(source);
            this.Parent = parent == null ? null : new Image(parent);
            this.GetSession = getSession ?? ImageSession.ForImage;
            if (waitForShutdown) { CheckSessions(); } // Refuse before asking the user to stop WSL.
            else { LockImages(); }
        }

        // Explicit log recovery has its own consent and backup checks. Ordinary maintenance
        // must wait for a read-only inspection and a confirmed detach of an interrupted image.
        internal static void RequireCleanSession(string path, Func<string, ImageSession> getSession = null) =>
            (getSession ?? ImageSession.ForImage)(Path.GetFullPath(path))?.RequireReadOnly(readOnly: false);

        private void CheckSessions() {
            RequireCleanSession(this.Source.FileName, this.GetSession);
            if (this.Parent != null) { RequireCleanSession(this.Parent.FileName, this.GetSession); }
        }

        // A running WSL image may allow only attribute access until the user approves shutdown.
        internal void LockImages() {
            try {
                this.Source.Lock();
                this.Parent?.Lock();
                CheckSessions();
            } catch {
                Dispose();
                throw;
            }
        }

        internal string CreateBackup(string source, string destination, IProgress<VirtualDiskProgress> progress, CancellationToken token,
            bool resume = false, Func<string, long, bool> confirmTail = null, Action<string> recordHash = null) {
            if (this.BackupOf != null || this.Started) { throw new InvalidOperationException("Select the image again before starting a new backup."); }
            this.BackupOf = this.Parent != null && this.Parent.IsPath(source) ? this.Parent : this.Source;
            this.BackupOf.Verify(source);
            var sha256 = VirtualDiskBackup.CreateMaintenanceBackup(source, destination, progress, token, resume, forReplay: false, () => {
                // This overlaps the checksum reader, so another process cannot replace or edit the verified copy.
                try {
                    this.Backup = File.OpenHandle(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
                    this.BackupPath = Path.GetFullPath(destination);
                } catch (Exception error) {
                    throw new IOException("The verified backup could not be protected. The operation stopped. Keep the copy at " + destination, error);
                }
            }, confirmTail, recordHash);
            this.BackupReady = true;
            return sha256;
        }

        internal void BeginChange(string source, string parent = null, bool merge = false) {
            var target = merge ? this.Parent : this.Source;
            if (this.Started || (this.BackupOf != null && (this.BackupOf != target || !this.BackupReady || this.Backup == null || this.Backup.IsClosed))) {
                throw new InvalidOperationException("The selected image or backup cannot be confirmed. No change was started.");
            }
            if ((this.Parent == null) != (parent == null) || (merge && this.Parent == null)) {
                throw new IOException("The selected parent changed. Select the image again.");
            }

            // Verify both paths before letting either file change. A parent used only for re-linking remains read-only.
            this.Source.Verify(source);
            this.Parent?.Verify(parent);
            this.Source.Pin();
            if (merge) { this.Parent.Pin(); }
            if (this.BackupOf != null && PathGuard.GetIdentity(this.Backup) != PathGuard.GetIdentity(this.BackupPath)) {
                throw new IOException("The backup drive or file changed. No change was started.");
            }
            CheckSessions(); // A session can start during confirmation or a long backup.
            this.Started = true;
            this.Source.AllowWrites();
            if (merge) { this.Parent.AllowWrites(); }
        }

        internal void VerifyMergeParent(string resolvedParent) {
            if (this.Parent == null || string.IsNullOrEmpty(resolvedParent)) {
                throw new IOException("Cannot verify the parent Windows selected. No merge was started.");
            }
            this.Parent.Verify(resolvedParent);
        }

        internal void ReleaseForRecycle(string child) {
            if (!this.Started || this.Parent == null) { throw new InvalidOperationException("The merged child could not be confirmed."); }
            this.Source.Verify(child);
            this.Source.Dispose();
            // The shell cannot recycle a pinned file. Check the name again immediately after releasing the pin.
            if (PathGuard.GetIdentity(child) != this.Source.Identity) { throw new IOException("The child image changed after merging."); }
        }

        public void Dispose() {
            this.Backup?.Dispose();
            this.Parent?.Dispose();
            this.Source.Dispose();
        }

        private sealed class Image : IDisposable {
            internal readonly string FileName;
            internal readonly PathGuard.FileIdentity Identity;
            private SafeFileHandle Reader;
            private SafeFileHandle PinHandle;

            internal Image(string path) {
                this.FileName = Path.GetFullPath(path);
                if (!this.FileName.StartsWith(@"\\", StringComparison.Ordinal)) { PathGuard.EnsureNoReparsePoints(this.FileName, includeLast: true); }
                this.Identity = PathGuard.GetIdentity(this.FileName);
            }

            internal bool IsPath(string path) => string.Equals(this.FileName, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

            internal void Lock() {
                if (this.Reader != null) { throw new InvalidOperationException("The image has already been selected."); }
                this.Reader = File.OpenHandle(this.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
                AssertIdentity(this.Reader);
                if (VhdxHeader.NeedsLogReplay(this.FileName)) {
                    throw new IOException("The selected image has a pending log. Use Repair → Replay log before other operations.");
                }
            }

            internal void Verify(string path) {
                var handle = this.PinHandle ?? this.Reader;
                if (handle == null || handle.IsClosed || !IsPath(path) || PathGuard.GetIdentity(path) != this.Identity) {
                    throw new IOException("The selected image or parent changed. Check the files and select the image again.");
                }
                AssertIdentity(handle);
            }

            internal void Pin() {
                this.PinHandle = File.OpenHandle(this.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                AssertIdentity(this.PinHandle);
            }

            private void AssertIdentity(SafeFileHandle handle) {
                if (PathGuard.GetIdentity(handle) != this.Identity) { throw new IOException("The selected image changed. Select it again."); }
            }

            internal void AllowWrites() => this.Reader.Dispose();

            public void Dispose() {
                this.Reader?.Dispose();
                this.PinHandle?.Dispose();
            }
        }
    }
}
