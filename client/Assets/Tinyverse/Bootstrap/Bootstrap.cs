using System.Collections;
using System.Globalization;
using System.IO;
using Tinyverse.UI;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The only scene object. Creates the <see cref="App"/>, runs it every frame (before the avatars and
    /// the UI, so network events land first), acts on the command line and shuts down cleanly on quit.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class Bootstrap : MonoBehaviour
    {
        App app;
        FrameRatePolicy frameRate;
        CommandLine args;
        float nextShot;
        int shotCount;
        bool touring;

        public App App => app;

        void Awake()
        {
            frameRate = new FrameRatePolicy(ClientPlatform.Current);
            frameRate.Check();
            args = ClientPlatform.ReadsCommandLine(ClientPlatform.Current)
                ? CommandLine.FromEnvironment()
                : Debug.isDebugBuild && ClientPlatform.Current == RuntimePlatform.Android
                    ? CommandLine.ForPhoneDevelopment(LaunchExtra("tinyverse"))
                    : CommandLine.Parse(System.Array.Empty<string>());
            foreach (var e in args.Errors) Debug.LogWarning("[Bootstrap] " + e);
            Debug.Log("[Bootstrap] Tinyverse " + Application.version);
            app = new App(args, transform);
#if UNITY_ANDROID && !UNITY_EDITOR
            Application.deepLinkActivated += OnDeepLink;
            OnDeepLink(Application.absoluteURL);
#endif
            Application.quitting += OnQuitting;
            DemoScript.ShotWanted += OnDemoShot;
            if (!string.IsNullOrEmpty(args.ScreenshotDirectory))
            {
                args.ScreenshotDirectory = Path.GetFullPath(args.ScreenshotDirectory);
                Directory.CreateDirectory(args.ScreenshotDirectory);
                nextShot = args.ScreenshotEvery > 0 ? args.ScreenshotEvery : float.MaxValue;
            }
        }

        IEnumerator Start()
        {
            if (args.ScreenshotTour && args.ScreenshotDirectory != null)
            {
                touring = true;
                yield return new WaitForSecondsRealtime(1.5f);
                yield return Shot("connect");
                app.ShowHostScreen();
                yield return new WaitForSecondsRealtime(0.8f);
                yield return Shot("host");
                app.UI.ShowScreen(UIScreen.Connect);
                yield return new WaitForSecondsRealtime(0.3f);
                touring = false;
            }

            if (!string.IsNullOrEmpty(args.HostWorldDirectory))
                app.HostFromCommandLine(args.HostWorldDirectory, args.Port);
            else if (!string.IsNullOrEmpty(args.ConnectAddress))
                app.Connect(args.ConnectAddress, string.IsNullOrEmpty(args.Name) ? "Visitor" : args.Name, args.Password ?? "", ReadToken());

            if (args.ScreenshotTour && args.ScreenshotDirectory != null)
            {
                // In-world panels, once the world is ready.
                float waited = 0f;
                while ((app.Session == null || !app.Session.SnapshotComplete) && waited < 30f)
                {
                    waited += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (app.Session == null) yield break;
                yield return new WaitForSecondsRealtime(4f);
                touring = true;
                app.UI.OpenMenu();
                yield return new WaitForSecondsRealtime(0.6f);
                yield return Shot("menu");
                app.UI.OpenSettings();
                yield return new WaitForSecondsRealtime(0.6f);
                yield return Shot("settings");
                app.UI.Settings.Close();
                app.UI.CloseMenu();
                app.UI.TogglePeople();
                yield return new WaitForSecondsRealtime(0.6f);
                yield return Shot("people");
                app.UI.TogglePeople();
                yield return TourPanels();
                if (app.Hosting.IsRunning)
                {
                    // The Host screen while the server runs (log, share address, Join and Stop).
                    app.UI.ShowScreen(UIScreen.Host);
                    yield return new WaitForSecondsRealtime(0.6f);
                    yield return Shot("host-running");
                    app.UI.ShowScreen(UIScreen.Hud);
                }
                touring = false;
            }

            if (args.ScreenshotViews.Count > 0 && args.ScreenshotDirectory != null)
                yield return Views();

            if (args.DemoCamera)
                yield return DemoCamera();

            if (args.BenchmarkView > 0f)
                yield return BenchmarkView(args.BenchmarkView);
        }

        /// <summary>A string extra of the Android launch intent, or null (and always null off Android).</summary>
        static string LaunchExtra(string name)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                    return intent.Call<string>("getStringExtra", name);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Bootstrap] cannot read the launch intent: " + e.Message);
            }
#endif
            return null;
        }

        /// <summary>
        /// <c>--benchmark-view</c> (SPEC_ANDROID_REVIEW_FOLLOWUP AR6): once the world has arrived, holds the camera of the
        /// 10,000-object benchmark (<see cref="Tinyverse.World.SceneBenchmark"/>: at (0, 12, -90) looking at (0, 1, 10),
        /// 70 degree field of view) with the UI hidden, for <paramref name="seconds"/>, then gives the view back. The log
        /// says when it starts and ends, and what renders: graphics API, screen and camera pixels, quality level,
        /// render scale and MSAA.
        /// </summary>
        IEnumerator BenchmarkView(float seconds)
        {
            float waited = 0f;
            while ((app.Session == null || !app.Session.SnapshotComplete) && waited < 120f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            var session = app.Session;
            if (session == null) yield break;
            yield return new WaitForSecondsRealtime(3f);
            var cam = app.Camera;
            var orbit = session.Orbit;
            if (orbit != null) orbit.enabled = false;
            var ui = app.UI.RootElement;
            var display = ui.style.display;
            ui.style.display = UnityEngine.UIElements.DisplayStyle.None;
            float fov = cam.fieldOfView;
            cam.transform.SetPositionAndRotation(BenchmarkPosition, Quaternion.LookRotation(BenchmarkTarget - BenchmarkPosition));
            cam.fieldOfView = BenchmarkFieldOfView;
            var urp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "[Bootstrap] benchmark view on for {0:0.#} s: api {1}, screen {2}x{3}, camera {4}x{5}, quality {6}, render scale {7:0.##}, MSAA {8}, fov {9:0}, target fps {10}",
                seconds, SystemInfo.graphicsDeviceType, Screen.width, Screen.height, cam.pixelWidth, cam.pixelHeight,
                QualitySettings.names[QualitySettings.GetQualityLevel()], urp != null ? urp.renderScale : 1f,
                urp != null ? urp.msaaSampleCount : QualitySettings.antiAliasing, cam.fieldOfView, Application.targetFrameRate));
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until && app.Session == session)
            {
                // Hold the pose, in case anything else moved the camera.
                cam.transform.SetPositionAndRotation(BenchmarkPosition, Quaternion.LookRotation(BenchmarkTarget - BenchmarkPosition));
                yield return null;
            }
            cam.fieldOfView = fov;
            ui.style.display = display;
            if (orbit != null) orbit.enabled = true;
            Debug.Log("[Bootstrap] benchmark view off");
        }

        static readonly Vector3 BenchmarkPosition = new Vector3(0f, 12f, -90f);
        static readonly Vector3 BenchmarkTarget = new Vector3(0f, 1f, 10f);
        const float BenchmarkFieldOfView = 70f;

        /// <summary>
        /// <c>--demo-camera</c>: drives the view cube as a pointer would (SPEC 20) and takes a shot after each step:
        /// at rest, dragged, after clicking the W face and the corner between W, N and Top, zoomed in and out with the
        /// buttons, after clicking Top, after the home button, with the build panel open, and with the cube hidden by the setting.
        /// </summary>
        IEnumerator DemoCamera()
        {
            float waited = 0f;
            while ((app.Session == null || !app.Session.SnapshotComplete || app.Session.Orbit == null) && waited < 60f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            var session = app.Session;
            if (session == null) yield break;
            var cube = app.UI.ViewCube;
            var orbit = session.Orbit;
            yield return new WaitForSecondsRealtime(3f);

            void Log(string what) => Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "[DemoCamera] {0}: yaw {1:0.0}, pitch {2:0.0}, distance {3:0.00}", what, orbit.Yaw, orbit.Pitch, orbit.Distance));
            IEnumerator Settle(string label)
            {
                yield return new WaitForSecondsRealtime(2f);
                Log(label);
                if (args.ScreenshotDirectory != null) yield return Shot(label);
                yield return new WaitForSecondsRealtime(0.5f);
            }
            IEnumerator ClickFace(int face, Vector2 towards = default)
            {
                var c = cube.FaceCentre(face, out bool visible);
                if (!visible) Debug.LogWarning($"[DemoCamera] face {ViewCubeGeometry.Faces[face].Label} is not visible");
                c += towards;
                cube.PointerMoveTo(c);
                yield return null;
                cube.PointerDownAt(c);
                yield return null;
                cube.PointerUpAt(c);
            }

            yield return Settle("cube-rest");

            // A drag across the cube, as a touchpad would, over half a second.
            var from = new Vector2(30f, 46f);
            cube.PointerDownAt(from);
            for (int i = 1; i <= 30; i++)
            {
                cube.PointerMoveTo(from + new Vector2(2.5f * i, -0.4f * i));
                yield return null;
            }
            cube.PointerUpAt(from + new Vector2(75f, -12f));
            yield return Settle("cube-dragged");

            yield return ClickFace(4); // W
            yield return Settle("cube-face-w");

            // The top left corner of the W face: the corner between W, N and Top.
            yield return ClickFace(4, new Vector2(-20f, -19f));
            yield return Settle("cube-corner");

            cube.PressZoom(1);
            yield return new WaitForSecondsRealtime(1.0f);
            cube.ReleaseZoom();
            yield return Settle("zoom-in");

            cube.PressZoom(-1);
            yield return new WaitForSecondsRealtime(2.0f);
            cube.ReleaseZoom();
            yield return Settle("zoom-out");

            yield return ClickFace(0); // Top
            yield return Settle("cube-face-top");

            cube.ClickHome();
            yield return Settle("reset");

            session.SetBuildMode(true);
            yield return Settle("build-panel");
            session.SetBuildMode(false);

            var s = app.UI.Settings.Settings;
            s.HideViewCube = true;
            app.ApplySettings(s);
            yield return Settle("cube-hidden");
            s.HideViewCube = false;
            app.ApplySettings(s);
        }

        /// <summary>
        /// <c>--screenshot-views</c>: a shot from the spawn point, then the camera at each pose in turn without the
        /// UI, then back to normal.
        /// </summary>
        IEnumerator Views()
        {
            float waited = 0f;
            while ((app.Session == null || !app.Session.SnapshotComplete) && waited < 60f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            var session = app.Session;
            if (session == null) yield break;
            yield return new WaitForSecondsRealtime(3f);
            touring = true;
            // First what a visitor sees on arrival, then the poses.
            yield return Shot("spawn");
            var orbit = session.Orbit;
            if (orbit != null) orbit.enabled = false;
            var ui = app.UI.RootElement;
            var display = ui.style.display;
            ui.style.display = UnityEngine.UIElements.DisplayStyle.None;
            int n = 0;
            foreach (var v in args.ScreenshotViews)
            {
                if (app.Session != session) break;
                app.Camera.transform.SetPositionAndRotation(v.Position, Quaternion.Euler(v.Pitch, v.Yaw, 0f));
                // Software rendering is slow: give it a few frames to settle.
                yield return new WaitForSecondsRealtime(2.5f);
                yield return Shot(string.Format(CultureInfo.InvariantCulture, "view-{0:00}", ++n));
                yield return new WaitForSecondsRealtime(0.5f);
            }
            ui.style.display = display;
            if (orbit != null) orbit.enabled = true;
            touring = false;
        }

        /// <summary>
        /// The tour's other in-world panels: chat, Build (its tools, an object's Properties, its Script page, and
        /// Properties with a field focused above a keyboard-sized cover and a navigation column beside it, since a
        /// player has no on-screen keyboard), inventory and appearance. On a phone-sized screen each is a sheet.
        /// </summary>
        IEnumerator TourPanels()
        {
            var session = app.Session;
            if (session == null) yield break;
            app.UI.OpenChat();
            yield return new WaitForSecondsRealtime(0.6f);
            yield return Shot("chat");
            app.UI.Chat.CloseInput();

            session.SetBuildMode(true);
            yield return new WaitForSecondsRealtime(0.6f);
            yield return Shot("build");
            ulong? first = null;
            foreach (var o in session.Objects.All) { first = o.Id; break; }
            if (first.HasValue && session.Build != null)
            {
                session.Build.Select(first);
                yield return new WaitForSecondsRealtime(0.4f);
                app.UI.Build.ShowProperties();
                yield return new WaitForSecondsRealtime(0.6f);
                yield return Shot("build-properties");
                app.UI.Build.ShowScriptEditor();
                yield return new WaitForSecondsRealtime(0.6f);
                app.UI.RootElement.focusController?.focusedElement?.Blur();
                yield return new WaitForSecondsRealtime(0.3f);
                yield return Shot("build-script");
                app.UI.Build.ShowProperties();
                yield return new WaitForSecondsRealtime(0.4f);
                // A keyboard-sized cover, and Android's navigation column beside it (about 6% of the width).
                var cover = app.UI.KeyboardCoverProvider;
                var bar = app.UI.KeyboardRightInsetProvider;
                app.UI.KeyboardCoverProvider = () => Screen.height * 0.42f;
                app.UI.KeyboardRightInsetProvider = () => Screen.width * 0.058f;
                UnityEngine.UIElements.UQueryExtensions.Q<UnityEngine.UIElements.TextField>(app.UI.Build.Root, "inspectorTexture")?.Focus();
                yield return new WaitForSecondsRealtime(0.8f);
                yield return Shot("build-keyboard");
                app.UI.KeyboardCoverProvider = cover;
                app.UI.KeyboardRightInsetProvider = bar;
                app.UI.RootElement.focusController?.focusedElement?.Blur();
                session.Build.Select(null);
            }
            session.SetBuildMode(false);
            yield return new WaitForSecondsRealtime(0.3f);

            if (session.Inventory != null)
            {
                session.Inventory.Toggle();
                yield return new WaitForSecondsRealtime(0.6f);
                yield return Shot("inventory");
                session.Inventory.Toggle();
            }
            app.Appearance.Open();
            yield return new WaitForSecondsRealtime(0.8f);
            yield return Shot("appearance");
            app.Appearance.Panel.Cancel();
            yield return new WaitForSecondsRealtime(0.3f);
        }

        /// <summary>The token in <c>--token-file</c>, or null to use the stored one.</summary>
        string ReadToken()
        {
            if (string.IsNullOrEmpty(args.TokenFile)) return null;
            try { return File.ReadAllText(args.TokenFile).Trim(); }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Bootstrap] --token-file: " + e.Message);
                return null;
            }
        }

        void OnDemoShot(string label)
        {
            if (args.ScreenshotDirectory != null && app != null) StartCoroutine(Shot(label));
        }

        IEnumerator Shot(string label)
        {
            yield return new WaitForEndOfFrame();
            shotCount++;
            string file = Path.Combine(args.ScreenshotDirectory,
                string.Format(CultureInfo.InvariantCulture, "shot-{0:000}-{1}-{2}x{3}.png", shotCount, label, Screen.width, Screen.height));
            ScreenCapture.CaptureScreenshot(file);
            var s = app.Session;
            Debug.Log("[Bootstrap] screenshot " + file + (s == null ? "" :
                $" (avatars seen: {string.Join(", ", System.Linq.Enumerable.Select(s.RemoteAvatars.Values, r => r.DisplayName + " at " + r.transform.position.ToString("F1")))}; objects: {s.Objects.Count})"));
        }

        void Update()
        {
            app.Tick(Time.deltaTime);
            frameRate.Tick(Time.unscaledTime);

            float t = Time.realtimeSinceStartup;
            if (args.ScreenshotDirectory != null && t >= nextShot && !touring)
            {
                nextShot = t + args.ScreenshotEvery;
                StartCoroutine(Shot(Label()));
            }
            if (args.QuitAfter > 0f && t >= args.QuitAfter)
            {
                args.QuitAfter = 0f;
                Debug.Log("[Bootstrap] --quit-after reached");
                app.Quit();
            }
        }

        void LateUpdate() => app.LateTick();

        void OnApplicationPause(bool paused) => app?.Lifecycle.OnPause(paused, AppLifecycle.Now());

        void OnApplicationFocus(bool focused)
        {
            app?.Lifecycle.OnFocus(focused);
            frameRate?.OnFocus(focused);
        }

        string Label()
        {
            switch (app.State)
            {
                case AppState.InWorld:
                    return app.Session != null && app.Session.BuildMode ? "build" : "world";
                default:
                    return app.State.ToString().ToLowerInvariant();
            }
        }

        void OnQuitting()
        {
            Application.quitting -= OnQuitting;
            DemoScript.ShotWanted -= OnDemoShot;
            app?.Shutdown();
        }

        void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            Application.deepLinkActivated -= OnDeepLink;
#endif
            Application.quitting -= OnQuitting;
            DemoScript.ShotWanted -= OnDemoShot;
            app?.Dispose();
            app = null;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        void OnDeepLink(string address) => app?.OpenJoinLink(address);
#endif
    }
}
