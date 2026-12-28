using System;
using System.Collections.Generic;
using VhdAttachCommon;

namespace VhdAttachService {
    // Preserve the saved order for the first pass. A slow share's retry delay
    // must not postpone earlier retries of other disks.
    internal sealed class AutoAttachQueue {
        private readonly PriorityQueue<Request, (long Due, int Order)> Pending = new();
        private int Sequence;

        internal AutoAttachQueue(IEnumerable<FileWithOptions> entries, long firstDue = 0) {
            foreach (var file in entries) { Pending.Enqueue(new Request(file, 1), (firstDue, Sequence++)); }
        }

        internal bool Take(long now, out Request request, out int waitMilliseconds) {
            var found = Pending.TryDequeue(out request, out var priority);
            waitMilliseconds = (int)Math.Max(0, priority.Due - now);
            return found;
        }

        internal bool Retry(Request request, long now, Exception error) {
            if (request.Number >= 5 || error is StartupFolderException or ImageChangedException) { return false; }
            int delay = request.File.RetryDelaySeconds;
            if (delay == 0) { delay = 2 * request.Number - 1; }
            Pending.Enqueue(request with { Number = request.Number + 1 }, (now + delay * 1000, Sequence++));
            return true;
        }

        // The current wait is already out of Pending. Leave completed outcomes alone
        // and never replay this queue on a service restart within the same boot.
        internal void Interrupt(Request waiting, IDictionary<string, string> results) {
            string status = $"Interrupted · Service stop or update. Attach manually or restart Windows. · {DateTime.UtcNow:u}";
            results[waiting.File.FileName] = status;
            while (Pending.TryDequeue(out var pending, out _)) { results[pending.File.FileName] = status; }
        }

        internal sealed record Request(FileWithOptions File, int Number) {
            internal (bool Attached, string Status) Attempt(Func<FileWithOptions[]> readSettings, Func<string, bool> isAttached,
                    Func<FileWithOptions, bool> verifyFolder) {
                var queued = File.ToString();
                bool Current() => Array.Exists(readSettings(), saved => saved.FileName == File.FileName && saved.ToString() == queued);
                if (!Current()) { return (false, "Skipped · The startup entry was removed or changed."); }
                if (VsuxGuard.IsVsux(File.FileName)) { return (false, "Skipped · VSUX requires an interactive password prompt."); }
                if (isAttached(File.FileName)) {
                    if (!string.IsNullOrEmpty(File.MountFolder)) {
                        // Once Windows confirms attachment, a failed probe must never queue
                        // another attach. The user may detach the disk before that retry.
                        bool mapped;
                        try { mapped = verifyFolder(File); }
                        catch (Exception error) { throw new StartupFolderException(File.MountFolder, error); }
                        if (!mapped) { throw new StartupFolderException(File.MountFolder); }
                    }
                    return (true, "Already attached");
                }
                return AttachHelper.TryAutoAttach(File, out var reason, Current)
                    ? (true, "Attached")
                    : (false, "Skipped · " + reason);
            }
        }
    }
}
