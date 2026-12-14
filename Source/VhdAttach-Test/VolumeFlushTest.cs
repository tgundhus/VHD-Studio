using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using VhdAttachCommon;
using VhdAttachService;

namespace VhdAttachTest {
    [TestClass]
    public class VolumeFlushTest {
        private const string VolumePath = @"\\?\Volume{404abcf9-fd93-4519-9305-7ee341988759}\";

        [TestMethod]
        public void InventoryMustMatchEveryVolumeAndPartition() {
            Volume[] volumes = [new Volume(VolumePath)];
            (string, string[])[] partitions = [
                ("{e3c9e316-0b5c-4db8-817d-f92df00215ae}", []), // Microsoft Reserved
                (null, [@"N:\", VolumePath.ToUpperInvariant()]),
            ];
            VolumeLock.ValidateRemovalInventory(2, partitions, volumes);
            VolumeLock.ValidateRemovalInventory(0, [], []); // confirmed blank disk
            Assert.ThrowsExactly<IOException>(() => VolumeLock.ValidateRemovalInventory(2, partitions, []));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.ValidateRemovalInventory(3, partitions, volumes));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.ValidateRemovalInventory(1, [(null, [])], []));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.ValidateRemovalInventory(0, [], volumes));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.ValidateRemovalInventory(2, partitions, [volumes[0], volumes[0]]));
        }

        [TestMethod]
        public void RemovalRequiresDeviceIdentityAndCannotForce() {
            Assert.ThrowsExactly<IOException>(() => VolumeLock.Acquire([], [], false, requireSafeRemoval: true));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.GetVolumesForRemoval(@"\\.\PhysicalDrive1junk"));
            Assert.ThrowsExactly<InvalidOperationException>(() => VolumeLock.Acquire([], [], true, requireSafeRemoval: true));
        }

        [TestMethod]
        public void OnlyConfirmedOpticalDevicePathsBypassTheWriteProtectionQuery() {
            Assert.IsTrue(VolumeLock.IsRemovalReadOnly(@"\\.\CDROM17"));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.IsRemovalReadOnly(@"N:\file.iso"));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.IsRemovalReadOnly(@"\\.\CdRom17.iso"));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.IsRemovalReadOnly(@"\\.\CdRom"));
            Assert.ThrowsExactly<IOException>(() => VolumeLock.IsRemovalReadOnly(null));
        }

        [TestMethod]
        public void OpticalInventoryUsesVolumeIdentityWithoutRequiringADriveLetter() {
            Assert.IsTrue(Volume.IsOpticalVolume(VolumePath, 17, alias => {
                Assert.AreEqual("Volume{404abcf9-fd93-4519-9305-7ee341988759}", alias);
                return @"\Device\CDROM17";
            }));
            Assert.IsFalse(Volume.IsOpticalVolume(VolumePath, 1, _ => @"\Device\CdRom17"));
            Assert.IsFalse(Volume.IsOpticalVolume(VolumePath, 17, _ => @"\Device\HarddiskVolume17"));
            Assert.IsFalse(Volume.IsOpticalVolume(VolumePath, 17, _ => null));
            Assert.IsFalse(Volume.IsOpticalVolume(@"N:\", 17, _ => throw new InvalidOperationException()));
        }

        [TestMethod]
        public void OnlyExplicitWriteProtectionPermitsSkippingTheFlush() {
            Assert.IsFalse(VolumeLock.IsWriteProtected(true, 19)); // Ignore stale last-error on success.
            Assert.IsTrue(VolumeLock.IsWriteProtected(false, 19));
            foreach (int error in new[] { 0, 1, 5, 21, 32, 50 }) {
                var failure = Assert.ThrowsExactly<Win32Exception>(() => VolumeLock.IsWriteProtected(false, error));
                Assert.AreEqual(error, failure.NativeErrorCode);
            }
        }

        [TestMethod]
        [DataRow("missing", "lock")]
        [DataRow("busy", "lock lock")]
        [DataRow("flush", "lock lock flush flush")]
        [DataRow("dismount", "lock lock flush flush dismount")]
        public void FailedStageStopsRemovalAndReleasesHandles(string failure, string expected) {
            var io = new SimulatedVolumes(failure);
            if (failure == "busy") {
                var error = Assert.ThrowsExactly<VolumeInUseException>(() => io.Acquire());
                Assert.AreEqual("second", error.Volumes.Single());
            } else if (failure == "missing") {
                Assert.ThrowsExactly<IOException>(() => io.Acquire());
            } else {
                Assert.ThrowsExactly<Win32Exception>(() => io.Acquire());
            }
            Assert.AreEqual(expected, string.Join(" ", io.Events));
            Assert.IsTrue(io.Handles.All(h => h.IsClosed));
        }

        [TestMethod]
        [DataRow("missing", false)]
        [DataRow("busy", false)]
        [DataRow("flush", false)]
        [DataRow("dismount", false)]
        [DataRow("flush", true)]
        [DataRow("dismount", true)]
        public void OrdinaryDetachAbortsWithoutClearingSessionOnVolumeFailure(string failure, bool strict) {
            var io = new SimulatedVolumes(failure);
            var detached = false;
            var cleared = false;
            void Detach() => AttachHelper.DetachWithPolicy(force: false, requireVerification: strict, verifySession: !strict,
                verify => {
                    using var locks = io.Acquire(verify: verify);
                    detached = true;
                }, () => cleared = true);

            if (failure == "missing") { Assert.ThrowsExactly<IOException>(Detach); }
            else if (failure == "busy") { Assert.ThrowsExactly<VolumeInUseException>(Detach); }
            else { Assert.ThrowsExactly<Win32Exception>(Detach); }
            Assert.IsFalse(detached);
            Assert.IsFalse(cleared);
            Assert.IsTrue(io.Handles.All(h => h.IsClosed));
        }

        [TestMethod]
        public void OnlyConfirmedDetachCompletesAnExternalSession() {
            var cleared = false;
            void Detach(Func<string> after) => AttachHelper.DetachWithPolicy(false, false, true, verify => {
                Assert.IsTrue(verify);
                VolumeLock.ConfirmDetached(after);
            }, () => cleared = true);
            Assert.ThrowsExactly<Win32Exception>(() => Detach(() => throw new Win32Exception(5)));
            Assert.ThrowsExactly<IOException>(() => Detach(() => @"\\.\PhysicalDrive9"));
            Assert.ThrowsExactly<IOException>(() => Detach(() => null));
            Assert.IsFalse(cleared);
            Detach(() => throw new IOException("Device not attached"));
            Assert.IsTrue(cleared);
        }

        [TestMethod]
        public void ForcedDetachNeverClearsSessionAndStrictSafetyRejectsIt() {
            var calls = 0;
            void Force(bool strict) => AttachHelper.DetachWithPolicy(true, strict, true,
                verify => { Assert.IsFalse(verify); calls++; }, () => Assert.Fail("Forced detach cannot clear the session."));
            Assert.ThrowsExactly<InvalidOperationException>(() => Force(true));
            Assert.AreEqual(0, calls);
            Force(false);
            Assert.AreEqual(1, calls);
        }

        [TestMethod]
        [DataRow(false, "lock lock flush flush dismount dismount")]
        [DataRow(true, "lock lock dismount dismount")]
        public void EveryVolumeIsLockedThroughDetachEvenWhenReadOnly(bool readOnly, string expected) {
            var io = new SimulatedVolumes(null);
            using (io.Acquire(readOnly)) {
                Assert.AreEqual(expected, string.Join(" ", io.Events));
                Assert.IsTrue(io.Handles.All(h => !h.IsClosed));
            }
            Assert.IsTrue(io.Handles.All(h => h.IsClosed));
        }

        [TestMethod]
        [TestCategory("Elevated")]
        [DoNotParallelize]
        [DataRow(false)]
        [DataRow(true)]
        public void NativeRemovalChecksAllVolumesWithoutDriveLetters(bool readOnly) {
            ScratchDisk.RequireElevation();
            using var disk = ScratchDisk.Create(size: 64L * 1024 * 1024);
            disk.Attach(false);
            var data = disk.WriteFiles(1, 4096);
            if (readOnly) {
                disk.Detach();
                disk.Attach(true);
            }
            var path = disk.PhysicalPath;
            var volume = disk.WaitForVolume();
            Assert.AreEqual(readOnly, VolumeLock.IsRemovalReadOnly(path));
            var names = VolumeLock.GetVolumesForRemoval(path).Select(v => v.VolumeName).ToArray();
            Assert.IsTrue(names.Contains(volume, StringComparer.OrdinalIgnoreCase));
            VolumeLock Acquire() => VolumeLock.Acquire(names, names, force: false,
                requireSafeRemoval: true, readOnly: readOnly, physicalPath: path);
            using (File.OpenRead(Path.Combine(volume, data.Keys.Single()))) {
                Assert.ThrowsExactly<VolumeInUseException>(() => { using var locks = Acquire(); });
            }
            using (Acquire()) { Assert.AreEqual(readOnly, VolumeLock.IsRemovalReadOnly(path)); }
            disk.Detach();
            disk.Verify(data);
        }

        private sealed class SimulatedVolumes(string failure) {
            public readonly List<SafeFileHandle> Handles = [];
            public readonly List<string> Events = [];

            public VolumeLock Acquire(bool readOnly = false, bool verify = true) {
                string[] volumes = ["first", "second"];
                return VolumeLock.AcquireCore(volumes, volumes, false, verify, readOnly, name => {
                    if (failure == "missing" && name == "second") { return null; }
                    var handle = new SafeFileHandle(new IntPtr(Handles.Count + 1), ownsHandle: false);
                    Handles.Add(handle);
                    return handle;
                }, h => { Events.Add("lock"); return failure != "busy" || h == Handles[0]; },
                   h => { Events.Add("flush"); return failure != "flush" || h == Handles[0]; },
                   h => { Events.Add("dismount"); return failure != "dismount"; });
            }
        }
    }
}
