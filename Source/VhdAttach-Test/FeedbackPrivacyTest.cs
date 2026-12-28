using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VhdAttach;

namespace VhdAttachTest {
    [TestClass]
    [TestCategory("Quick")]
    public class FeedbackPrivacyTest {
        [TestMethod]
        public void CrashPreviewOmitsPathsMessagesNestedErrorsAndData() {
            var error = new IOException(@"C:\Users\PrivateName\client.vhdx", new Exception(@"\\nas\confidential"));
            error.Data["tenant"] = "sensitive";
            try { throw error; }
            catch (IOException caught) {
                var (title, body) = Feedback.CreateReport(caught);
                Assert.AreEqual("IOException", title);
                StringAssert.Contains(body, "VHD Studio");
                StringAssert.Contains(body, "0x");
                foreach (var secret in new[] { "PrivateName", "client.vhdx", "nas", "confidential", "sensitive", nameof(FeedbackPrivacyTest) }) {
                    Assert.IsFalse((title + body).Contains(secret, StringComparison.Ordinal));
                }
            }
        }
    }
}
