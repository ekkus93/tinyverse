using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Start-up options, for automation and for people. Unknown arguments (Unity's own, such as
    /// <c>-logFile</c> or <c>-screen-width</c>) are ignored.
    /// <code>
    /// --connect &lt;address&gt; [--name &lt;n&gt;] [--password &lt;pw&gt;]   connect at start-up
    /// --host &lt;world-dir&gt; [--port &lt;p&gt;]                     host that world and join it
    /// --template &lt;name&gt;                                   with --host: the template a new world starts from
    /// --screenshot-dir &lt;dir&gt; [--screenshot-every &lt;s&gt;]     write PNG screenshots
    /// --screenshot-tour                                     also capture each screen and panel once
    /// --screenshot-views "x,y,z,yaw,pitch;..."              once in the world, a shot from each camera pose (no UI)
    /// --quit-after &lt;seconds&gt;                               quit after that long
    /// --demo-walk                                           walk a small figure in the world
    /// --demo-swim                                           from the shore: swim, fly low over the water, hover, land
    /// --demo-build                                          place a row of prims and show the build tools
    /// --demo-script                                         (house template) open the front door, then show and break its script
    /// --demo-sit                                            walk to the nearest seat, sit on it, stand up again
    /// --demo-pond                                           (house template) swim in the pond, stand on a stepping stone, show its Water flag
    /// --demo-inventory                                      open the inventory panel once the list has arrived, with a shot (wear some items first)
    /// --demo-camera                                         drive the view cube (drag, face clicks, zoom, reset, build panel, hidden) with a shot after each
    /// --token-file &lt;file&gt;                                with --connect: join with the token in that file (an owner.token)
    /// --fresh-profile &lt;dir&gt;                                use this instead of persistentDataPath
    /// --input-mode desktop|touch                            fix the input mode (touch shows the phone controls)
    /// --ui-dpi &lt;n&gt;                                         scale the UI by density as a phone of that dpi (160 = 1 point per dp)
    /// --ui-safe-area "l,t,r,b"                              pretend the safe area leaves these pixel margins
    /// --benchmark-view &lt;seconds&gt;                           once in the world, hold the 10,000-object benchmark's camera
    /// </code>
    /// A phone reads no command line. A development build on a phone reads only <c>--benchmark-view</c>, from the
    /// launch intent's <c>tinyverse</c> extra (<see cref="ForPhoneDevelopment"/>).
    /// </summary>
    public sealed class CommandLine
    {
        public string ConnectAddress;
        public string Name;
        public string Password;
        public string HostWorldDirectory;
        public int? Port;
        public string Template;
        public string ScreenshotDirectory;
        public float ScreenshotEvery;
        public bool ScreenshotTour;
        /// <summary>Camera poses for <c>--screenshot-views</c>: position, then yaw and pitch in degrees.</summary>
        public readonly List<(Vector3 Position, float Yaw, float Pitch)> ScreenshotViews = new List<(Vector3, float, float)>();
        public float QuitAfter;
        public bool DemoWalk;
        public bool DemoSwim;
        public bool DemoBuild;
        public bool DemoScript;
        public bool DemoSit;
        public bool DemoPond;
        public bool DemoInventory;
        public bool DemoCamera;
        public string TokenFile;
        public string ProfileDirectory;
        public Tinyverse.UI.UIInputMode? InputMode;
        public float UiDpi;
        public Vector4? UiSafeArea;
        /// <summary>
        /// <c>--benchmark-view</c>: seconds to hold the camera of the 10,000-object benchmark (SPEC_ANDROID_REVIEW_FOLLOWUP
        /// AR6) once in the world, with the UI hidden, for measuring frame rates on a phone. 0 is off.
        /// </summary>
        public float BenchmarkView;

        /// <summary>Problems with the arguments, as sentences; the rest are still applied.</summary>
        public readonly List<string> Errors = new List<string>();

        public static CommandLine FromEnvironment() => Parse(Environment.GetCommandLineArgs(), skipFirst: true);

        public static CommandLine Parse(IReadOnlyList<string> args, bool skipFirst = false)
        {
            var c = new CommandLine();
            if (args == null) return c;
            for (int i = skipFirst ? 1 : 0; i < args.Count; i++)
            {
                string a = args[i] ?? "";
                string value = null;
                int eq = a.IndexOf('=');
                if (a.StartsWith("--", StringComparison.Ordinal) && eq > 2)
                {
                    value = a.Substring(eq + 1);
                    a = a.Substring(0, eq);
                }

                string Next()
                {
                    if (value != null) return value;
                    if (i + 1 < args.Count && !(args[i + 1] ?? "").StartsWith("--", StringComparison.Ordinal)) return args[++i];
                    c.Errors.Add($"{a} needs a value.");
                    return null;
                }

                switch (a)
                {
                    case "--connect": c.ConnectAddress = Next(); break;
                    case "--name": c.Name = Next(); break;
                    case "--password": c.Password = Next(); break;
                    case "--host": c.HostWorldDirectory = Next(); break;
                    case "--template": c.Template = Next(); break;
                    case "--port":
                        {
                            string v = Next();
                            if (v == null) break;
                            if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p >= 1 && p <= 65535) c.Port = p;
                            else c.Errors.Add($"--port: \"{v}\" is not a port number (1 to 65535).");
                            break;
                        }
                    case "--screenshot-dir": c.ScreenshotDirectory = Next(); break;
                    case "--screenshot-every": c.ScreenshotEvery = Seconds(a, Next(), c); break;
                    case "--screenshot-tour": c.ScreenshotTour = true; break;
                    case "--screenshot-views": Views(Next(), c); break;
                    case "--quit-after": c.QuitAfter = Seconds(a, Next(), c); break;
                    case "--demo-walk": c.DemoWalk = true; break;
                    case "--demo-swim": c.DemoSwim = true; break;
                    case "--demo-build": c.DemoBuild = true; break;
                    case "--demo-script": c.DemoScript = true; break;
                    case "--demo-sit": c.DemoSit = true; break;
                    case "--demo-pond": c.DemoPond = true; break;
                    case "--demo-inventory": c.DemoInventory = true; break;
                    case "--demo-camera": c.DemoCamera = true; break;
                    case "--token-file": c.TokenFile = Next(); break;
                    case "--fresh-profile": c.ProfileDirectory = Next(); break;
                    case "--input-mode":
                        {
                            string v = Next();
                            if (v == null) break;
                            if (v == "desktop") c.InputMode = Tinyverse.UI.UIInputMode.Desktop;
                            else if (v == "touch" || v == "touchscreen") c.InputMode = Tinyverse.UI.UIInputMode.Touchscreen;
                            else c.Errors.Add($"--input-mode: \"{v}\" is not desktop or touch.");
                            break;
                        }
                    case "--ui-dpi": c.UiDpi = Dpi(a, Next(), c); break;
                    case "--ui-safe-area": SafeArea(Next(), c); break;
                    case "--benchmark-view": c.BenchmarkView = Seconds(a, Next(), c); break;
                }
            }
            if (c.ConnectAddress != null && c.HostWorldDirectory != null)
                c.Errors.Add("--connect and --host cannot be used together; hosting wins.");
            return c;
        }

        /// <summary>
        /// The options a development build on a phone takes from its launch intent's <c>tinyverse</c> extra (words
        /// separated by spaces): only <c>--benchmark-view</c>. Everything else is ignored, so an intent cannot point the
        /// app at a world or a file.
        /// </summary>
        public static CommandLine ForPhoneDevelopment(string extra)
        {
            var all = Parse(string.IsNullOrWhiteSpace(extra)
                ? Array.Empty<string>()
                : extra.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            var c = new CommandLine { BenchmarkView = all.BenchmarkView };
            foreach (var e in all.Errors)
                if (e.StartsWith("--benchmark-view", StringComparison.Ordinal)) c.Errors.Add(e);
            return c;
        }

        static void Views(string v, CommandLine c)
        {
            if (v == null) return;
            foreach (string part in v.Split(';'))
            {
                if (part.Trim().Length == 0) continue;
                string[] n = part.Split(',');
                var f = new float[5];
                bool ok = n.Length == 5;
                for (int i = 0; ok && i < 5; i++)
                    ok = float.TryParse(n[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f[i]) && !float.IsNaN(f[i]) && !float.IsInfinity(f[i]);
                if (ok) c.ScreenshotViews.Add((new Vector3(f[0], f[1], f[2]), f[3], f[4]));
                else c.Errors.Add($"--screenshot-views: \"{part.Trim()}\" is not x,y,z,yaw,pitch.");
            }
        }

        static float Dpi(string option, string v, CommandLine c)
        {
            if (v == null) return 0f;
            if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d >= 40f && d <= 1000f) return d;
            c.Errors.Add($"{option}: \"{v}\" is not a dpi between 40 and 1000.");
            return 0f;
        }

        static void SafeArea(string v, CommandLine c)
        {
            if (v == null) return;
            string[] n = v.Split(',');
            var f = new float[4];
            bool ok = n.Length == 4;
            for (int i = 0; ok && i < 4; i++)
                ok = float.TryParse(n[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f[i]) && f[i] >= 0f && !float.IsInfinity(f[i]);
            if (ok) c.UiSafeArea = new Vector4(f[0], f[1], f[2], f[3]);
            else c.Errors.Add($"--ui-safe-area: \"{v}\" is not left,top,right,bottom in pixels.");
        }

        static float Seconds(string option, string v, CommandLine c)
        {
            if (v == null) return 0f;
            if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float s) && s > 0f && !float.IsInfinity(s)) return s;
            c.Errors.Add($"{option}: \"{v}\" is not a positive number of seconds.");
            return 0f;
        }
    }
}
