using System;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttachService;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public sealed class ServiceActivityTest {
        [TestMethod]
        public void ServiceStopClosesAdmissionButDrainsBothWorkers() {
            var activity = new ServiceActivity();
            using (var request = activity.TryBegin(Name())) {
                Assert.IsNotNull(request);
                using (var startup = activity.TryBegin(Name())) {
                    Assert.IsNotNull(startup);
                    Assert.IsFalse(activity.StopAndWait(0));
                    Assert.IsNull(activity.TryBegin(Name()));
                }
                Assert.IsFalse(activity.StopAndWait(0));
            }
            Assert.IsTrue(activity.StopAndWait(0));
            Assert.IsNull(activity.TryBegin(Name()));
        }

        [TestMethod]
        public void ActiveOperationDefersUpdateAndUpdateBlocksNewOperations() {
            var activity = new ServiceActivity();
            var name = Name();
            using (var request = activity.TryBegin(name)) {
                Assert.IsNotNull(request);
                Assert.IsInstanceOfType<InvalidOperationException>(OnWorker(() => {
                    using var reservation = ServiceActivity.ReserveForUpdate(name);
                }));
            }
            using (ServiceActivity.ReserveForUpdate(name)) {
                Assert.IsNull(OnWorker(() => {
                    using var operation = activity.TryBegin(name);
                    Assert.IsNull(operation);
                }));
            }
            using var resumed = activity.TryBegin(name);
            Assert.IsNotNull(resumed);
        }

        private static string Name() => @"Local\VhdStudio.Test." + Guid.NewGuid().ToString("N");

        // A mutex is recursive on the owning thread. Use a second owner, with no waits or real service.
        private static Exception OnWorker(Action action) {
            Exception error = null;
            var thread = new Thread(() => {
                try { action(); }
                catch (Exception ex) { error = ex; }
            }) { IsBackground = true };
            thread.Start();
            Assert.IsTrue(thread.Join(2000));
            return error;
        }
    }
}
