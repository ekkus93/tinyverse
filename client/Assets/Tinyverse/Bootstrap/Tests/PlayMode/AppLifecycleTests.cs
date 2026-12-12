using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The app going to the background and coming back, as on a phone, against the real server.</summary>
    public sealed class AppLifecyclePlayTests
    {
        ServerFixture server;
        App app;
        Driver driver;
        string profile;

        [SetUp]
        public void SetUp()
        {
            Binaries.Require();
            ClientPlatform.Override = RuntimePlatform.Android;
            profile = Path.Combine(Path.GetTempPath(), "tv-profile-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        [TearDown]
        public void TearDown()
        {
            ClientPlatform.Override = null;
            Screen.sleepTimeout = SleepTimeout.SystemSetting;
            app?.Dispose();
            app = null;
            if (driver != null) UnityEngine.Object.Destroy(driver.gameObject);
            server?.Dispose();
            server?.AssertNothingLeft();
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch (Exception) { }
        }

        IEnumerator Start()
        {
            server = new ServerFixture();
            yield return server.Start();
            app = new App(new CommandLine { ProfileDirectory = profile });
            driver = new GameObject("App driver").AddComponent<Driver>();
            driver.OnUpdate = dt => app?.Tick(dt);
            driver.OnLateUpdate = () => app?.LateTick();
            Assert.IsFalse(app.KeepScreenOn, "the connect screen may sleep");
            app.Connect(server.Url, "Phoner", "");
            yield return InWorld();
        }

        IEnumerator InWorld() =>
            Wait.For(() => app.State == AppState.InWorld && app.Session != null && app.Session.SnapshotComplete, 20f, "the world");

        /// <summary>The user ids of the avatars the server lists to a new observer.</summary>
        IEnumerator ServerAvatars(List<string> into)
        {
            using (var o = new Observer())
            {
                o.Conn.Snapshot += (s, _) => { foreach (var a in s.Avatars) into.Add(a.UserId); };
                yield return o.Join(server.Url, "Watcher", server.OwnerToken);
                yield return Wait.For(() => o.Conn.SnapshotState.IsComplete, 10f, "the observer's snapshot");
            }
        }

        [UnityTest]
        public IEnumerator InAWorldTheScreenStaysOn_AndAfterLeavingItMaySleep()
        {
            yield return Start();
            Assert.IsTrue(app.KeepScreenOn);
            app.Leave();
            Assert.IsFalse(app.KeepScreenOn);
        }

        [UnityTest]
        public IEnumerator PauseSavesTheSettings()
        {
            yield return Start();
            string file = Path.Combine(profile, SettingsStore.FileName);
            File.Delete(file);
            app.Lifecycle.OnPause(true, 100);
            Assert.IsTrue(File.Exists(file));
            app.Lifecycle.OnPause(false, 101);
        }

        [UnityTest]
        public IEnumerator ShortPause_KeepsTheSameConnection()
        {
            yield return Start();
            var session = app.Session;
            app.Lifecycle.OnPause(true, 100);
            app.Lifecycle.OnPause(false, 101);
            yield return Wait.Seconds(1.5f);
            Assert.AreSame(session, app.Session);
            Assert.AreEqual(1, session.WelcomeCount, "no reconnect");
            Assert.AreEqual(Net.ConnectionState.Connected, session.Connection.State);
        }

        [UnityTest]
        public IEnumerator LongPause_ReconnectsAsTheSameUser_WithoutAskingAnything()
        {
            yield return Start();
            var session = app.Session;
            string userId = session.UserId;
            string token = new FileTokenStore(profile).Get(WorldAddress.Normalize(server.Url)).SessionToken;

            app.Lifecycle.OnPause(true, 100);
            app.Lifecycle.OnPause(false, 400); // five minutes later; the socket may be dead
            yield return Wait.For(() => session.WelcomeCount == 2 && session.SnapshotComplete, 20f, "the reconnect");

            Assert.AreSame(session, app.Session, "the same session carries on");
            Assert.AreEqual(AppState.InWorld, app.State);
            Assert.AreEqual(userId, session.UserId);
            Assert.AreEqual(token, new FileTokenStore(profile).Get(WorldAddress.Normalize(server.Url)).SessionToken);
            Assert.IsFalse(app.UI.Confirm.IsVisible, "no prompt");
            Assert.AreEqual(UIScreen.Hud, app.UI.Screen);
            Assert.IsTrue(app.KeepScreenOn);

            var avatars = new List<string>();
            yield return ServerAvatars(avatars);
            CollectionAssert.Contains(avatars, userId, "the avatar is on the server again");
        }

        [UnityTest]
        public IEnumerator TheConnectionEndedWhileAway_ResumeJoinsTheSameWorldAgain()
        {
            yield return Start();
            string userId = app.Session.UserId;
            app.Lifecycle.OnPause(true, 100);
            // As if the reconnect attempts ran out while the app was in the background.
            app.Session.Connection.Close();
            yield return Wait.For(() => app.State == AppState.FrontEnd, 10f, "the front end");
            Assert.IsFalse(app.KeepScreenOn);

            app.Lifecycle.OnPause(false, 130);
            yield return InWorld();
            Assert.AreEqual(userId, app.Session.UserId, "the stored token brings back the same user");
            Assert.IsFalse(app.UI.Confirm.IsVisible, "no prompt");
            Assert.IsFalse(app.UI.Connect.IsBusy);
            Assert.IsTrue(app.KeepScreenOn);

            var avatars = new List<string>();
            yield return ServerAvatars(avatars);
            CollectionAssert.Contains(avatars, userId);
        }

        [UnityTest]
        public IEnumerator AfterTheResumeReconnectSucceeds_ASecondDisconnectInTheOldWindowIsNotRejoined()
        {
            yield return Start();
            var session = app.Session;
            app.Lifecycle.OnPause(true, 100);
            Assert.IsTrue(session.Connection.ForceReconnect("the socket died while away"));
            Assert.AreEqual(Net.ConnectionState.Reconnecting, session.Connection.State);
            app.Lifecycle.OnPause(false, 400); // back while still reconnecting: the recovery window opens
            yield return Wait.For(() => session.WelcomeCount == 2 && session.SnapshotComplete, 20f, "the reconnect");

            // An independent, final disconnection of the same session, inside the old 30 s window.
            session.Connection.Close();
            yield return Wait.For(() => app.State == AppState.FrontEnd, 10f, "the front end");
            yield return Wait.Seconds(1.5f);
            Assert.AreEqual(AppState.FrontEnd, app.State, "no lifecycle rejoin");
            Assert.IsNull(app.Session);
            Assert.AreEqual(UIScreen.Connect, app.UI.Screen);
        }

        [UnityTest]
        public IEnumerator PauseOnTheConnectScreen_ChangesNothing()
        {
            server = new ServerFixture();
            yield return server.Start();
            app = new App(new CommandLine { ProfileDirectory = profile });
            app.Lifecycle.OnPause(true, 100);
            app.Lifecycle.OnPause(false, 1000);
            yield return null;
            Assert.AreEqual(AppState.FrontEnd, app.State);
            Assert.AreEqual(UIScreen.Connect, app.UI.Screen);
            Assert.IsFalse(app.UI.Connect.IsBusy);
        }

        [UnityTest]
        public IEnumerator OnADesktop_FocusLossAndALongPause_NeverReconnect()
        {
            ClientPlatform.Override = null; // the real platform: a desktop
            yield return Start();
            Assert.IsFalse(app.KeepScreenOn, "a desktop's screen setting is left alone");
            var session = app.Session;
            app.Lifecycle.OnFocus(false);
            app.Lifecycle.OnPause(true, 100);
            app.Lifecycle.OnPause(false, 1000);
            app.Lifecycle.OnFocus(true);
            yield return Wait.Seconds(1.5f);
            Assert.AreSame(session, app.Session);
            Assert.AreEqual(1, session.WelcomeCount);
            Assert.AreEqual(Net.ConnectionState.Connected, session.Connection.State);
        }
    }
}
