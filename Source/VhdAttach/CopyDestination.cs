using System;
using System.IO;
using System.Windows.Forms;

namespace VhdAttach {
    internal sealed record CopyDestination(string Path, bool Resume, bool ContinueVerified = false) {
        private const string Partial = ".partial";

        internal static CopyDestination Choose(IWin32Window owner, string suggested, string title, string message, bool recovery = false) {
            const string create = "New copy", resume = "Resume partial", verified = "Continue verified copy";
            using var prompt = new Storage.PromptForm(title, message +
                "\n\nSelect the .partial file to resume an unfinished copy." +
                (recovery ? " If copying finished but replay never started, select the completed .vhdx to recheck both files and confirm replay." : "") +
                " Keep the .partial.resume record alongside the copy. Use the same original, computer and Windows account.")
                .AddChoice("mode", "Copy", recovery ? [create, resume, verified] : [create, resume], create);
            if (prompt.ShowDialog(owner) != DialogResult.OK) { return null; }
            var continuing = prompt.GetText("mode") == resume;
            var completed = recovery && prompt.GetText("mode") == verified;
            var ext = System.IO.Path.GetExtension(suggested);
            using FileDialog picker = continuing
                ? new OpenFileDialog { Title = "Resume partial copy", Filter = $"Partial copies (*{ext}.partial)|*{ext}.partial" }
                : completed ? new OpenFileDialog { Title = verified, Filter = "Verified recovery copies (*.vhdx)|*.vhdx" }
                : new SaveFileDialog {
                    Title = title, Filter = $"Disk images (*{ext})|*{ext}", DefaultExt = ext.TrimStart('.'),
                    FileName = System.IO.Path.GetFileName(suggested), CheckWriteAccess = false, OverwritePrompt = false,
                };
            picker.InitialDirectory = System.IO.Path.GetDirectoryName(suggested);
            picker.RestoreDirectory = true;
            if (picker.ShowDialog(owner) != DialogResult.OK) { return null; }
            return FromPath(picker.FileName, ext, continuing, completed);
        }

        internal static CopyDestination FromPath(string selected, string extension, bool resume, bool continueVerified = false) {
            var suffix = extension + (resume ? Partial : "");
            if (!selected.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Choose a file ending in " + suffix + "."); }
            var path = resume ? selected[..^Partial.Length] : selected;
            if (System.IO.Path.GetFileNameWithoutExtension(path).Length == 0 ||
                !string.Equals(System.IO.Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Choose a complete disk image filename.");
            }
            if (continueVerified) {
                if (resume || !string.Equals(extension, ".vhdx", StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(path) || System.IO.Path.Exists(path + Partial) || !File.Exists(path + Partial + ".resume")) {
                    throw new IOException("Choose the completed VHDX and keep its .partial.resume record beside it. A copy whose replay already started cannot be continued.");
                }
                return new(path, false, true);
            }
            if (System.IO.Path.Exists(path)) { throw new IOException("The final filename is already in use. Existing files are never replaced."); }
            if (resume && (!File.Exists(selected) || !File.Exists(selected + ".resume"))) {
                throw new IOException("Both the .partial file and its .partial.resume record are required to resume.");
            }
            if (!resume && (System.IO.Path.Exists(path + Partial) || System.IO.Path.Exists(path + Partial + ".resume"))) {
                throw new IOException("An unfinished copy already uses that name. Choose Resume partial or another name.");
            }
            return new(path, resume);
        }

        // Called by the copy worker only after checking the original, the protected record
        // and all saved bytes through the last authenticated checkpoint.
        internal static bool ConfirmTail(Control owner, string preserved, long bytes) =>
            owner.Invoke(() => Medo.MessageBox.ShowQuestion(owner,
                "Data after the last verified checkpoint differs from the original. The source may have changed or a write may have been interrupted."
                + "\n\nSave and verify the last " + Ui.FormatSize(bytes) + " separately, then recopy that part of the partial file from the original?"
                + "\n\nThe saved bytes will remain here\n" + preserved + "\n\nChoose No to leave both files unchanged.",
                "Review interrupted copy", MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2) == DialogResult.Yes);

        internal static string PauseMessage(string path) =>
            "Copy paused. No disk change was started. Keep both partial files. Repeat this operation and choose Resume partial with the same account on this computer."
            + "\n\n" + path + Partial;
    }
}
