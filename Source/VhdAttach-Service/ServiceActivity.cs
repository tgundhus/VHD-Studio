using System;
using System.Threading;

namespace VhdAttachService {
    /// <summary>
    /// Each worker holds its own named mutex while it can change a disk. Setup must own
    /// both before requesting a stop, including while recovering a hung old process.
    /// Ordinary SCM stops instead close admission and wait for both workers to finish.
    /// </summary>
    internal sealed class ServiceActivity {
        // These names are also used by Setup/VhdStudio.iss.
        internal const string Request = @"Global\VhdStudio.ServiceRequest";
        internal const string Startup = @"Global\VhdStudio.StartupMount";
        internal static ServiceActivity Current { get; private set; } = new();
        internal static void Start() => Current = new();
        internal static IDisposable TryBeginStartup() => Current.TryBegin(Startup);

        private readonly object Sync = new();
        private bool Stopping;
        private int Active;

        internal IDisposable TryBegin(string name) {
            lock (Sync) {
                if (Stopping) { return null; }
                var lease = TryAcquire(name, this);
                if (lease != null) { Active++; }
                return lease;
            }
        }

        internal bool StopAndWait(int milliseconds) {
            lock (Sync) {
                Stopping = true;
                if (Active > 0) { Monitor.Wait(Sync, milliseconds); }
                return Active == 0;
            }
        }

        private void End() {
            lock (Sync) {
                if (--Active == 0) { Monitor.PulseAll(Sync); }
            }
        }

        internal static IDisposable ReserveForUpdate(string name) =>
            TryAcquire(name, null) ?? throw new InvalidOperationException("VHD Studio is busy. Wait for disk operations to finish and retry.");

        private static Lease TryAcquire(string name, ServiceActivity owner) {
            var mutex = new Mutex(false, name);
            try {
                try {
                    if (!mutex.WaitOne(0)) { mutex.Dispose(); return null; }
                } catch (AbandonedMutexException) { } // The previous process exited. We own the mutex now.
                return new Lease(mutex, owner);
            } catch {
                mutex.Dispose();
                throw;
            }
        }

        private sealed class Lease(Mutex mutex, ServiceActivity owner) : IDisposable {
            public void Dispose() {
                mutex.ReleaseMutex();
                mutex.Dispose();
                owner?.End();
            }
        }
    }
}
