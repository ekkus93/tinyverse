using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The Wi-Fi rule in the whole App, against the real server, with the network faked (SPEC_ANDROID_WIFI 4 and 6).</summary>
    public sealed class NetworkRuleSessionTests
    {
        sealed class FakeNetwork : INetworkSource
        {
            public volatile bool Local;
            public volatile int Binds, Clears;
            public bool LocalNetworkAvailable => Local;
            public bool BindFails;
            public bool BindToLocal() { Binds++; return !BindFails; }
            public void ClearBinding() => Clears++;
        }

        ServerFixture server;
        App app;
        Driver driver;
        string profile;
        FakeNetwork net;

        [SetUp]
        public void SetUp()
        {
            Binaries.Require();
            net = new FakeNetwork();
            profile = Path.Combine(Path.GetTempPath(), "tv-profile-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        IEnumerator Start(bool allowMobileData = false)
        {
            if (allowMobileData)
            {
                var store = new SettingsStore(profile);
                store.Load();
                store.Current.client.AllowMobileData = true;
                store.Save();
            }
            server = new ServerFixture();
            yield return server.Start();
            app = new App(new CommandLine { ProfileDirectory = profile });
            app.Network = net;
            driver = new GameObject("App driver").AddComponent<Driver>();
            driver.OnUpdate = dt => app?.Tick(dt);
            driver.OnLateUpdate = () => app?.LateTick();
        }

        [TearDown]
        public void TearDown()
        {
            app?.Dispose();
            app = null;
            if (driver != null) UnityEngine.Object.Destroy(driver.gameObject);
            server?.Dispose();
            server?.AssertNothingLeft();
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch (Exception) { }
        }

        /// <summary>The server listens on 127.0.0.1 only, so the rule is told that no host is this device: it is "on the network".</summary>
        string LanLookingUrl
        {
            get
            {
                app.LoopbackCheck = _ => false;
                return server.Url;
            }
        }

        IEnumerator InWorld() =>
            Wait.For(() => app.State == AppState.InWorld && app.Session != null && app.Session.SnapshotComplete, 15f, "the world");

        [UnityTest]
        public IEnumerator NoAllowedNetwork_RefusesWithTheMessage_WithoutTrying()
        {
            yield return Start();
            net.Local = false;
            app.Connect(LanLookingUrl, "Phone", "");
            Assert.AreEqual(AppState.FrontEnd, app.State, "refused at once");
            Assert.AreEqual(NetworkRules.NotOnWifiMessage, app.UI.Connect.ErrorText);
            Assert.AreEqual(0, net.Binds + net.Clears, "nothing was bound or cleared");
            Assert.IsFalse(app.UI.Connect.IsBusy);
        }

        [UnityTest]
        public IEnumerator WithWifi_ConnectsOverTheBoundNetwork()
        {
            yield return Start();
            net.Local = true;
            app.Connect(LanLookingUrl, "Phone", "");
            yield return InWorld();
            Assert.GreaterOrEqual(net.Binds, 1);
            Assert.AreEqual(0, net.Clears);
        }

        [UnityTest]
        public IEnumerator MobileDataAllowed_ConnectsWithTheBindingCleared_EvenWithNoWifi()
        {
            yield return Start(allowMobileData: true);
            net.Local = false;
            Assert.IsTrue(app.UI.Settings.Settings.AllowMobileData, "the saved setting is shown");
            app.Connect(LanLookingUrl, "Phone", "");
            yield return InWorld();
            Assert.AreEqual(0, net.Binds);
            Assert.GreaterOrEqual(net.Clears, 1);
        }

        [UnityTest]
        public IEnumerator Loopback_StillConnects_WhenTheSourceSaysNoNetwork()
        {
            yield return Start();
            net.Local = false;
            app.Connect(server.Url, "Phone", "");
            yield return InWorld();
            Assert.GreaterOrEqual(net.Clears, 1, "the binding is cleared for a loopback world");
            Assert.AreEqual(0, net.Binds);
        }

        [UnityTest]
        public IEnumerator WifiLostInAWorld_WaitsWithoutMobileData_AndRejoinsWithTheSameTokenWhenItReturns()
        {
            yield return Start();
            net.Local = true;
            app.Connect(LanLookingUrl, "Phone", "");
            yield return InWorld();
            var session = app.Session;
            string userId = session.UserId;
            int clears = net.Clears;

            net.Local = false;
            Assert.IsTrue(session.Connection.ForceReconnect("Wi-Fi was lost"));
            yield return Wait.For(() => app.WaitingForNetwork, 10f, "the wait");
            yield return Wait.For(() => app.UI.StatusBar.StateText == NetworkRules.WaitingForWifiText, 5f, "the text");
            yield return Wait.Seconds(1.5f);
            Assert.AreEqual(Net.ConnectionState.Reconnecting, session.Connection.State, "still waiting, not given up");
            Assert.AreEqual(1, session.WelcomeCount, "nothing connected");
            Assert.AreEqual(clears, net.Clears, "never moved to mobile data");

            net.Local = true;
            yield return Wait.For(() => session.WelcomeCount == 2 && session.SnapshotComplete, 20f, "the rejoin");
            Assert.AreSame(session, app.Session);
            Assert.AreEqual(userId, session.UserId, "the same token: the same user");
            Assert.IsFalse(app.WaitingForNetwork);
            yield return Wait.For(() => app.UI.StatusBar.StateText == "Connected", 5f, "connected again");
        }
    }
}
