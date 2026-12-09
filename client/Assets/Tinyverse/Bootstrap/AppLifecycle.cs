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

        readonly IAppLifecycleHost host;
        double pausedAt = -1;
        bool wasInWorld;
        bool wasPicking;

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
                host.SaveSettings();
                return;
            }
            if (!Paused) return;
            double away = now - pausedAt;
            pausedAt = -1;
            bool wasIn = wasInWorld;
            double minAway = wasPicking ? MinAwayWhilePicking : MinAway;
            wasInWorld = false;
            wasPicking = false;
            if (!Mobile || !wasIn) return;
            if (host.State == AppState.InWorld)
            {
                if (host.ConnectionState == Net.ConnectionState.Connected && away >= minAway)
                    host.ForceReconnect($"The app was in the background for {away:0} s.");
            }
            else if (host.State == AppState.FrontEnd)
            {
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
            if (Mobile) host.SetKeepScreenOn(s == AppState.InWorld);
        }
    }
}
