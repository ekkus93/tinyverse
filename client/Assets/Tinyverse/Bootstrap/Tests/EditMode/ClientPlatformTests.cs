using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>What the client offers on each platform (SPEC_ANDROID 1 and 7).</summary>
    public sealed class ClientPlatformTests
    {
        [TearDown]
        public void TearDown() => ClientPlatform.Override = null;

        [TestCase(RuntimePlatform.Android)]
        [TestCase(RuntimePlatform.IPhonePlayer)]
        public void APhoneOnlyJoins(RuntimePlatform p)
        {
            Assert.IsTrue(ClientPlatform.IsMobile(p));
            Assert.IsFalse(ClientPlatform.CanHost(p), "no hosting");
            Assert.IsFalse(ClientPlatform.HasWindow(p), "no window to fit");
            Assert.IsFalse(ClientPlatform.ReadsCommandLine(p), "no start-up options");
        }

        [TestCase(RuntimePlatform.LinuxPlayer)]
        [TestCase(RuntimePlatform.LinuxEditor)]
        [TestCase(RuntimePlatform.WindowsPlayer)]
        [TestCase(RuntimePlatform.OSXPlayer)]
        public void ADesktopDoesEverything(RuntimePlatform p)
        {
            Assert.IsFalse(ClientPlatform.IsMobile(p));
            Assert.IsTrue(ClientPlatform.CanHost(p));
            Assert.IsTrue(ClientPlatform.HasWindow(p));
            Assert.IsTrue(ClientPlatform.ReadsCommandLine(p));
        }

        [Test]
        public void TheOverrideStandsInForTheRealPlatform()
        {
            Assert.AreEqual(Application.platform, ClientPlatform.Current);
            ClientPlatform.Override = RuntimePlatform.Android;
            Assert.AreEqual(RuntimePlatform.Android, ClientPlatform.Current);
            ClientPlatform.Override = null;
            Assert.AreEqual(Application.platform, ClientPlatform.Current);
        }
    }
}
