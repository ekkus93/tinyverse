using System;

namespace Tinyverse.Bootstrap
{
    /// <summary>What <see cref="AppLifecycle"/> asks of the application.</summary>
    public interface IAppLifecycleHost
    {
        AppState State { get; }
        /// <summary>The world connection's state while in a world, else null.</summary>
        Net.ConnectionState? ConnectionState { get; }
        void SaveSettings();
        /// <summary>Treats the world connection as lost: it reconnects with the same token.</summary>
        void ForceReconnect(string reason);
        /// <summary>Joins the last world again (the connection gave up while away). False when there is nothing to rejoin.</summary>
        bool Rejoin();
        /// <summary>Whether the screen is kept awake.</summary>
        void SetKeepScreenOn(bool keepOn);
        /// <summary>Whether the app's own file picker is open (it covers the app, which pauses it).</summary>
        bool PickingFile { get; }
        /// <summary>The current world session (compared by identity only), or null.</summary>
        object CurrentSession { get; }
    }

    /// <summary>
    /// Going to the background and coming back (SPEC_ANDROID 7). On pause the settings are saved. A phone may then
    /// kill the app, or leave its socket dead without telling it; on resume after a pause of
    /// <see cref="MinAway"/> or more the connection is treated as lost, so it rejoins at once with the same token
    /// (no prompt: the token and the remembered certificate are used). If the connection gave up meanwhile, the
    /// last world is joined again. A short pause with a healthy connection does nothing. Reconnecting is for a
    /// phone only: a desktop player losing focus is not a reason to reconnect. The screen stays on while in a world.
    /// </summary>
    public sealed class AppLifecycle
    {
        /// <summary>A pause at least this long (seconds) is assumed to have killed the socket.</summary>
        public double MinAway = 3.0;

        /// <summary>
        /// The same for a pause that began while the app's own file picker was open: choosing a file takes a while
        /// and is not leaving the app, so only a long absence is taken to have killed the socket.
        /// </summary>
        public double MinAwayWhilePicking = 60.0;

        /// <summary>
        /// Seconds after a long absence during which the paused session giving up still rejoins. While the app is in
        /// the background its reconnect attempts can run with the network blocked, use up their tries and report
        /// the give-up only as the app comes back, a frame after the resume has been handled.
        /// </summary>
        public double RejoinGrace = 30.0;

        readonly IAppLifecycleHost host;
        double pausedAt = -1;
        bool wasInWorld;
        bool wasPicking;
        object pausedSession;
        bool pausedSessionGaveUp;
        // The session that came back still reconnecting after a long absence, and until when its giving up rejoins.
        object recovering;
        double recoverUntil = -1;
        bool rejoinDue;

        public AppLifecycle(IAppLifecycleHost host)
        {
            this.host = host ?? throw new ArgumentNullException(nameof(host));
        }

        public bool Paused => pausedAt >= 0;

        /// <summary>Wall-clock seconds (counts time spent suspended, unlike the frame clocks).</summary>
        public static double Now() => (DateTime.UtcNow - new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        static bool Mobile => ClientPlatform.IsMobile(ClientPlatform.Current);

        /// <summary>Unity's OnApplicationPause.</summary>
        public void OnPause(bool paused, double now)
        {
            if (paused)
            {
                if (Paused) return;
                pausedAt = now;
                wasInWorld = host.State == AppState.InWorld;
                wasPicking = host.PickingFile;
                pausedSession = wasInWorld ? host.CurrentSession : null;
                host.SaveSettings();
                return;
            }
            if (!Paused) return;
            double away = now - pausedAt;
            pausedAt = -1;
            bool wasIn = wasInWorld;
            object session = pausedSession;
            bool gaveUp = pausedSessionGaveUp;
            double minAway = wasPicking ? MinAwayWhilePicking : MinAway;
            wasInWorld = false;
            wasPicking = false;
            pausedSession = null;
            pausedSessionGaveUp = false;
            if (!Mobile || !wasIn) return;
            if (host.State == AppState.InWorld)
            {
                if (away < minAway) return;
                if (host.ConnectionState == Net.ConnectionState.Connected)
                    host.ForceReconnect($"The app was in the background for {away:0} s.");
                else if (session != null && ReferenceEquals(session, host.CurrentSession))
                {
                    recovering = session;
                    recoverUntil = now + RejoinGrace;
                }
            }
            else if (host.State == AppState.FrontEnd && gaveUp)
            {
                // The paused session's connection gave up while the app was away.
                host.Rejoin();
            }
        }

        /// <summary>Unity's OnApplicationFocus: losing focus only saves the settings; it never disconnects.</summary>
        public void OnFocus(bool focused)
        {
            if (!focused && !Paused) host.SaveSettings();
        }

        /// <summary>The application state changed: on a phone the screen stays on in a world and may sleep elsewhere.</summary>
        public void OnStateChanged(AppState s)
        {
            if (s != AppState.InWorld && recovering != null) EndRecovery(); // Leave, switching worlds
            if (Mobile) host.SetKeepScreenOn(s == AppState.InWorld);
        }

        /// <summary>
        /// A session ended by itself: its connection gave up, or the player was kicked. Leaving, switching worlds and
        /// shutting down end a session without this. When it is the session that came back from a long absence still
        /// reconnecting, and the grace has not run out, it is joined again once (on the next <see cref="Tick"/>).
        /// </summary>
        public void OnSessionEnded(object session, bool kicked) => OnSessionEnded(session, kicked, Now());

        /// <summary><see cref="OnSessionEnded(object, bool)"/> at a given wall-clock time (tests set it).</summary>
        public void OnSessionEnded(object session, bool kicked, double now)
        {
            if (Paused && session != null && ReferenceEquals(session, pausedSession) && !kicked) pausedSessionGaveUp = true;
            bool mine = session != null && ReferenceEquals(session, recovering);
            bool inTime = now <= recoverUntil;
            recovering = null;
            recoverUntil = -1;
            if (mine && inTime && !kicked && Mobile) rejoinDue = true;
        }

        /// <summary>
        /// A new session began (a fresh connection or a world switch): a recovery set up for an earlier one is void.
        /// </summary>
        public void OnSessionStarted() => EndRecovery();

        /// <summary>
        /// The connection of <paramref name="session"/> changed state. Reaching Connected is the reconnect the
        /// recovery was set up for succeeding, which consumes it: a later failure of the same session, even inside
        /// the old window, is an ordinary disconnect and not ours to rejoin.
        /// </summary>
        public void OnConnectionState(object session, Net.ConnectionState state)
        {
            if (state == Net.ConnectionState.Connected && session != null && ReferenceEquals(session, recovering))
                EndRecovery();
        }

        void EndRecovery()
        {
            recovering = null;
            recoverUntil = -1;
            rejoinDue = false;
        }

        /// <summary>Once a frame: a rejoin decided in <see cref="OnSessionEnded(object, bool, double)"/> runs here,
        /// outside the session's ending.</summary>
        public void Tick()
        {
            if (!rejoinDue) return;
            rejoinDue = false;
            if (host.State == AppState.FrontEnd) host.Rejoin();
        }
    }
}
