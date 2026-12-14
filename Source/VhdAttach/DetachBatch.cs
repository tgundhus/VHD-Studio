using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace VhdAttach {
    // Both Explorer commands can target several disks. An error takes precedence
    // over cancellation, and a later success must not erase either outcome.
    internal sealed class DetachBatch {
        private readonly List<string> Cancellations = new();
        private readonly List<string> Errors = new();
        private bool LockFailed;

        internal DialogResult Result => LockFailed || Errors.Count != 0 ? DialogResult.Abort
            : Cancellations.Count != 0 ? DialogResult.Cancel : DialogResult.OK;
        internal int ExitCode => Result == DialogResult.OK ? 0 : Result == DialogResult.Cancel ? 2 : 1;
        internal string CancellationMessage => string.Join("\n\n", Cancellations);

        internal void Detach(string path, Func<bool, PipeResponse> request, Func<string, InUseChoice> ask) {
            var response = request(false);
            while (response.IsInUse) {
                var choice = ask(response.Message);
                if (choice == InUseChoice.Cancel) {
                    Cancellations.Add($"Detach was cancelled for \"{path}\". The virtual disk is still attached. Keep the drive connected.");
                    return;
                }
                response = request(choice == InUseChoice.Force);
            }
            if (response.IsError) { Fail(path, response.Message); }
        }

        internal void RecordLock(string path, DialogResult result) {
            if (result == DialogResult.Cancel) {
                Cancellations.Add($"Detach and lock was cancelled for \"{path}\". Check its status before disconnecting the drive.");
            } else if (result != DialogResult.OK) {
                LockFailed = true; // The VSUX helper already displayed the error.
            }
        }

        internal void Fail(string path, string message) {
            Errors.Add($"Cannot detach \"{path}\".\n\n{message}");
        }

        internal void Complete(Form owner, Exception workerError) {
            if (workerError != null) { Errors.Add(workerError.Message); }
            Environment.ExitCode = ExitCode;
            if (Result == DialogResult.OK) {
                Medo.Windows.Forms.TaskbarProgress.SetPercentage(100);
                Medo.Windows.Forms.TaskbarProgress.SetState(Medo.Windows.Forms.TaskbarProgressState.Normal);
            } else {
                Medo.Windows.Forms.TaskbarProgress.SetState(Result == DialogResult.Abort
                    ? Medo.Windows.Forms.TaskbarProgressState.Error : Medo.Windows.Forms.TaskbarProgressState.NoProgress);
                foreach (var message in Errors) { Medo.MessageBox.ShowError(owner, message); }
                if (Cancellations.Count > 0) { Medo.MessageBox.ShowWarning(owner, CancellationMessage); }
            }
            owner.DialogResult = Result;
            owner.Close();
        }
    }
}
