using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using VhdStudio.Vsux;

namespace VhdAttach {
    internal static class CopyPreflight {
        // Called on the guarded, existing folder before creating or resuming any working files.
        // The recovery provider checks the completed image again immediately before replay.
        internal static void RequireRecoveryFolder(string folder) {
            try {
                VsuxOperations.CheckBackingVolume(folder);
            } catch (Exception error) when (error is Win32Exception or NotSupportedException or UnauthorizedAccessException or IOException) {
                throw new IOException("Choose a recovery folder on a local physical drive. Windows must be able to verify that the folder is outside any mounted disk image.\n\n" + error.Message, error);
            }
        }

        internal static bool Confirm(IWin32Window owner, string source, string destination) {
            var warning = Warning(source, destination, VsuxOperations.CheckBackingVolume);
            return warning == null || Medo.MessageBox.ShowQuestion(owner,
                warning + "\n\nFor protection against drive failure, choose a separate physical drive."
                + "\n\nContinue with this destination?\n" + destination,
                "Check copy destination", MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        internal static string Warning(string source, string destination, Func<string, IReadOnlyList<uint>> disks) {
            const string shared = "The original and the copy share a disk. If that disk fails, you could lose both files.";
            const string unknown = "Windows could not confirm whether the original and the copy are on separate physical drives.";
            try {
                var original = Path.GetFullPath(source);
                var folder = Path.GetDirectoryName(Path.GetFullPath(destination));
                if (folder == null || original.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith(@"\\", StringComparison.Ordinal)) {
                    return unknown;
                }
                // The copy worker rejects paths through junctions and volume mount points.
                // A single drive letter therefore suffices even when volume queries require elevation.
                if (string.Equals(Path.GetPathRoot(original), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase)) { return shared; }
                var from = disks(original);
                var to = disks(folder);
                if (from.Count == 0 || to.Count == 0 || from.Contains(uint.MaxValue) || to.Contains(uint.MaxValue)) { return unknown; }
                return from.Intersect(to).Any() ? shared : null;
            } catch (Exception error) when (error is ArgumentException or Win32Exception or NotSupportedException or UnauthorizedAccessException or IOException) {
                return unknown;
            }
        }
    }
}
