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
            public object CurrentSession { get; set; } = new object();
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

        // The paused session comes back still reconnecting; its give-up arrives a frame later (seen on a Galaxy A54
        // after five minutes away: the attempts had run with the network blocked).
        object ResumeLongWhileReconnecting(double pauseAt = 100, double resumeAt = 400)
        {
            var session = host.CurrentSession;
            life.OnPause(true, pauseAt);
            host.ConnectionState = Tinyverse.Net.ConnectionState.Reconnecting;
            life.OnPause(false, resumeAt);
            return session;
        }

        void GiveUp(object session, double now, bool kicked = false)
        {
            life.OnSessionEnded(session, kicked, now);
            host.State = AppState.FrontEnd;
            host.ConnectionState = null;
            host.CurrentSession = null;
        }

        [Test]
        public void LongPause_WhileReconnecting_RejoinsOnceWhenThatSessionGivesUpJustAfter()
        {
            var session = ResumeLongWhileReconnecting();
            Assert.AreEqual(0, host.Forced);
            Assert.AreEqual(0, host.Rejoins);

            GiveUp(session, 401);
            Assert.AreEqual(0, host.Rejoins, "not inside the session's ending");
            life.Tick();
            Assert.AreEqual(1, host.Rejoins);
            life.Tick();
            Assert.AreEqual(1, host.Rejoins, "once");
            life.OnSessionEnded(session, false, 402);
            life.Tick();
            Assert.AreEqual(1, host.Rejoins, "a second report of the same give-up adds nothing");
        }

        [Test]
        public void AGiveUpAfterTheGrace_IsNotRejoined()
        {
            var session = ResumeLongWhileReconnecting();
            GiveUp(session, 400 + life.RejoinGrace + 1);
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void AShortPause_WhileReconnecting_DoesNotRejoinOnAGiveUp()
        {
            var session = ResumeLongWhileReconnecting(100, 101);
            GiveUp(session, 102);
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void ReconnectingSuccessfully_ThenGivingUpLater_IsNotRejoined()
        {
            var session = ResumeLongWhileReconnecting();
            host.ConnectionState = Tinyverse.Net.ConnectionState.Connected;
            GiveUp(session, 400 + life.RejoinGrace + 120);
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        // F4: the reconnect the recovery was set up for succeeded; a later, independent failure of the same session
        // inside the old window is the normal disconnect, not a lifecycle rejoin.
        [Test]
        public void ASuccessfulReconnect_EndsTheRecovery_SoASecondFailureInTheOldWindowDoesNotRejoin()
        {
            var session = ResumeLongWhileReconnecting();
            host.ConnectionState = Tinyverse.Net.ConnectionState.Connected;
            life.OnConnectionState(session, Tinyverse.Net.ConnectionState.Connected);
            host.ConnectionState = Tinyverse.Net.ConnectionState.Reconnecting;
            life.OnConnectionState(session, Tinyverse.Net.ConnectionState.Reconnecting);
            GiveUp(session, 405); // well inside the 30 s window
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void ReconnectingStatesBeforeTheSuccess_KeepTheRecovery()
        {
            var session = ResumeLongWhileReconnecting();
            life.OnConnectionState(session, Tinyverse.Net.ConnectionState.Reconnecting);
            life.OnConnectionState(session, Tinyverse.Net.ConnectionState.Connecting);
            life.OnConnectionState(session, Tinyverse.Net.ConnectionState.Joining);
            GiveUp(session, 405);
            life.Tick();
            Assert.AreEqual(1, host.Rejoins);
        }

        [Test]
        public void AnotherSessionsReconnect_DoesNotEndTheRecovery()
        {
            var session = ResumeLongWhileReconnecting();
            life.OnConnectionState(new object(), Tinyverse.Net.ConnectionState.Connected);
            GiveUp(session, 405);
            life.Tick();
            Assert.AreEqual(1, host.Rejoins);
        }

        [Test]
        public void ANewSession_InvalidatesAnEarlierRecovery()
        {
            var session = ResumeLongWhileReconnecting();
            life.OnSessionStarted();
            GiveUp(session, 405);
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void AGiveUpBeforeTheResume_RejoinsOnceEvenIfTheReconnectSucceededEarlier()
        {
            // Other order: the session gave up while away; a stale success report must not matter after that.
            var session = host.CurrentSession;
            life.OnPause(true, 100);
            life.OnConnectionState(session, Tinyverse.Net.ConnectionState.Connected);
            GiveUp(session, 120);
            life.OnPause(false, 130);
            Assert.AreEqual(1, host.Rejoins);
        }

        [Test]
        public void LeavingDuringTheGrace_NeverRejoins()
        {
            ResumeLongWhileReconnecting();
            // Leave ends the session without it reporting an end of its own.
            host.State = AppState.FrontEnd;
            host.ConnectionState = null;
            host.CurrentSession = null;
            life.OnStateChanged(AppState.FrontEnd);
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void BeingKickedDuringTheGrace_NeverRejoins()
        {
            var session = ResumeLongWhileReconnecting();
            GiveUp(session, 401, kicked: true);
            life.Tick();
            Assert.AreEqual(0, host.Rejoins);
        }

        [Test]
        public void AnotherWorldsSessionGivingUp_DoesNotRejoin()
        {
            ResumeLongWhileReconnecting();
            // The player switched worlds during the grace; that new session's connection then gives up.
            var other = new object();
            host.CurrentSession = other;
            GiveUp(other, 410);
            life.Tick();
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
            var session = host.CurrentSession;
            life.OnPause(true, 100);
            GiveUp(session, 120);
            life.OnPause(false, 130);
            Assert.AreEqual(1, host.Rejoins);
            Assert.AreEqual(0, host.Forced);
            life.OnPause(true, 200);
            life.OnPause(false, 500);
            Assert.AreEqual(1, host.Rejoins, "a later pause on the connect screen does not rejoin again");
        }

        [Test]
        public void KickedWhileAway_IsNotRejoinedOnResume()
        {
            var session = host.CurrentSession;
            life.OnPause(true, 100);
            GiveUp(session, 120, kicked: true);
            life.OnPause(false, 130);
            Assert.AreEqual(0, host.Rejoins);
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
