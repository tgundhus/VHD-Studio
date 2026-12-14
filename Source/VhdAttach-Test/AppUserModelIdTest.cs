using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    public class AppUserModelIdTest {
        [TestMethod]
        [DataRow(127)]
        [DataRow(128)]
        [DataRow(146)]
        [DataRow(147)]
        public void StartupId_PreservesShortPathsAndBoundsLongOnes(int length) {
            var directory = @"C:\" + new string('a', length - 3);
            var id = App.GetAppUserModelId(directory);

            Assert.IsTrue(id.Length <= 127);
            Assert.AreEqual(id, App.GetAppUserModelId(directory));
            if (length <= 127) {
                Assert.AreEqual(directory, id);
            } else {
                StringAssert.StartsWith(id, "VhdStudio.");
                Assert.AreNotEqual(id, App.GetAppUserModelId("D" + directory[1..]));
            }
        }
    }
}
