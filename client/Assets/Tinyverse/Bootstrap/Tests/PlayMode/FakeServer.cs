using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// An in-process server for session tests that need exact control over replies: it answers Hello with
    /// <see cref="Welcome"/> and a one-chunk snapshot of <see cref="Objects"/>, records everything else, and
    /// sends whatever the test pushes. Each connection attempt gets a new link.
    /// </summary>
    sealed class FakeServer
    {
        readonly object gate = new object();
        readonly List<P.ClientMessage> received = new List<P.ClientMessage>();
        readonly List<FakeLink> links = new List<FakeLink>();

        public Func<P.Welcome> Welcome = DefaultWelcome;
        public readonly List<P.ObjectInfo> Objects = new List<P.ObjectInfo>();

        public static P.Welcome DefaultWelcome() => new P.Welcome
        {
            ProtocolVersion = 1,
            UserId = "owner-1",
            AvatarId = 7,
            Role = P.Role.Owner,
            SessionToken = "token",
            TickRateHz = 15,
            ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ServerVersion = "fake",
            World = new P.WorldInfo
            {
                Name = "Fake",
                ScriptsEnabled = true,
                SpawnPoint = new P.Vec3(),
                BoundsMin = new P.Vec3 { X = -100, Y = -10, Z = -100 },
                BoundsMax = new P.Vec3 { X = 100, Y = 100, Z = 100 },
            },
            Limits = new P.Limits { TouchRadius = 10f, MaxTextChars = 80, MaxScriptBytes = 4096, MinScale = 0.01f, MaxScale = 64f },
        };

        public static P.ObjectInfo Object(ulong id, string name, Vector3 at, bool touchable = false, string text = "", string owner = "owner-1") => new P.ObjectInfo
        {
            Id = id,
            OwnerId = owner,
            Scripted = touchable,
            Touchable = touchable,
            Spec = new P.ObjectSpec
            {
                Name = name,
                Shape = P.Shape.Box,
                Position = ProtoConvert.ToProto(at),
                Scale = new P.Vec3 { X = 1, Y = 2, Z = 0.1f },
                Color = new P.Color { R = 0.3f, G = 0.4f, B = 0.5f, A = 1 },
                Material = P.Material.Matte,
                Solid = true,
                Text = text,
            },
        };

        public IWebSocketTransport Create()
        {
            lock (gate)
            {
                var l = new FakeLink(this);
                links.Add(l);
                return l;
            }
        }

        public FakeLink Current
        {
            get { lock (gate) return links.LastOrDefault(); }
        }

        public int LinkCount
        {
            get { lock (gate) return links.Count; }
        }

        public List<P.ClientMessage> Received
        {
            get { lock (gate) return received.ToList(); }
        }

        /// <summary>The messages of one kind received so far.</summary>
        public List<P.ClientMessage> Of(P.ClientMessage.BodyOneofCase kind) => Received.Where(m => m.BodyCase == kind).ToList();

        public void Send(P.ServerMessage m) => Current.Push(m);

        internal void Handle(FakeLink link, P.ClientMessage m)
        {
            if (m.BodyCase == P.ClientMessage.BodyOneofCase.Ping)
            {
                link.Push(new P.ServerMessage { ReplyTo = m.Seq, Pong = new P.Pong { ClientTimeMs = m.Ping.ClientTimeMs, ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } });
                return;
            }
            if (m.BodyCase == P.ClientMessage.BodyOneofCase.Hello)
            {
                link.Push(new P.ServerMessage { ReplyTo = m.Seq, Welcome = Welcome() });
                var snap = new P.Snapshot { Last = true };
                lock (gate) snap.Objects.AddRange(Objects.Select(o => o.Clone()));
                link.Push(new P.ServerMessage { Snapshot = snap });
                link.Push(new P.ServerMessage { ChatHistory = new P.ChatHistory() });
                return;
            }
            lock (gate) received.Add(m);
        }

        /// <summary>A connection that the client opens: a pair of queues.</summary>
        public sealed class FakeLink : IWebSocketTransport
        {
            readonly FakeServer server;
            readonly ConcurrentQueue<WebSocketFrame> inbound = new ConcurrentQueue<WebSocketFrame>();
            readonly SemaphoreSlim available = new SemaphoreSlim(0);
            volatile bool aborted;

            internal FakeLink(FakeServer server) { this.server = server; }

            public void Push(P.ServerMessage m)
            {
                inbound.Enqueue(WebSocketFrame.Binary(m.ToByteArray()));
                available.Release();
            }

            /// <summary>The server closes this connection (the client reconnects).</summary>
            public void Drop()
            {
                inbound.Enqueue(WebSocketFrame.Closed(1011, "test drop"));
                available.Release();
            }

            public Task ConnectAsync(Uri uri, CancellationToken cancellationToken) => Task.CompletedTask;

            public Task SendBinaryAsync(byte[] data, CancellationToken cancellationToken)
            {
                if (aborted) throw new InvalidOperationException("aborted");
                server.Handle(this, P.ClientMessage.Parser.ParseFrom(data));
                return Task.CompletedTask;
            }

            public async Task<WebSocketFrame> ReceiveAsync(CancellationToken cancellationToken)
            {
                await available.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (aborted) throw new InvalidOperationException("aborted");
                inbound.TryDequeue(out var frame);
                return frame;
            }

            public Task CloseAsync(string reason, CancellationToken cancellationToken) => Task.CompletedTask;

            public void Abort()
            {
                aborted = true;
                available.Release();
            }

            public void Dispose() => Abort();
        }
    }

    /// <summary>A WorldSession with its own UI and camera on a <see cref="FakeServer"/>.</summary>
    sealed class FakeSessionHarness : IDisposable
    {
        public readonly FakeServer Server = new FakeServer();
        public readonly ScriptedTouchInput TouchInput = new ScriptedTouchInput { HasPointer = false };
        public readonly Tinyverse.Avatars.ScriptedAvatarInput Input = new Tinyverse.Avatars.ScriptedAvatarInput();
        public readonly Building.ScriptedBuildInput BuildInput = new Building.ScriptedBuildInput { HasPointer = false };
        /// <summary>How long a request waits for its reply; tests of timeouts shorten it.</summary>
        public TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
        /// <summary>The file picker used when the session acts as Android (SPEC_ANDROID 8); null uses the real one.</summary>
        public IFilePicker FilePicker;
        public UIRoot UI;
        public Camera Camera;
        public WorldSession Session;
        public TinyverseConnection Conn;
        GameObject camGo;

        public IEnumerator Join()
        {
            UI = UIRoot.Create();
            UI.HotkeysEnabled = false;
            camGo = new GameObject("Test Camera") { tag = "MainCamera" };
            Camera = camGo.AddComponent<Camera>();
            var driver = camGo.AddComponent<Driver>();
            driver.OnUpdate = dt => Session?.Tick(dt);
            driver.OnLateUpdate = () => Session?.LateTick();
            yield return StartSession();
        }

        IEnumerator StartSession()
        {
            Conn = new TinyverseConnection(new ConnectionSettings
            {
                TransportFactory = Server.Create,
                RequestTimeout = RequestTimeout,
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(500),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(1000),
                MaxReconnectAttempts = 10,
            });
            var task = Conn.ConnectAsync(new ConnectOptions { Url = "ws://fake.invalid/ws", DisplayName = "Tester" });
            yield return Wait.Task(task, 10f, "Welcome");
            Session = new WorldSession(Conn, UI, Camera, new SessionOptions { Input = Input, BuildInput = BuildInput, TouchInput = TouchInput, FilePicker = FilePicker });
            UI.ShowScreen(UIScreen.Hud);
            yield return Wait.For(() => Session.SnapshotComplete, 10f, "the snapshot");
        }

        /// <summary>Ends the session and joins again on the same UI, as the app's rejoin does.</summary>
        public IEnumerator Rejoin()
        {
            Session.Dispose();
            Session = null;
            yield return StartSession();
        }

        public ScriptEditor Editor => UI.Build.Script;

        /// <summary>Waits until the server has received <paramref name="count"/> messages of a kind; returns the last.</summary>
        public IEnumerator WaitFor(P.ClientMessage.BodyOneofCase kind, int count, Action<P.ClientMessage> got)
        {
            yield return Wait.For(() => Server.Of(kind).Count >= count, 5f, $"{count} × {kind}");
            got(Server.Of(kind)[count - 1]);
        }

        public static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        public void Dispose()
        {
            Session?.Dispose();
            Session = null;
            if (UI != null) UnityEngine.Object.Destroy(UI.gameObject);
            if (camGo != null) UnityEngine.Object.Destroy(camGo);
        }
    }
}
