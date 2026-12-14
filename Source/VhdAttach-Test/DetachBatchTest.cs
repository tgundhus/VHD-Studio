using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    public sealed class DetachBatchTest {
        private static readonly PipeResponse Busy = new(true, "Files are open", "InUse");
        private static readonly PipeResponse Done = new(false, "");
        private static readonly PipeResponse Denied = new(true, "Access denied", "AccessDenied");

        [TestMethod]
        [DataRow(@"C:\Images\Example.vhdx")]
        [DataRow(@"X:\")]
        public void CancelWhileBusy_LeavesDiskAttachedAndCannotBeErasedByLaterSuccess(string path) {
            var batch = new DetachBatch();
            int calls = 0;
            batch.Detach(path, force => {
                calls++;
                Assert.IsFalse(force);
                return Busy;
            }, message => {
                Assert.AreEqual(Busy.Message, message);
                return InUseChoice.Cancel;
            });
            batch.Detach("other.vhd", _ => Done, UnexpectedPrompt);
            batch.RecordLock("other.vsux", DialogResult.OK);

            Assert.AreEqual(1, calls);
            Assert.AreEqual(DialogResult.Cancel, batch.Result);
            Assert.AreEqual(2, batch.ExitCode);
            StringAssert.Contains(batch.CancellationMessage, path);
            StringAssert.Contains(batch.CancellationMessage, "still attached");
            Assert.IsFalse(batch.CancellationMessage.Contains("other.vhd", StringComparison.Ordinal));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void FailureTakesPrecedenceOverCancelInEitherOrder(bool errorFirst) {
            var batch = new DetachBatch();
            if (errorFirst) { batch.Detach("denied.vhd", _ => Denied, UnexpectedPrompt); }
            batch.Detach("busy.vhdx", _ => Busy, _ => InUseChoice.Cancel);
            if (!errorFirst) { batch.Detach("denied.vhd", _ => Denied, UnexpectedPrompt); }
            batch.RecordLock("cancelled.vsux", DialogResult.Cancel);

            Assert.AreEqual(DialogResult.Abort, batch.Result);
            Assert.AreEqual(1, batch.ExitCode);
            StringAssert.Contains(batch.CancellationMessage, "busy.vhdx");
            StringAssert.Contains(batch.CancellationMessage, "cancelled.vsux");
        }

        [TestMethod]
        [DataRow(DialogResult.OK, 0)]
        [DataRow(DialogResult.Abort, 1)]
        [DataRow(DialogResult.Cancel, 2)]
        public void LockOutcomePreservesExitCode(DialogResult result, int expectedCode) {
            var batch = new DetachBatch();
            batch.RecordLock("example.vsux", result);
            Assert.AreEqual(result, batch.Result);
            Assert.AreEqual(expectedCode, batch.ExitCode);
        }

        [TestMethod]
        public void RetryNeverForcesWithoutExplicitConsent() {
            var batch = new DetachBatch();
            var choices = new Queue<InUseChoice>(new[] { InUseChoice.Retry, InUseChoice.Force });
            var attempts = new List<bool>();
            batch.Detach("example.vhdx", force => {
                attempts.Add(force);
                return attempts.Count < 3 ? Busy : Done;
            }, _ => choices.Dequeue());

            CollectionAssert.AreEqual(new[] { false, false, true }, attempts);
            Assert.AreEqual(DialogResult.OK, batch.Result);
            Assert.AreEqual(0, batch.ExitCode);
            Assert.AreEqual("", batch.CancellationMessage);
        }

        private static InUseChoice UnexpectedPrompt(string message) => throw new AssertFailedException(message);
    }
}
