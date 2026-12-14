using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    public sealed class SafeRemovalTest {
        private const string Ordinary = @"X:\Images\Notes.vhdx";
        private const string Protected = @"X:\Images\Files.VSUX";

        private sealed class Drive(params string[] images) : ISafeRemovalDrive {
            public string[] Images => images;
            public readonly List<string> Steps = new();
            public string FailAt;
            private void Step(string action) {
                Steps.Add(action);
                if (FailAt == action) { throw new IOException("Stopped at " + action); }
            }
            public void Recheck(string path) => Step("check " + path);
            public void VerifyDetached(string path) => Step("verify " + path);
            public void Eject() => Step("eject");
        }

        private static SafeRemoval Assistant(Drive drive, PipeResponse reply = null, DialogResult result = DialogResult.OK,
            Func<string, bool> inspect = null, Action checkSessions = null) => new(
                path => { drive.Steps.Add("detach " + path); return reply ?? new PipeResponse(false, ""); },
                path => { drive.Steps.Add("lock " + path); return result; },
                path => { drive.Steps.Add("inspect " + path); return inspect?.Invoke(path) ?? true; },
                () => { drive.Steps.Add("sessions"); checkSessions?.Invoke(); }, _ => { });

        [TestMethod]
        public void EveryImageIsRecheckedAndVerifiedBeforeEjection() {
            var drive = new Drive(Ordinary, Protected, @"X:\Setup.iso");
            Assistant(drive).Run(drive);
            CollectionAssert.AreEqual(new[] {
                "sessions",
                "check " + Ordinary, "detach " + Ordinary, "verify " + Ordinary,
                "check " + Protected, "lock " + Protected, "verify " + Protected, "inspect " + Protected,
                @"check X:\Setup.iso", @"detach X:\Setup.iso", @"verify X:\Setup.iso",
                "sessions", "inspect " + Protected, "eject"
            }, drive.Steps);
        }

        [TestMethod]
        [DataRow("InUse")]
        [DataRow("Timeout")]
        [DataRow("ServiceUnavailable")]
        [DataRow("ImageChanged")]
        public void ServiceFailureStopsWithoutForceOrRetry(string code) {
            var drive = new Drive(Ordinary, Protected);
            var removal = Assistant(drive, new PipeResponse(true, "reason", code));
            var error = Assert.ThrowsExactly<IOException>(() => removal.Run(drive));
            StringAssert.Contains(error.Message, "reason");
            CollectionAssert.AreEqual(new[] { "sessions", "check " + Ordinary, "detach " + Ordinary }, drive.Steps);
        }

        [TestMethod]
        [DataRow(DialogResult.Cancel)]
        [DataRow(DialogResult.Abort)]
        public void UnconfirmedLockStopsRemovalAfterAnEarlierSuccessfulDetach(DialogResult result) {
            var drive = new Drive(Ordinary, Protected);
            var removal = Assistant(drive, result: result);
            var error = Assert.ThrowsExactly<IOException>(() => removal.Run(drive));
            StringAssert.Contains(error.Message, Protected);
            Assert.AreEqual("lock " + Protected, drive.Steps[^1]);
            Assert.AreEqual(1, removal.VerifiedCount);
        }

        [TestMethod]
        [DataRow("check " + Ordinary)]
        [DataRow("verify " + Ordinary)]
        [DataRow("verify " + Protected)]
        [DataRow("eject")]
        public void IdentityChangesFailedVerificationAndWindowsVetoPropagate(string step) {
            var drive = new Drive(Ordinary, Protected) { FailAt = step };
            var error = Assert.ThrowsExactly<IOException>(() => Assistant(drive).Run(drive));
            Assert.AreEqual("Stopped at " + step, error.Message);
            Assert.AreEqual(step, drive.Steps[^1]);
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(2)]
        public void RelockIsRequiredBothAfterDetachAndImmediatelyBeforeEject(int unlockedOnCheck) {
            var drive = new Drive(Protected);
            int checks = 0;
            var removal = Assistant(drive, inspect: _ => ++checks != unlockedOnCheck);
            Assert.ThrowsExactly<IOException>(() => removal.Run(drive));
            Assert.IsFalse(drive.Steps.Contains("eject"));
        }

        [TestMethod]
        public void PreviouslyDetachedUnmaskedVsuxBlocksEvenAnEmptyDrive() {
            var drive = new Drive();
            var removal = Assistant(drive, checkSessions: () => SafeRemoval.CheckPreviousSessions(
                new[] { Protected }, _ => true, drive.Images, _ => false));
            var error = Assert.ThrowsExactly<IOException>(() => removal.Run(drive));
            StringAssert.Contains(error.Message, Protected);
            Assert.IsFalse(drive.Steps.Contains("eject"));
        }

        [TestMethod]
        public void ANewlyInterruptedSessionAfterTheLastDetachAlsoStopsRemoval() {
            var drive = new Drive(Ordinary);
            int checks = 0;
            var removal = Assistant(drive, checkSessions: () => {
                if (++checks == 2) { throw new IOException("New unresolved session."); }
            });
            Assert.ThrowsExactly<IOException>(() => removal.Run(drive));
            Assert.AreEqual(1, removal.VerifiedCount);
            Assert.IsFalse(drive.Steps.Contains("eject"));
        }

        [TestMethod]
        public void IgnoreOnlyUnrelatedMountedOrMissingPreviousSessions() {
            var visited = new List<string>();
            var paths = new[] { null, "", "missing.vsux", Ordinary, Protected, @"\\server\share\locked.vsux",
                "//server/share/locked.vsux", @"Y:\other.vsux", @"X:\gone.vsux", @"X:\locked.vsux", @"X:\LOCKED.vsux" };
            SafeRemoval.CheckPreviousSessions(paths, path => !path.StartsWith("Y:", StringComparison.Ordinal),
                new[] { Protected }, path => {
                    visited.Add(path);
                    if (path == @"X:\gone.vsux") { throw new FileNotFoundException(); }
                    return true;
                });
            CollectionAssert.AreEqual(new[] { @"X:\gone.vsux", @"X:\locked.vsux" }, visited);
            var failure = Assert.ThrowsExactly<IOException>(() => SafeRemoval.CheckPreviousSessions(
                new[] { Protected }, _ => true, Array.Empty<string>(), _ => throw new UnauthorizedAccessException()));
            StringAssert.Contains(failure.Message, Protected);
        }
    }
}
