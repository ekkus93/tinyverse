using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.Building;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;
using P = Tinyverse.Proto;
using UIBuildTool = Tinyverse.UI.BuildTool;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The current client against servers built at earlier revisions (SPEC_FOLLOWUP_FINDINGS K10, task V2). Opt-in:
    /// every test is ignored unless <c>TV_COMPAT_SERVER</c> names one or more old <c>tinyverse-server</c> binaries
    /// (separated by ':'); <c>scripts/compat.sh</c> builds them at pinned revisions (before U1's guarded delete, and
    /// before object origin) and runs this fixture. On such a server, history deletion sends <c>ObjectDeleteGuarded</c>,
    /// which the old server does not know: it answers BAD_REQUEST, nothing is deleted, the client says the server is too
    /// old, and it never falls back to an ordinary <c>ObjectDelete</c>. Every frame the client sends is recorded at the
    /// transport to show that. "Nothing happened" is shown after an <c>Observe</c> round trip on each connection, which
    /// the server handles in order after the earlier requests (a Ping is no barrier), not after a fixed wait.
    /// </summary>
    public sealed class CompatibilityLiveTests
    {
        const string EnvVar = "TV_COMPAT_SERVER";

        /// <summary>The old server binaries named by the environment, or one placeholder that makes the tests ignore.</summary>
        static IEnumerable<string> OldServers()
        {
            var paths = (Environment.GetEnvironmentVariable(EnvVar) ?? "").Split(new[] { ':' }, StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length == 0) return new[] { "unset" };
            return paths;
        }

        OldServer server;
        RecordingSession h;
        Observer owner;

        IEnumerator Start(string binary)
        {
            if (binary == "unset") Assert.Ignore($"opt-in: set {EnvVar} to old tinyverse-server binaries (scripts/compat.sh does)");
            Assert.IsTrue(File.Exists(binary), binary + " does not exist");
            server = new OldServer(binary);
            yield return server.Start();
            owner = new Observer();
            yield return owner.Join(server.Url, "Owner", server.OwnerToken);
            h = new RecordingSession();
            yield return h.Join(server.Url, "Mason");
            h.Session.SetBuildMode(true);
            yield return Wait.Seconds(0.5f); // let the camera settle behind the avatar (not a server barrier)
        }

        [TearDown]
        public void TearDown()
        {
            owner?.Dispose();
            h?.Dispose();
            server?.Dispose();
            owner = null;
            h = null;
            server = null;
        }

        BuildController Build => h.Session.Build;

        int Sent(Kind kind) => h.Sent.Count(k => k == kind);

        bool Toasted(string text) => h.UI.Toasts.Messages.Any(m => m.Contains(text));

        ulong GroupOf(ulong id) => h.Session.Objects.TryGet(id, out var d) ? d.LinkGroup : ulong.MaxValue;

        /// <summary>Mason places a box where the pointer meets the ground at this point.</summary>
        IEnumerator Place(Vector3 at, int expectedCount)
        {
            h.UI.Build.ChooseTool(UIBuildTool.Place);
            Build.CurrentShape = PrimShape.Box;
            h.BuildInput.HasPointer = true;
            h.BuildInput.Pointer = h.Camera.WorldToScreenPoint(at);
            yield return null;
            yield return null;
            yield return null;
            h.BuildInput.Press();
            yield return null;
            h.BuildInput.Release();
            yield return Wait.For(() => owner.Objects.Count == expectedCount, 5f, "the box on the server");
            h.UI.Build.ChooseTool(UIBuildTool.Select);
            h.BuildInput.HasPointer = false;
            yield return null;
        }

        /// <summary>
        /// Answers once the server has handled everything sent on this connection before it: Observe goes through the
        /// world task in order with the connection's other commands, and a message the server cannot decode is
        /// answered on the same outbound queue before the Observe is read. The await resumes on the main thread after
        /// the continuations the earlier replies queued there.
        /// </summary>
        static async Task ObserveRoundTrip(TinyverseConnection conn)
        {
            while (true)
            {
                try
                {
                    await conn.RequestAsync(new P.ClientMessage { Observe = new P.Observe { Radius = 0.01f } });
                    return;
                }
                catch (TinyverseServerException e) when (e.Code == P.ErrorCode.RateLimited)
                {
                    await Task.Delay(100);
                }
            }
        }

        /// <summary>A round trip on Mason's connection, then on the owner's (the world is one task for both).</summary>
        IEnumerator Settled()
        {
            yield return Wait.Task(ObserveRoundTrip(h.Session.Connection), 10f, "the round trip on Mason's connection");
            yield return Wait.Task(ObserveRoundTrip(owner.Conn), 10f, "the round trip on the owner's connection");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator UndoOfACreateIsRefusedByTheOldServerAndNothingIsDeletedOrSentAsObjectDelete(
            [ValueSource(nameof(OldServers))] string binary)
        {
            yield return Start(binary);
            yield return Place(new Vector3(0, 0, 4), 1);
            ulong mine = owner.Objects.Keys.Single();
            yield return Wait.For(() => Build.CanUndo, 5f, "the create in the history");

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                Build.Undo();
                yield return Settled();
                Assert.AreEqual(attempt, Sent(Kind.ObjectDeleteGuarded), "the undo asked for a guarded delete");
                Assert.AreEqual(0, Sent(Kind.ObjectDelete), "never an ordinary delete");
                Assert.IsTrue(owner.Objects.ContainsKey(mine), "nothing was deleted on the server");
                Assert.IsTrue(h.Session.Objects.Contains(mine), "nor in Mason's view");
                Assert.IsTrue(Toasted("This server is too old to undo or redo"), "the refusal is shown: " + string.Join("; ", h.UI.Toasts.Messages));
                Assert.IsTrue(Build.CanUndo, "the step is back");
                Assert.IsFalse(Build.CanRedo, "no redo entry claims the deletion");
                Assert.IsFalse(h.Ended, "the session goes on");
            }
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator RedoOfAGroupDeleteIsRefusedByTheOldServerAndNothingIsDeletedOrSentAsObjectDelete(
            [ValueSource(nameof(OldServers))] string binary)
        {
            yield return Start(binary);
            yield return Place(new Vector3(-2, 0, 4), 1);
            yield return Place(new Vector3(2, 0, 4), 2);
            var ids = owner.Objects.Keys.ToList();
            Build.Select(ids[0]);
            Build.TogglePick(ids[1]);
            Build.LinkSelection();
            yield return Wait.For(() => GroupOf(ids[0]) != 0 && GroupOf(ids[0]) == GroupOf(ids[1]), 5f, "the group");

            // The Delete key sends an ordinary delete (that is what the user asked for); undo recreates and relinks.
            Build.DeleteSelection();
            yield return Wait.For(() => owner.Objects.Count == 0, 5f, "the group deleted");
            int ordinary = Sent(Kind.ObjectDelete);
            Assert.AreEqual(1, ordinary, "the Delete key sent one ordinary delete for the group");
            Build.Undo();
            yield return Wait.For(() => owner.Objects.Count == 2, 5f, "the group recreated");
            var restored = owner.Objects.Keys.ToList();
            yield return Wait.For(() => GroupOf(restored[0]) != 0 && GroupOf(restored[0]) == GroupOf(restored[1]), 5f, "the relink");
            yield return Wait.For(() => Build.CanRedo, 5f, "the delete in the redo history");

            Build.Redo();
            yield return Settled();
            Assert.AreEqual(1, Sent(Kind.ObjectDeleteGuarded), "the redo asked for a guarded delete");
            Assert.AreEqual(ordinary, Sent(Kind.ObjectDelete), "no ordinary delete after the refusal");
            Assert.AreEqual(2, owner.Objects.Count, "nothing was deleted on the server");
            Assert.IsTrue(restored.All(id => h.Session.Objects.Contains(id)), "nor in Mason's view");
            Assert.IsTrue(Toasted("This server is too old to undo or redo"), "the refusal is shown: " + string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(Build.CanRedo, "the step is back for redo");
            Assert.IsFalse(h.Ended, "the session goes on");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AnOrdinarySessionWorks([ValueSource(nameof(OldServers))] string binary)
        {
            yield return Start(binary);
            ulong masonAvatar = h.Session.Connection.Welcome.AvatarId;
            bool left = false;
            owner.Conn.AvatarLeft += (m, _) => { if (m.AvatarId == masonAvatar) left = true; };

            yield return Place(new Vector3(1, 0, 4), 1);
            ulong box = owner.Objects.Keys.Single();
            yield return Wait.For(() => h.Session.Objects.Contains(box), 5f, "the box in Mason's view");
            Assert.AreEqual(1, Sent(Kind.ObjectCreate));

            // An ordinary Delete works as before.
            Build.Select(box);
            Build.DeleteSelection();
            yield return Wait.For(() => owner.Objects.Count == 0 && !h.Session.Objects.Contains(box), 5f, "the deletion");

            h.Leave();
            yield return Wait.For(() => left, 10f, "the owner sees Mason leave");
        }

        /// <summary>A tinyverse-server binary from an earlier revision, in a fresh world.</summary>
        sealed class OldServer : IDisposable
        {
            readonly string binary;
            readonly string worldDir;
            Child process;

            public string Url { get; private set; }
            public string OwnerToken => File.ReadAllText(Path.Combine(worldDir, "owner.token")).Trim();

            public OldServer(string binary)
            {
                this.binary = binary;
                worldDir = Path.Combine(Path.GetTempPath(), "tv-compat-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                using (var c = new Child(binary, new[] { "init", worldDir, "--name", "Compat World" }, "init"))
                {
                    Assert.IsTrue(c.WaitForExit(20000), "init finished");
                    Assert.AreEqual(0, c.ExitCode, c.Output);
                }
            }

            public IEnumerator Start()
            {
                process = new Child(binary, new[] { "run", worldDir, "--port", "0", "--bind", "127.0.0.1" }, "old server");
                var re = new Regex(@"listening on (wss?://[^\s]+)");
                float deadline = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    var m = process.Lines.Select(l => re.Match(l)).FirstOrDefault(x => x.Success);
                    if (m != null)
                    {
                        Url = m.Groups[1].Value;
                        yield break;
                    }
                    if (process.HasExited) Assert.Fail("the old server exited: " + process.Output);
                    yield return null;
                }
                Assert.Fail("the old server did not print its listening line: " + process.Output);
            }

            public void Dispose()
            {
                int pid = process?.Pid ?? 0;
                process?.Dispose();
                try { if (Directory.Exists(worldDir)) Directory.Delete(worldDir, true); } catch (Exception) { }
                if (pid != 0)
                {
                    bool alive;
                    try { alive = !System.Diagnostics.Process.GetProcessById(pid).HasExited; }
                    catch (ArgumentException) { alive = false; }
                    Assert.IsFalse(alive, $"old server {pid} is still running");
                }
            }
        }

        /// <summary>The real transport, recording the body of every frame the client sends.</summary>
        sealed class RecordingTransport : IWebSocketTransport
        {
            readonly IWebSocketTransport inner = new ClientWebSocketTransport();
            readonly ConcurrentQueue<Kind> sent;

            public RecordingTransport(ConcurrentQueue<Kind> sent) { this.sent = sent; }

            public Task ConnectAsync(Uri uri, CancellationToken cancellationToken) => inner.ConnectAsync(uri, cancellationToken);

            public Task SendBinaryAsync(byte[] data, CancellationToken cancellationToken)
            {
                sent.Enqueue(P.ClientMessage.Parser.ParseFrom(data).BodyCase);
                return inner.SendBinaryAsync(data, cancellationToken);
            }

            public Task<WebSocketFrame> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);
            public Task CloseAsync(string reason, CancellationToken cancellationToken) => inner.CloseAsync(reason, cancellationToken);
            public void Abort() => inner.Abort();
            public void Dispose() => inner.Dispose();
        }

        /// <summary>Like <see cref="SessionHarness"/>, with the connection's frames recorded at the transport.</summary>
        sealed class RecordingSession : IDisposable
        {
            public UIRoot UI;
            public Camera Camera;
            public WorldSession Session;
            public readonly ScriptedAvatarInput Input = new ScriptedAvatarInput();
            public readonly ScriptedBuildInput BuildInput = new ScriptedBuildInput { HasPointer = false };
            public readonly ScriptedTouchInput TouchInput = new ScriptedTouchInput { HasPointer = false };
            readonly ConcurrentQueue<Kind> sent = new ConcurrentQueue<Kind>();
            GameObject camGo;
            public bool Ended;

            public List<Kind> Sent => sent.ToList();

            public IEnumerator Join(string url, string name)
            {
                UI = UIRoot.Create();
                UI.HotkeysEnabled = false;
                camGo = new GameObject("Test Camera") { tag = "MainCamera" };
                Camera = camGo.AddComponent<Camera>();
                var driver = camGo.AddComponent<Driver>();
                var conn = new TinyverseConnection(new ConnectionSettings
                {
                    TransportFactory = () => new RecordingTransport(sent),
                    ReconnectBaseDelay = TimeSpan.FromMilliseconds(500), ReconnectMaxDelay = TimeSpan.FromSeconds(2), MaxReconnectAttempts = 20,
                });
                var task = conn.ConnectAsync(new ConnectOptions { Url = url, DisplayName = name });
                yield return Wait.Task(task, 15f, "Welcome");
                Session = new WorldSession(conn, UI, Camera, new SessionOptions { Input = Input, BuildInput = BuildInput, TouchInput = TouchInput });
                Session.Ended += (r, k) => Ended = true;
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
}
