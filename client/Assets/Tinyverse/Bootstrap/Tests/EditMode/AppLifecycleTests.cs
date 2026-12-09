using NUnit.Framework;
using UnityEngine;
using Tinyverse.Net;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Pause and resume (SPEC_ANDROID 7), with a fake application and a clock the test sets.</summary>
    public sealed class AppLifecycleTests
    {
        sealed class FakeHost : IAppLifecycleHost
        {
            public AppState State { get; set; } = AppState.InWorld;
            public ConnectionState? ConnectionState { get; set; } = Tinyverse.Net.ConnectionState.Connected;
            public int Saves, Forced, Rejoins;
            public bool CanRejoin = true;
            public bool? KeepOn;
            public bool PickingFile { get; set; }
            public void SaveSettings() => Saves++;
            public void ForceReconnect(string reason) => Forced++;
            public bool Rejoin() { Rejoins++; return CanRejoin; }
            public void SetKeepScreenOn(bool keepOn) => KeepOn = keepOn;
        }

        FakeHost host;
        AppLifecycle life;

        [SetUp]
        public void SetUp()
        {
            host = new FakeHost();
            life = new AppLifecycle(host);
            ClientPlatform.Override = RuntimePlatform.Android;
        }

        [TearDown]
        public void TearDown() => ClientPlatform.Override = null;

        [Test]
        public void Pause_SavesTheSettingsOnce()
        {
            life.OnPause(true, 100);
            life.OnPause(true, 101);
            Assert.AreEqual(1, host.Saves);
            Assert.IsTrue(life.Paused);
        }

        [Test]
        public void ShortPause_WithAHealthyConnection_DoesNothing()
        {
            life.OnPause(true, 100);
            life.OnPause(false, 101.5);
            Assert.AreEqual(0, host.Forced);
            Assert.AreEqual(0, host.Rejoins);
            Assert.IsFalse(life.Paused);
        }

        [Test]
        public void LongPause_ForcesOneReconnect()
        {
            life.OnPause(true, 100);
            life.OnPause(false, 400);
            life.OnPause(false, 401);
            Assert.AreEqual(1, host.Forced);
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void PauseForTheFilePicker_DoesNotReconnect_UnlessVeryLong()
        {
            host.PickingFile = true;
            life.OnPause(true, 100);
            host.PickingFile = false; // the pick may have answered before the resume arrives
            life.OnPause(false, 110);
            Assert.AreEqual(0, host.Forced, "10 s in the picker keeps the connection");

            host.PickingFile = true;
            life.OnPause(true, 200);
            life.OnPause(false, 200 + life.MinAwayWhilePicking);
            Assert.AreEqual(1, host.Forced, "a very long absence is still taken to have killed the socket");

            host.PickingFile = false;
            life.OnPause(true, 300);
            life.OnPause(false, 300 + life.MinAway);
            Assert.AreEqual(2, host.Forced, "the next ordinary pause uses the short threshold again");
        }

        [Test]
        public void LongPause_WhileAlreadyReconnecting_AddsNothing()
        {
            host.ConnectionState = Tinyverse.Net.ConnectionState.Reconnecting;
            life.OnPause(true, 100);
            life.OnPause(false, 400);
            Assert.AreEqual(0, host.Forced);
        }

        [Test]
        public void TheConnectionGaveUpWhileAway_TheLastWorldIsJoinedAgain()
        {
            life.OnPause(true, 100);
            host.State = AppState.FrontEnd;
            host.ConnectionState = null;
            life.OnPause(false, 130);
            Assert.AreEqual(1, host.Rejoins);
            Assert.AreEqual(0, host.Forced);
        }

        [Test]
        public void PauseOnTheConnectScreen_DoesNothingOnResume()
        {
            host.State = AppState.FrontEnd;
            host.ConnectionState = null;
            life.OnPause(true, 100);
            life.OnPause(false, 1000);
            Assert.AreEqual(1, host.Saves, "settings are saved all the same");
            Assert.AreEqual(0, host.Forced);
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void ResumeWithoutPause_DoesNothing()
        {
            life.OnPause(false, 1000);
            Assert.AreEqual(0, host.Forced);
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void OnADesktop_APauseNeverReconnects_ButSavesTheSettings()
        {
            ClientPlatform.Override = RuntimePlatform.LinuxPlayer;
            life.OnPause(true, 100);
            life.OnPause(false, 1000);
            Assert.AreEqual(1, host.Saves);
            Assert.AreEqual(0, host.Forced);
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void LosingFocus_SavesButNeverDisconnects_OnEveryPlatform()
        {
            foreach (var p in new[] { RuntimePlatform.LinuxPlayer, RuntimePlatform.Android })
            {
                ClientPlatform.Override = p;
                life.OnFocus(false);
                life.OnFocus(true);
            }
            Assert.AreEqual(2, host.Saves);
            Assert.AreEqual(0, host.Forced);
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void ScreenStaysOnInAWorld_AndMaySleepElsewhere_OnAPhone()
        {
            life.OnStateChanged(AppState.InWorld);
            Assert.AreEqual(true, host.KeepOn);
            life.OnStateChanged(AppState.FrontEnd);
            Assert.AreEqual(false, host.KeepOn);
            life.OnStateChanged(AppState.Connecting);
            Assert.AreEqual(false, host.KeepOn);
        }

        [Test]
        public void OnADesktop_TheScreenSleepSettingIsLeftAlone()
        {
            ClientPlatform.Override = RuntimePlatform.LinuxPlayer;
            life.OnStateChanged(AppState.InWorld);
            Assert.IsNull(host.KeepOn);
        }
    }
}
