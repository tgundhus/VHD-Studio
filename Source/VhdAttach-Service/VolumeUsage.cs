#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VhdAttachCommon {
    // Diagnostics only. No extra volume handle and no attempt to close another application's files.
    internal static class VolumeUsage {
        private const int FileProcessIdsUsingFileInformation = 47;

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationFile(SafeFileHandle handle, out IoStatus status,
            [Out] byte[] buffer, int length, int informationClass);

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatus {
            internal nint Status;
            internal nuint Information;
        }

        internal static int[] Query(SafeFileHandle volume) {
            // Some drivers do not support this query or report practically every process.
            // Discard ambiguous results. The failed lock is always authoritative.
            var buffer = new byte[33 * IntPtr.Size];
            try {
                if (NtQueryInformationFile(volume, out var io, buffer, buffer.Length, FileProcessIdsUsingFileInformation) != 0
                    || io.Information > (nuint)buffer.Length) { return []; }
                return Parse(buffer.AsSpan(0, (int)io.Information));
            } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException) {
                return [];
            }
        }

        internal static int[] Parse(ReadOnlySpan<byte> buffer) {
            if (buffer.Length < IntPtr.Size) { return []; }
            int count = BitConverter.ToInt32(buffer);
            if (count is < 1 or > 32 || buffer.Length < (count + 1) * IntPtr.Size) { return []; }
            var ids = new HashSet<int>();
            foreach (var value in MemoryMarshal.Cast<byte, nuint>(buffer[IntPtr.Size..])[..count]) {
                if (value > 4 && value <= int.MaxValue && (int)value != Environment.ProcessId) { ids.Add((int)value); }
            }
            return ids.ToArray();
        }

        // Resolve names in the caller's session, never under the service account.
        internal static string Describe(string? encoded, Func<int, string?>? resolve = null) {
            var names = new List<string>();
            var seen = new HashSet<int>();
            foreach (var text in (encoded ?? "").Split(',')) {
                if (!int.TryParse(text, out var id) || id <= 4 || id == Environment.ProcessId || !seen.Add(id)) { continue; }
                try {
                    var name = (resolve ?? ProcessName)(id);
                    if (!string.IsNullOrWhiteSpace(name)) { names.Add($"{name} (PID {id})"); }
                } catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException) {
                    // The process may already have exited.
                }
                if (names.Count == 5) { break; }
            }
            return names.Count == 0 ? "\n\nWindows could not identify a program to close."
                : "\n\nThese programs may be using the volume. Save your work before closing them.\n" + string.Join("\n", names);
        }

        private static string? ProcessName(int id) {
            using var caller = Process.GetCurrentProcess();
            using var process = Process.GetProcessById(id);
            return caller.SessionId == process.SessionId ? process.ProcessName : null;
        }
    }
}
