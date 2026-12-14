using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public sealed class ResumableBackupTest {
        private string Folder;
        private string Source => Path.Combine(Folder, "source image.vsux");
        private string Destination => Path.Combine(Folder, "backup.vsux");
        private string Partial => Destination + ".partial";
        private string Receipt => Partial + ".resume";

        [TestInitialize]
        public void Initialize() {
            Folder = PathGuard.GetLongPath(Directory.CreateTempSubdirectory("VhdStudioResumable-").FullName);
            File.WriteAllBytes(Source, RandomNumberGenerator.GetBytes(4 * 1024 * 1024 + 719));
        }

        [TestCleanup]
        public void Cleanup() {
            if (Folder == null) { return; }
            foreach (var name in new[] { Source, Destination, Partial, Receipt }) {
                File.Delete(name);
                File.Delete(name + ".previous");
            }
            Directory.Delete(Folder);
        }

        private sealed class Inline(Action<ResumableBackup.Progress> callback) : IProgress<ResumableBackup.Progress> {
            public void Report(ResumableBackup.Progress progress) => callback(progress);
        }

        private static string Digest(string path) {
            using var reader = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(reader));
        }

        private void Pause(string phase = "Copying", bool resume = false) {
            using var token = new CancellationTokenSource();
            var progress = new Inline(p => {
                if (p.Phase == phase) { token.Cancel(); }
            });
            Assert.ThrowsExactly<OperationCanceledException>(() => ResumableBackup.Run(Source, Destination, resume, progress, token.Token));
            Assert.IsTrue(File.Exists(Partial));
            Assert.IsTrue(File.Exists(Receipt));
            Assert.IsFalse(File.Exists(Destination));
        }

        [TestMethod]
        public void ResumeRechecksEverySavedByteAndCanPauseDuringAnyPhase() {
            var digest = Digest(Source);
            Pause();
            var saved = new FileInfo(Partial).Length;
            Assert.IsTrue(saved > 0 && saved < new FileInfo(Source).Length);
            Pause("Checking saved data", resume: true);
            Assert.AreEqual(saved, new FileInfo(Partial).Length);
            Pause("Verifying", resume: true);
            Assert.AreEqual(digest, Digest(Partial));
            var phases = new HashSet<string>();
            var progress = new Inline(p => {
                Assert.IsTrue(p.BytesPerSecond > 0);
                Assert.IsTrue(p.Remaining >= TimeSpan.Zero);
                Assert.IsTrue(p.Current > 0 && p.Current <= p.Total);
                phases.Add(p.Phase);
            });
            Assert.AreEqual(digest, ResumableBackup.Run(Source, Destination, true, progress, CancellationToken.None));
            Assert.IsTrue(phases.SetEquals(["Checking saved data", "Verifying"]));
            Assert.AreEqual(digest, Digest(Source));
            Assert.AreEqual(digest, Digest(Destination));
            Assert.IsFalse(File.Exists(Partial));
            Assert.IsFalse(File.Exists(Receipt));
        }

        [TestMethod]
        [DataRow("source")]
        [DataRow("partial")]
        [DataRow("receipt")]
        public void ResumeRefusesIdenticalReplacementFiles(string replaced) {
            Pause();
            var path = replaced switch { "source" => Source, "partial" => Partial, _ => Receipt };
            File.Move(path, path + ".previous");
            File.Copy(path + ".previous", path);
            AssertUnchangedAfterRefusal();
        }

        [TestMethod]
        [DataRow("saved bytes")]
        [DataRow("receipt")]
        [DataRow("source")]
        public void ResumeRefusesChangedDataBeforeAppending(string changed) {
            Pause();
            var path = changed switch { "source" => Source, "receipt" => Receipt, _ => Partial };
            var timestamp = File.GetLastWriteTimeUtc(path);
            using (var stream = File.Open(path, FileMode.Open)) {
                int replacement = stream.ReadByte() ^ 1;
                stream.Position = 0;
                stream.WriteByte((byte)replacement);
            }
            File.SetLastWriteTimeUtc(path, timestamp); // Source identity and length alone cannot verify a saved prefix.
            AssertUnchangedAfterRefusal();
        }

        private void AssertUnchangedAfterRefusal() {
            var before = new[] { Digest(Source), Digest(Partial), Digest(Receipt) };
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.Run(Source, Destination, true, null, CancellationToken.None));
            CollectionAssert.AreEqual(before, new[] { Digest(Source), Digest(Partial), Digest(Receipt) });
            Assert.IsFalse(File.Exists(Destination));
        }

        [TestMethod]
        public void LastMomentDestinationCollisionKeepsBothFiles() {
            var digest = Digest(Source);
            var progress = new Inline(p => {
                if (p.Phase != "Verifying" || p.Current != p.Total) { return; }
                foreach (var path in new[] { Source, Partial, Receipt }) {
                    Assert.ThrowsExactly<IOException>(() => File.Move(path, path + ".previous"));
                    Assert.ThrowsExactly<IOException>(() => File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete).Dispose());
                }
                File.WriteAllText(Destination, "unrelated");
            });
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.Run(Source, Destination, false, progress, CancellationToken.None));
            Assert.AreEqual("unrelated", File.ReadAllText(Destination));
            Assert.AreEqual(digest, Digest(Partial));
            Assert.AreEqual(digest, Digest(Source));
            Assert.IsTrue(File.Exists(Receipt));
        }

        [TestMethod]
        public void NeverStartsOverAnExistingPartialOrResumeRecord() {
            File.WriteAllText(Receipt, "someone else's data");
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.Run(Source, Destination, false, null, CancellationToken.None));
            Assert.IsFalse(File.Exists(Partial));
            Assert.AreEqual("someone else's data", File.ReadAllText(Receipt));
            File.WriteAllText(Partial, "another file");
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.Run(Source, Destination, false, null, CancellationToken.None));
            Assert.AreEqual("another file", File.ReadAllText(Partial));
            Assert.IsFalse(File.Exists(Destination));
        }

        [TestMethod]
        public void RefusesBusySourceAndNonMatchingExtensionsBeforeCreatingAnyOutput() {
            Assert.ThrowsExactly<ArgumentException>(() => ResumableBackup.Run(Source, Destination + ".vhdx", false, null, default));
            Assert.ThrowsExactly<ArgumentException>(() => ResumableBackup.Run(Source, Destination + ":stream.vsux", false, null, default));
            using var busy = File.OpenHandle(Source, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            Assert.ThrowsExactly<IOException>(() => ResumableBackup.Run(Source, Destination, false, null, default));
            Assert.IsFalse(File.Exists(Partial));
            Assert.IsFalse(File.Exists(Receipt));
            Assert.IsFalse(File.Exists(Destination));
        }
    }
}
