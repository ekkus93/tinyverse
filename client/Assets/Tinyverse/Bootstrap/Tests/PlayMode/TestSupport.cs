using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.Building;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using Debug = UnityEngine.Debug;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Paths to the Rust binaries built by <c>cargo build --workspace</c>.</summary>
    static class Binaries
    {
        public static string RepoRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));

        public static string Find(string name)
        {
            foreach (var profile in new[] { "debug", "release" })
            {
                string p = Path.Combine(RepoRoot, "server", "target", profile, name);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public static string Server => Find("tinyverse-server");
        public static string Cli => Find("tv-cli");

        /// <summary>Skips the test with a clear message when the binaries have not been built.</summary>
        public static void Require()
        {
            if (Server == null || Cli == null)
                Assert.Ignore("tinyverse-server or tv-cli is not built: run `cargo build --workspace` in server/ to run the real-server tests.");
        }

        public static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
    }

    /// <summary>A child process whose output lines are collected.</summary>
    sealed class Child : IDisposable
    {
        readonly Process process;
        readonly List<string> lines = new List<string>();
        readonly object gate = new object();
        // Set when stdout and stderr reach their end (.NET then sends one last null line on each).
        readonly System.Threading.ManualResetEvent outputDone = new System.Threading.ManualResetEvent(false);
        readonly System.Threading.ManualResetEvent errorDone = new System.Threading.ManualResetEvent(false);

        public Child(string file, IEnumerable<string> args, string label, bool stdin = false)
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin,
                CreateNoWindow = true,
            };
            psi.Arguments = string.Join(" ", args.Select(Quote));
            Label = label;
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (e.Data == null) outputDone.Set(); else Add(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data == null) errorDone.Set(); else Add(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        public string Label { get; }
        public int Pid => process.Id;
        public bool HasExited => process.HasExited;
        public int ExitCode => process.ExitCode;

        static string Quote(string a) => a.Length > 0 && a.IndexOfAny(new[] { ' ', '"', '\'', '#' }) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

        void Add(string line)
        {
            if (line == null) return;
            lock (gate) lines.Add(line);
        }

        public List<string> Lines
        {
            get { lock (gate) return new List<string>(lines); }
        }

        public string Output => string.Join("\n", Lines);

        public void WriteLine(string line)
        {
            process.StandardInput.WriteLine(line);
            process.StandardInput.Flush();
        }

        /// <summary>
        /// Waits up to <paramref name="ms"/> for the process to exit and for all of its output to be read. A process
        /// can exit before its last lines reach <see cref="Lines"/>: on a busy machine they used to arrive after the
        /// caller had looked.
        /// </summary>
        public bool WaitForExit(int ms)
        {
            var watch = Stopwatch.StartNew();
            if (!process.WaitForExit(ms)) return false;
            int Left() => Math.Max(0, ms - (int)watch.ElapsedMilliseconds);
            return outputDone.WaitOne(Left()) && errorDone.WaitOne(Left());
        }

        /// <summary>SIGTERM, then SIGKILL after <paramref name="ms"/>.</summary>
        public void Terminate(int ms = 10000)
        {
            if (process.HasExited) return;
            try
            {
                using (var kill = Process.Start(new ProcessStartInfo("kill", "-TERM " + process.Id) { UseShellExecute = false }))
                    kill?.WaitForExit(2000);
            }
            catch (Exception) { /* fall through to Kill */ }
            if (!process.WaitForExit(ms))
            {
                try { process.Kill(); } catch (Exception) { }
                process.WaitForExit(2000);
            }
        }

        public void Dispose()
        {
            Terminate(3000);
            process.Dispose();
            // outputDone and errorDone are not disposed: a stream may still end after this and set them.
        }
    }

    /// <summary>A real tinyverse-server in a temporary world, plus tv-cli participants. Leaves nothing running.</summary>
    sealed class ServerFixture : IDisposable
    {
        readonly List<Child> clis = new List<Child>();
        Child server;

        public string WorldDir { get; }
        public string Url { get; private set; }
        public int Port { get; private set; }
        public string OwnerToken => File.ReadAllText(Path.Combine(WorldDir, "owner.token")).Trim();
        public Child Process => server;

        public ServerFixture(string worldName = "Test World", string password = null, bool tls = false, string template = null)
        {
            Binaries.Require();
            WorldDir = Path.Combine(Path.GetTempPath(), "tv-it-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var args = new List<string> { "init", WorldDir, "--name", worldName };
            if (password != null) { args.Add("--password"); args.Add(password); }
            if (template != null) { args.Add("--template"); args.Add(template); }
            Tool(args.ToArray());
            if (tls) NewCertificate();
        }

        /// <summary>Runs a short tinyverse-server command and returns its output.</summary>
        public string Tool(params string[] args)
        {
            using (var c = new Child(Binaries.Server, args, args[0]))
            {
                Assert.IsTrue(c.WaitForExit(20000), args[0] + " finished");
                Assert.AreEqual(0, c.ExitCode, c.Output);
                return c.Output;
            }
        }

        /// <summary>Writes a new self-signed certificate (replacing any); a running server keeps the old one until restarted.</summary>
        public void NewCertificate() => Tool("tls", "self-signed", WorldDir, "--force");

        /// <summary>The SHA-256 pin of the world's certificate, from <c>tinyverse-server tls fingerprint</c>.</summary>
        public string Pin()
        {
            var output = Tool("tls", "fingerprint", WorldDir);
            var m = Regex.Match(output, @"tls certificate sha256=([0-9a-f]{64})");
            Assert.IsTrue(m.Success, "no pin printed: " + output);
            return m.Groups[1].Value;
        }

        /// <summary>The server's URL with the certificate pinned.</summary>
        public string PinnedUrl => Url + "#sha256=" + Pin();

        /// <summary>Starts <c>run</c> (port 0 = any) and waits for its "listening on" line.</summary>
        public IEnumerator Start(int port = 0, bool internet = false)
        {
            var runArgs = new List<string> { "run", WorldDir, "--port", port.ToString(), "--bind", "127.0.0.1" };
            if (internet) runArgs.Add("--internet");
            server = new Child(Binaries.Server, runArgs, "server");
            pids.Add(server.Pid);
            var re = new Regex(@"listening on (wss?://[^\s]+)");
            float deadline = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < deadline)
            {
                var m = server.Lines.Select(l => re.Match(l)).FirstOrDefault(x => x.Success);
                if (m != null)
                {
                    Url = m.Groups[1].Value;
                    Port = new Uri(Url).Port;
                    yield break;
                }
                if (server.HasExited) Assert.Fail("the server exited: " + server.Output);
                yield return null;
            }
            Assert.Fail("the server did not print its listening line: " + server.Output);
        }

        /// <summary>SIGTERM and wait: the server flushes the world and exits.</summary>
        public void Stop()
        {
            server?.Terminate();
        }

        /// <summary>Starts a long-running tv-cli command (bot, connect).</summary>
        public Child Cli(string name, params string[] args)
        {
            var all = new List<string> { "--url", Url, "--name", name };
            all.AddRange(args);
            var c = new Child(Binaries.Cli, all, "tv-cli " + string.Join(" ", args), stdin: true);
            clis.Add(c);
            pids.Add(c.Pid);
            return c;
        }

        /// <summary>Runs a short tv-cli command to completion off the main thread.</summary>
        public Task<(int code, string output)> CliRun(params string[] args)
        {
            var all = new List<string> { "--url", Url };
            all.AddRange(args);
            return Task.Run(() =>
            {
                using (var c = new Child(Binaries.Cli, all, "tv-cli"))
                {
                    if (!c.WaitForExit(20000)) return (-1, "timed out: " + c.Output);
                    return (c.ExitCode, c.Output);
                }
            });
        }

        public static ulong ParseObjectId(string output)
        {
            var m = Regex.Match(output, @"object (\d+)");
            Assert.IsTrue(m.Success, "no object id in: " + output);
            return ulong.Parse(m.Groups[1].Value);
        }

        readonly List<int> pids = new List<int>();

        /// <summary>After Dispose: fails if any server or tv-cli process this fixture started is still alive.</summary>
        public void AssertNothingLeft()
        {
            foreach (int pid in pids)
            {
                bool alive;
                try { alive = !System.Diagnostics.Process.GetProcessById(pid).HasExited; }
                catch (ArgumentException) { alive = false; }
                Assert.IsFalse(alive, $"process {pid} is still running");
            }
        }

        public void Dispose()
        {
            foreach (var c in clis)
            {
                try { c.Dispose(); } catch (Exception e) { Debug.LogException(e); }
            }
            clis.Clear();
            server?.Dispose();
            try { if (Directory.Exists(WorldDir)) Directory.Delete(WorldDir, true); } catch (Exception) { }
        }
    }

    /// <summary>Ticks a session (Update) and reports (LateUpdate) as the Bootstrap does.</summary>
    [DefaultExecutionOrder(-100)]
    sealed class Driver : MonoBehaviour
    {
        public Action<float> OnUpdate;
        public Action OnLateUpdate;
        void Update() => OnUpdate?.Invoke(Time.deltaTime);
        void LateUpdate() => OnLateUpdate?.Invoke();
    }

    static class Wait
    {
        public static IEnumerator For(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
        }

        public static IEnumerator Seconds(float s)
        {
            float end = Time.realtimeSinceStartup + s;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        public static IEnumerator Task(Task t, float seconds, string what)
        {
            yield return For(() => t.IsCompleted, seconds, what);
            if (t.IsFaulted) throw t.Exception.InnerException ?? t.Exception;
        }
    }

    /// <summary>A real WorldSession with its own UI and camera, driven like the app drives it.</summary>
    sealed class SessionHarness : IDisposable
    {
        public UIRoot UI;
        public Camera Camera;
        public WorldSession Session;
        public readonly ScriptedAvatarInput Input = new ScriptedAvatarInput();
        public readonly ScriptedBuildInput BuildInput = new ScriptedBuildInput { HasPointer = false };
        public readonly Tinyverse.World.ScriptedTouchInput TouchInput = new Tinyverse.World.ScriptedTouchInput { HasPointer = false };
        GameObject camGo;
        Driver driver;
        public string EndReason;
        public bool Kicked;
        public bool Ended;

        public IEnumerator Join(string url, string name, string token = "")
        {
            if (UI == null)
            {
                UI = UIRoot.Create();
                UI.HotkeysEnabled = false;
                camGo = new GameObject("Test Camera") { tag = "MainCamera" };
                Camera = camGo.AddComponent<Camera>();
                driver = camGo.AddComponent<Driver>();
            }
            var conn = new TinyverseConnection(new ConnectionSettings { ReconnectBaseDelay = TimeSpan.FromMilliseconds(500), ReconnectMaxDelay = TimeSpan.FromSeconds(2), MaxReconnectAttempts = 20 });
            var task = conn.ConnectAsync(new ConnectOptions { Url = url, DisplayName = name, Token = token ?? "" });
            yield return Wait.Task(task, 15f, "Welcome");
            Ended = false;
            Session = new WorldSession(conn, UI, Camera, new SessionOptions { Input = Input, BuildInput = BuildInput, TouchInput = TouchInput });
            Session.Ended += (r, k) => { Ended = true; EndReason = r; Kicked = k; };
            UI.ShowScreen(UIScreen.Hud);
            driver.OnUpdate = dt => Session?.Tick(dt);
            driver.OnLateUpdate = () => Session?.LateTick();
            yield return Wait.For(() => Session.SnapshotComplete, 15f, "the snapshot");
        }

        public void Leave()
        {
            Session?.Dispose();
            Session = null;
        }

        public void Dispose()
        {
            Leave();
            if (UI != null) UnityEngine.Object.Destroy(UI.gameObject);
            if (camGo != null) UnityEngine.Object.Destroy(camGo);
        }
    }
}
