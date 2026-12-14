using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using VhdAttachCommon;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal interface ISafeRemovalDrive {
        string[] Images { get; }
        void Recheck(string imagePath);
        void VerifyDetached(string imagePath);
        void Eject();
    }

    // A service reply or a successful password dialog alone cannot authorize ejection.
    // Verify each result independently and let Windows veto the final removal.
    internal sealed class SafeRemoval(Func<string, PipeResponse> safeDetach, Func<string, DialogResult> detachAndLock,
        Func<string, bool> isLocked, Action checkPreviousSessions, Action<string> report) {

        internal int VerifiedCount { get; private set; }

        internal void Run(ISafeRemovalDrive drive) {
            VerifiedCount = 0;
            if (drive.Images.Length > 0) { checkPreviousSessions(); }
            foreach (var path in drive.Images) {
                bool vsux = VsuxOperations.IsVsuxPath(path);
                report((vsux ? "Detaching and locking " : "Detaching ") + Path.GetFileName(path) + "…");
                drive.Recheck(path);
                if (vsux) {
                    var result = detachAndLock(path);
                    if (result != DialogResult.OK) {
                        var reason = result == DialogResult.Cancel ? "Detach and lock was cancelled." : "Detach and lock failed.";
                        throw new IOException(reason + " Check the image in VHD Studio before disconnecting.\n\n" + path);
                    }
                } else {
                    var response = safeDetach(path);
                    if (response.IsError) {
                        var reason = response.IsInUse ? "Close open files and Explorer windows, then refresh." : "Detach was not confirmed.";
                        throw new IOException(reason + "\n\n" + path + "\n\n" + response.Message);
                    }
                }
                drive.VerifyDetached(path);
                if (vsux) { RequireLocked(path, isLocked); }
                VerifiedCount++;
            }

            report("Checking the drive again and requesting removal from Windows…");
            checkPreviousSessions();
            foreach (var path in drive.Images.Where(VsuxOperations.IsVsuxPath)) { RequireLocked(path, isLocked); }
            drive.Eject();
        }

        // A previous lock attempt can leave a detached, unmasked file. It will no longer
        // appear in the list of attached images. Inspect only local files on this device.
        internal static void CheckPreviousSessions(IEnumerable<string> candidates, Func<string, bool> onDrive,
            string[] attached, Func<string, bool> isLocked, IEnumerable<ImageSession.Candidate> recorded = null) {
            var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in recorded ?? []) {
                if (!VsuxOperations.IsVsuxPath(image.Path)) { continue; }
                if (!onDrive(image.Path)) { throw new IOException("The recorded VSUX volume changed. Refresh before removing the drive."); }
                if (attached.Contains(image.Path, StringComparer.OrdinalIgnoreCase)) { continue; }
                // A confirmed session is authoritative. Refuse a rename or replacement
                // between discovery and the signature check, even if the old name is gone.
                using var guard = PathGuard.Open(image.Path, directory: false, rejectHardLinks: true);
                using var pin = File.OpenHandle(guard.FinalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (PathGuard.GetIdentity(pin) != image.Identity) { throw new IOException("The recorded VSUX file changed. Refresh before removing the drive."); }
                RequireLocked(guard.FinalPath, isLocked);
                checkedPaths.Add(guard.FinalPath);
            }
            // Window selections without a recorded session can be stale after a rename.
            foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase)) {
                if (string.IsNullOrWhiteSpace(candidate) || !Path.IsPathFullyQualified(candidate)
                    || candidate[1] != ':' || !VsuxOperations.IsVsuxPath(candidate)) { continue; }
                var path = Path.GetFullPath(candidate);
                if (!onDrive(path) || checkedPaths.Contains(path) || attached.Contains(path, StringComparer.OrdinalIgnoreCase)) { continue; }
                try { RequireLocked(path, isLocked); }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        private static void RequireLocked(string path, Func<string, bool> isLocked) {
            bool locked;
            try { locked = isLocked(path); }
            catch (Exception error) when (error is not (FileNotFoundException or DirectoryNotFoundException)) {
                throw new IOException("Could not verify the VSUX lock. Check the image in VHD Studio.\n\n" + path + "\n\n" + error.Message, error);
            }
            if (!locked) {
                throw new IOException("This VSUX image is still unlocked. Open it in VHD Studio and use Detach & lock.\n\n" + path);
            }
        }
    }
}
