using System.Windows.Forms;

namespace VhdAttach {
    internal partial class MainForm {
        private void AddToolsMenu() {
            // These actions are also useful when no image has been selected.
            var tools = new ToolStripDropDownButton("Tools") {
                Name = "ToolsMenu", ToolTipText = "Attached images, temporary disks and WSL / Docker cleanup",
            };
            tools.DropDownItems.Add("Attached images…", null, (_, _) => ShowAttachedDashboard());
            tools.DropDownItems.Add("Temporary writable disk…", null, (_, _) => ShowTemporaryAttach());
            tools.DropDownItems.Add("WSL / Docker cleanup…", null, (_, _) => ShowWslWizard());
            mnu.Items.Insert(mnu.Items.IndexOf(mnuOpen) + 1, tools);
        }
    }
}
