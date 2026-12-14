using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VhdAttach {
    internal sealed class ExplorerDiagnosticsForm : Form {
        private sealed record DiagnosticRow(Label Extension, Label Saved, Label Resolved, Label Status, TextBox Command);
        private readonly DiagnosticRow[] Rows = new DiagnosticRow[3];
        private readonly Label Guidance = new() { AutoSize = true, Dock = DockStyle.Fill };

        internal ExplorerDiagnosticsForm() {
            Text = "Explorer diagnostics";
            Font = SystemFonts.MessageBoxFont;
            ShowIcon = ShowInTaskbar = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            var unit = Font.Height;
            ClientSize = new Size(unit * 44, unit * 25);
            MinimumSize = SizeFromClientSize(new Size(unit * 36, unit * 22));
            Padding = new Padding(unit);

            var intro = new Label {
                Text = "Compare saved actions with the commands Windows uses for this account. Refresh checks without opening files or saving changes.",
                Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(unit * 33, 0), Padding = new Padding(0, 0, 0, unit),
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
            var refresh = new Button { Text = "&Refresh", AutoSize = true };
            refresh.Click += RefreshDiagnostics;
            buttons.Controls.Add(close);
            buttons.Controls.Add(refresh);
            CancelButton = close;
            AcceptButton = refresh;

            var table = new TableLayoutPanel { ColumnCount = 4, Dock = DockStyle.Fill, AutoScroll = true };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.Controls.Add(Cell("File type"), 0, 0);
            table.Controls.Add(Cell("Saved action"), 1, 0);
            table.Controls.Add(Cell("Windows resolves to"), 2, 0);
            table.Controls.Add(Cell("Status"), 3, 0);
            for (int i = 0; i < Rows.Length; i++) {
                var row = 2 * i + 1;
                var command = new TextBox {
                    ReadOnly = true, Dock = DockStyle.Fill, BackColor = SystemColors.Window,
                    Margin = new Padding(3, 0, 3, unit / 2),
                };
                var cells = Rows[i] = new DiagnosticRow(Cell(""), Cell(""), Cell(""), Cell(""), command);
                table.Controls.Add(cells.Extension, 0, row);
                table.Controls.Add(cells.Saved, 1, row);
                table.Controls.Add(cells.Resolved, 2, row);
                table.Controls.Add(cells.Status, 3, row);
                table.Controls.Add(command, 0, row + 1);
                table.SetColumnSpan(command, 4);
            }
            Guidance.MaximumSize = new Size(unit * 33, 0);
            table.Controls.Add(Guidance, 0, 7);
            table.SetColumnSpan(Guidance, 4);
            Controls.Add(table);
            Controls.Add(intro);
            Controls.Add(buttons);
            Load += RefreshDiagnostics;

            void RefreshDiagnostics(object sender, EventArgs e) => CheckAssociations(ExplorerSettings.ReadMachine, ExplorerSettings.QueryCommand);

            static Label Cell(string text) => new() {
                Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 3, 12, 3),
                ForeColor = text.Length == 0 ? SystemColors.ControlText : Ui.Muted,
            };
        }

        internal void CheckAssociations(Func<ExplorerSettings> read, Func<string, string> query) {
            try {
                var rows = read().Diagnose(query);
                bool mismatch = false;
                int index = 0;
                foreach (var result in rows) {
                    var row = Rows[index++];
                    row.Extension.Text = result.Extension;
                    row.Saved.Text = ExplorerDiagnostic.ActionText(result.Configured);
                    row.Resolved.Text = result.ResolvedText;
                    row.Status.AccessibleName = result.Extension + " status";
                    row.Status.Text = result.Status;
                    row.Status.ForeColor = result.Matches ? SystemColors.ControlText : Ui.Danger;
                    row.Command.AccessibleName = result.Extension + " command";
                    row.Command.Text = result.Command ?? "Windows did not return a command.";
                    mismatch |= !result.Matches;
                }
                Guidance.Text = mismatch
                    ? "For missing or outdated VHD Studio commands, use Repair Explorer integration in Options. For other apps, check Windows Settings → Apps → Default apps."
                    : "All three commands match the saved actions.";
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException) {
                foreach (var row in Rows) {
                    row.Extension.Text = row.Saved.Text = row.Resolved.Text = row.Status.Text = row.Command.Text = "";
                }
                Guidance.Text = "Could not check the saved actions. " + error.Message;
            }
        }
    }
}
