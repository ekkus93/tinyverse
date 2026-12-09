using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// On a phone the connect screen offers no hosting and the host screen cannot be reached (SPEC_ANDROID 1); on the
    /// desktop both stay as they were.
    /// </summary>
    public sealed class PhoneHostingTests
    {
        App app;
        string profile;

        [SetUp]
        public void SetUp() =>
            profile = Path.Combine(Path.GetTempPath(), "tv-profile-" + Guid.NewGuid().ToString("N").Substring(0, 8));

        [TearDown]
        public void TearDown()
        {
            app?.Dispose();
            app = null;
            ClientPlatform.Override = null;
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch (Exception) { }
        }

        [UnityTest]
        public IEnumerator OnAPhoneThereIsNoHosting()
        {
            ClientPlatform.Override = RuntimePlatform.Android;
            app = new App(new CommandLine { ProfileDirectory = profile });
            yield return null;
            Assert.IsFalse(app.UI.Connect.HostAvailable, "the host row is hidden");

            app.ShowHostScreen();
            yield return null;
            Assert.AreEqual(UIScreen.Connect, app.UI.Screen, "the host screen cannot be opened");

            app.HostFromCommandLine(profile, null);
            yield return null;
            Assert.AreEqual(UIScreen.Connect, app.UI.Screen, "nor hosting from the command line");
            Assert.IsFalse(File.Exists(Path.Combine(profile, "world.toml")), "no world was made");
        }

        [UnityTest]
        public IEnumerator OnTheDesktopHostingStays()
        {
            ClientPlatform.Override = RuntimePlatform.LinuxPlayer;
            app = new App(new CommandLine { ProfileDirectory = profile });
            yield return null;
            Assert.IsTrue(app.UI.Connect.HostAvailable, "the host row is shown");

            app.ShowHostScreen();
            yield return null;
            Assert.AreEqual(UIScreen.Host, app.UI.Screen, "the host screen opens");
        }
    }
}
