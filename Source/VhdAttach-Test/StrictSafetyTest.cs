using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;
using VhdAttachCommon;

namespace VhdAttachTest {
    [TestClass]
    public class StrictSafetyTest {
        [TestMethod]
        public void OnlyAnAbsentOrExplicitlyDisabledPolicyAllowsNonStrictOperations() {
            Assert.AreEqual<bool?>(false, StrictSafety.Decode(2, 0, 0));
            Assert.AreEqual<bool?>(false, StrictSafety.Decode(0, 4, 0));
            Assert.AreEqual<bool?>(true, StrictSafety.Decode(0, 4, 1));
            Assert.IsNull(StrictSafety.Decode(0, 4, 2)); // malformed DWORD
            Assert.IsNull(StrictSafety.Decode(0, 2, 0)); // truncated DWORD
            Assert.IsNull(StrictSafety.Decode(5, 4, 0)); // access denied
            Assert.IsNull(StrictSafety.Decode(1630, 4, 0)); // wrong value type
        }

        [TestMethod]
        public void ElevatedSettingsCommandAcceptsOnlyTheSingleFixedSetting() {
            const string exe = "VhdStudio.exe";
            const string flag = StrictSafetyForm.Switch;
            Assert.IsTrue(StrictSafetyForm.TryParse([exe, flag, "On"], out var on) && on);
            Assert.IsTrue(StrictSafetyForm.TryParse([exe, flag, "Off"], out var off) && !off);
            Assert.IsFalse(StrictSafetyForm.TryParse([exe, flag, "Off", "/attach"], out _));
            Assert.IsFalse(StrictSafetyForm.TryParse([exe, flag], out _));
            Assert.IsFalse(StrictSafetyForm.TryParse([exe, "/maintain", "On"], out _));
            Assert.IsFalse(StrictSafetyForm.TryParse([exe, flag, "0"], out _));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void PolicyChangeAfterConfirmationStillRequiresAProtectedCopy(bool replay) {
            var operation = new MaintenanceForm.Operation { BackupOf = "selected.vhdx", ReplayLog = replay };
            operation.CheckBackup(strict: false, hasBackup: false);
            Assert.ThrowsExactly<InvalidOperationException>(() => operation.CheckBackup(strict: true, hasBackup: false));
            operation.CheckBackup(strict: true, hasBackup: true);
        }

        [TestMethod]
        public void OnlyExplicitNewImageOperationsAreExempt() {
            var operation = new MaintenanceForm.Operation();
            Assert.ThrowsExactly<InvalidOperationException>(() => operation.CheckBackup(strict: true, hasBackup: false));
            operation.CreatesNewImage = true;
            operation.CheckBackup(strict: true, hasBackup: false);
            operation.ReplayLog = true;
            Assert.ThrowsExactly<InvalidOperationException>(() => operation.CheckBackup(strict: true, hasBackup: false));
        }
    }
}
