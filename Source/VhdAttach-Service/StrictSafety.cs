using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VhdAttachCommon {
    // The application and service always consult the same machine setting at the point of use.
    internal static class StrictSafety {
        private const string ValueName = "StrictSafety";

        internal static bool Enabled => Read() != false;

        internal static bool? Read() {
            // RegistryKey.GetValue can also return its default on read errors. Only an absent
            // setting or a well-formed DWORD 0 may permit the less restrictive operation.
            var localMachine = new IntPtr(unchecked((int)0x80000002));
            const uint dword64 = 0x00000010 | 0x00010000; // RRF_RT_REG_DWORD | RRF_SUBKEY_WOW6464KEY
            int bytes = sizeof(int);
            int error = RegGetValueW(localMachine, Branding.SettingsSubkeyPath, ValueName, dword64, IntPtr.Zero, out int value, ref bytes);
            return Decode(error, bytes, value);
        }

        internal static bool? Decode(int error, int bytes, int value) => error switch {
            2 => false, // ERROR_FILE_NOT_FOUND
            0 when bytes == sizeof(int) && value is 0 or 1 => value == 1,
            _ => null,
        };

        internal static void Save(bool enabled) {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.CreateSubKey(Branding.SettingsSubkeyPath);
            key.SetValue(ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
            if (Read() != enabled) { throw new IOException("The machine setting could not be verified. Reopen Strict data safety to check its status."); }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegGetValueW(IntPtr key, string subkey, string name, uint flags, IntPtr type, out int value, ref int bytes);
    }
}
