using System.Windows.Forms;
using VhdAttachCommon;

namespace VhdAttach {

    internal enum InUseChoice { Retry, Force, Cancel }

    internal static class InUsePrompt {

        /// <summary>
        /// Asks what to do when files on a disk are still open. Detaching anyway is never the default.
        /// </summary>
        public static InUseChoice Ask(IWin32Window owner, string diskName, string message) {
            if (StrictSafety.Enabled) {
                var response = Medo.MessageBox.ShowWarning(owner, diskName + "\n\n" + message +
                    "\n\nStrict data safety blocks forced detach. Close open files and retry, or cancel to leave the disk attached.",
                    "Disk in use", MessageBoxButtons.RetryCancel);
                return response == DialogResult.Retry ? InUseChoice.Retry : InUseChoice.Cancel;
            }
            using (var form = new Storage.PromptForm("Disk in use", string.Format("{0}\n\n{1}\n\nRetry after closing the programs, or detach anyway (unsaved data in open files will be lost).", diskName, message), null, destructive: true)) {
                form.AddChoice("choice", "Action:", new[] { "Retry", "Detach anyway (may lose unsaved data)" }, "Retry");
                if (form.ShowDialog(owner) != DialogResult.OK) { return InUseChoice.Cancel; }
                if (form.GetText("choice") == "Retry") { return InUseChoice.Retry; }
                return StrictSafety.Enabled ? InUseChoice.Cancel : InUseChoice.Force;
            }
        }

    }
}
