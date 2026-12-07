using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Google.Protobuf;
using NUnit.Framework;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Replies and worlds shared by the evidence tests of SPEC_REVIEW_FIXES section 6.</summary>
    static class AssetEvidence
    {
        /// <summary>A flat terrain asset: 3 by 3 heights, all at the lowest, as the server writes it.</summary>
        public static byte[] Terrain()
        {
            var bytes = new List<byte> { (byte)'T', (byte)'V', (byte)'T', (byte)'R', 1, 0, 3, 0 };
            bytes.AddRange(BitConverter.GetBytes(0f));
            bytes.AddRange(BitConverter.GetBytes(8f));
            for (int i = 0; i < 9; i++) { bytes.Add(0); bytes.Add(0); }
            return bytes.ToArray();
        }

        public static void Data(FakeServer server, P.ClientMessage request, byte[] bytes) =>
            server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                AssetData = new P.AssetData { Name = request.AssetGet.Name, Data = ByteString.CopyFrom(bytes) } });

        public static void Refuse(FakeServer server, P.ClientMessage request, P.ErrorCode code) =>
            server.Send(new P.ServerMessage { ReplyTo = request.Seq, Error = new P.Error { Code = code, Message = "no" } });

        public static P.Welcome TerrainWelcome()
        {
            var w = FakeServer.DefaultWelcome();
            w.World.Terrain = "groundmap";
            w.World.GroundSize = 64;
            return w;
        }

        public static int Requests(FakeServer server, string name) =>
            server.Of(Kind.AssetGet).Count(m => m.AssetGet.Name == name);
    }

    /// <summary>Evidence for R4.2: timeouts, unreadable pictures and replies that outlive their Welcome.</summary>
    public sealed class AssetEvidenceSessionTests
    {
        FakeSessionHarness h;

        [SetUp]
        public void SetUp()
        {
            MeshAssets.Clear();
            TextureAssets.Clear();
            h = new FakeSessionHarness();
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        static P.ObjectInfo WithMesh(P.ObjectInfo o, string mesh) { o.Spec.Mesh = mesh; return o; }

        Mesh Drawn(ulong id) => h.Session.Objects.GetGameObject(id).GetComponent<MeshFilter>().sharedMesh;

        int Requests(string name) => AssetEvidence.Requests(h.Server, name);

        MaterialPropertyBlock Block(ulong id)
        {
            var block = new MaterialPropertyBlock();
            h.Session.Objects.GetGameObject(id).GetComponent<Renderer>().GetPropertyBlock(block);
            return block;
        }

        [UnityTest]
        public IEnumerator ARequestThatTimesOutIsAskedAgainAndThenLoads()
        {
            h.RequestTimeout = TimeSpan.FromMilliseconds(400);
            h.Server.Objects.Add(WithMesh(FakeServer.Object(40, "statue", new Vector3(2, 0, 3)), "pieta"));
            yield return h.Join();
            yield return Wait.For(() => Requests("pieta") == 1, 5f, "the first request");
            // No reply: the request times out, and the scheduler asks again after its backoff.
            yield return Wait.For(() => Requests("pieta") == 2, 5f, "the second request after the timeout");
            Assert.IsNull(MeshAssets.Get("pieta"));
            AssetEvidence.Data(h.Server, h.Server.Of(Kind.AssetGet)[1], MeshSessionTests.Glb());
            yield return Wait.For(() => MeshAssets.Get("pieta") != null, 5f, "the model to load");
            Assert.AreSame(MeshAssets.Get("pieta"), Drawn(40));
            Assert.AreEqual(2, Requests("pieta"));
        }

        [UnityTest]
        public IEnumerator AnImageThatCannotBeReadKeepsTheFallbackAndLaterEventsStillArrive()
        {
            var picture = FakeServer.Object(40, "picture", new Vector3(2, 0, 3));
            picture.Spec.Texture = "broken";
            h.Server.Objects.Add(picture);
            yield return h.Join();
            yield return Wait.For(() => Requests("broken") == 1, 5f, "the request");
            LogAssert.Expect(LogType.Warning, new Regex(@"image broken could not be read"));
            AssetEvidence.Data(h.Server, h.Server.Of(Kind.AssetGet)[0], new byte[] { 1, 2, 3, 4, 5 });
            yield return FakeSessionHarness.Frames(10);
            Assert.IsNull(TextureAssets.Get("broken"));
            Assert.AreSame(PrimMaterials.Get(PrimMaterial.Matte), h.Session.Objects.GetGameObject(40).GetComponent<Renderer>().sharedMaterial, "the object keeps its plain material");

            var later = FakeServer.Object(4242, "event after the bad picture", new Vector3(0, 0, 5));
            h.Server.Send(new P.ServerMessage { ObjectCreated = new P.ObjectCreated { Object = later, ByAvatarId = 9 } });
            var moved = picture.Clone();
            moved.Spec.Position = new P.Vec3 { X = 5, Y = 0, Z = 5 };
            h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = moved, ByAvatarId = 9 } });
            yield return Wait.For(() => h.Session.Objects.GetGameObject(4242) != null, 5f, "a later event");
            yield return Wait.For(() => Mathf.Approximately(h.Session.Objects.GetGameObject(40).transform.position.x, 5f), 5f, "the update");
            yield return FakeSessionHarness.Frames(30);
            Assert.AreEqual(1, Requests("broken"), "one diagnostic, no retry loop, even when the object changes");
        }

        [UnityTest]
        public IEnumerator ARequestOfAnEarlierWelcomeNeverCountsAgainstTheNewOnesLimit()
        {
            // Ten names, replies held back: four in flight. The link drops; the next Welcome reuses every name.
            for (int i = 0; i < 10; i++)
                h.Server.Objects.Add(WithMesh(FakeServer.Object(40 + (ulong)i, "m" + i, new Vector3(i, 0, 3)), "m" + i));
            yield return h.Join();
            yield return Wait.For(() => h.Server.Of(Kind.AssetGet).Count == 4, 5f, "four requests");
            yield return FakeSessionHarness.Frames(20);
            Assert.AreEqual(4, h.Server.Of(Kind.AssetGet).Count);

            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.WelcomeCount == 2 && h.Session.SnapshotComplete, 15f, "the second Welcome");
            yield return Wait.For(() => h.Server.Of(Kind.AssetGet).Count >= 8, 5f, "the new requests");
            yield return FakeSessionHarness.Frames(60);
            Assert.AreEqual(8, h.Server.Of(Kind.AssetGet).Count,
                "four of the old Welcome's answers that settle late must not free slots of the new one");

            // The reply to the new request loads; the old one's late reply is not needed to.
            var fresh = h.Server.Of(Kind.AssetGet).Skip(4).ToList();
            AssetEvidence.Data(h.Server, fresh[0], MeshSessionTests.Glb());
            yield return Wait.For(() => MeshAssets.Get("m0") != null, 5f, "the current reply");
        }
    }

    /// <summary>Evidence for R4.2 on a terrain world: priority, decorative failures and the retry path.</summary>
    public sealed class TerrainEvidenceSessionTests
    {
        FakeSessionHarness h;
        string ended;
        int ready;

        [SetUp]
        public void SetUp()
        {
            MeshAssets.Clear();
            TextureAssets.Clear();
            ended = null;
            ready = 0;
            h = new FakeSessionHarness();
            h.Server.Welcome = AssetEvidence.TerrainWelcome;
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        IEnumerator Join()
        {
            yield return h.Join();
            h.Session.Ended += (reason, _) => ended = reason;
            h.Session.Ready += () => ready++;
        }

        P.ClientMessage[] Terrain => h.Server.Of(Kind.AssetGet).Where(m => m.AssetGet.Name == "groundmap").ToArray();

        [UnityTest]
        public IEnumerator TerrainIsSentFirstAndTheAvatarIsFreedWhileManyNamesWait()
        {
            for (int i = 0; i < 120; i++)
            {
                var o = FakeServer.Object(100 + (ulong)i, "m" + i, new Vector3(i % 10, 0, i / 10));
                o.Spec.Mesh = "m" + i;
                h.Server.Objects.Add(o);
            }
            yield return Join();
            yield return Wait.For(() => h.Server.Of(Kind.AssetGet).Count == 4, 5f, "four requests");
            yield return FakeSessionHarness.Frames(30);
            Assert.AreEqual(4, h.Server.Of(Kind.AssetGet).Count, "four in flight while 120 names are queued");
            Assert.AreEqual("groundmap", h.Server.Of(Kind.AssetGet)[0].AssetGet.Name, "terrain goes first");
            Assert.IsTrue(h.Session.LocalAvatar.WaitingForGround);

            AssetEvidence.Data(h.Server, Terrain[0], AssetEvidence.Terrain());
            yield return Wait.For(() => !h.Session.TerrainPending, 5f, "the terrain");
            Assert.IsFalse(h.Session.LocalAvatar.WaitingForGround);
            Assert.AreEqual(1, ready, "the session is Ready with every decorative name still waiting");
            Assert.IsNotNull(h.Session.Environment.Terrain);
        }

        [UnityTest]
        public IEnumerator ADecorativeFailureLeavesItsFallbackAndTheJoinGoesOn()
        {
            var decoration = FakeServer.Object(40, "decoration", new Vector3(2, 1, 2));
            decoration.Spec.Mesh = "decoration";
            h.Server.Objects.Add(decoration);
            yield return Join();
            yield return Wait.For(() => h.Server.Of(Kind.AssetGet).Count == 2, 5f, "terrain and decoration requests");
            var fallback = h.Session.Objects.GetGameObject(40).GetComponent<MeshFilter>().sharedMesh;
            LogAssert.Expect(LogType.Warning, new Regex(@"mesh decoration not fetched"));
            AssetEvidence.Refuse(h.Server, h.Server.Of(Kind.AssetGet).First(m => m.AssetGet.Name == "decoration"), P.ErrorCode.NotFound);
            AssetEvidence.Data(h.Server, Terrain[0], AssetEvidence.Terrain());
            yield return Wait.For(() => ready == 1, 5f, "the session to be Ready");
            Assert.IsNull(ended, "a missing decoration does not end the join");
            Assert.IsFalse(h.Session.TerrainPending);
            Assert.IsFalse(h.Session.LocalAvatar.WaitingForGround, "the avatar is released");
            Assert.IsNotNull(h.Session.Environment.Terrain);
            Assert.AreSame(fallback, h.Session.Objects.GetGameObject(40).GetComponent<MeshFilter>().sharedMesh, "the plain shape stays");
            Assert.IsNull(MeshAssets.Get("decoration"));
            Assert.IsFalse(MeshAssets.NeedsRequest("decoration"));
        }

        [UnityTest]
        public IEnumerator AfterExhaustedTerrainRetriesASecondJoinCanSucceed()
        {
            LogAssert.Expect(LogType.Warning, new Regex("Terrain groundmap could not be loaded"));
            yield return Join();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int count = attempt + 1;
                yield return Wait.For(() => Terrain.Length == count, 5f, "terrain attempt " + count);
                AssetEvidence.Refuse(h.Server, Terrain[attempt], P.ErrorCode.RateLimited);
            }
            yield return Wait.For(() => ended != null, 5f, "the join to end");
            Assert.AreEqual(0, ready);
            h.Dispose();
            ended = null;

            // The player tries again: a fresh connection and session on a server that answers.
            h = new FakeSessionHarness();
            h.Server.Welcome = AssetEvidence.TerrainWelcome;
            yield return Join();
            yield return Wait.For(() => Terrain.Length == 1, 5f, "terrain request of the second join");
            AssetEvidence.Data(h.Server, Terrain[0], AssetEvidence.Terrain());
            yield return Wait.For(() => ready == 1, 5f, "the second join to be Ready");
            Assert.IsNull(ended);
            Assert.IsFalse(h.Session.LocalAvatar.WaitingForGround);
        }
    }

    /// <summary>The App's side of the retry path: back to the connect screen with the reason, then a join that works.</summary>
    public sealed class TerrainRetryAppTests
    {
        ServerFixture server;
        App app;
        Driver driver;
        string profile;

        [SetUp]
        public void SetUp()
        {
            Binaries.Require();
            profile = Path.Combine(Path.GetTempPath(), "tv-profile-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        [TearDown]
        public void TearDown()
        {
            app?.Dispose();
            app = null;
            if (driver != null) UnityEngine.Object.Destroy(driver.gameObject);
            server?.Dispose();
            server?.AssertNothingLeft();
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch (Exception) { }
        }

        [UnityTest]
        public IEnumerator AnExhaustedTerrainLoadReturnsToTheConnectScreenAndASecondJoinSucceeds()
        {
            server = new ServerFixture();
            yield return server.Start();
            app = new App(new CommandLine { ProfileDirectory = profile });
            driver = new GameObject("App driver").AddComponent<Driver>();
            driver.OnUpdate = dt => app?.Tick(dt);
            driver.OnLateUpdate = () => app?.LateTick();

            // A world whose terrain never arrives, joined as the App would (its connection is the real one, so this
            // hands the App a connection to a fake server).
            var fake = new FakeServer { Welcome = AssetEvidence.TerrainWelcome };
            var conn = new TinyverseConnection(new ConnectionSettings { TransportFactory = fake.Create });
            yield return Wait.Task(conn.ConnectAsync(new ConnectOptions { Url = "ws://fake.invalid/ws", DisplayName = "Tester" }), 10f, "Welcome");
            LogAssert.Expect(LogType.Warning, new Regex("Terrain groundmap could not be loaded"));
            typeof(App).GetMethod("StartSession", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(app, new object[] { conn, false });
            Assert.AreEqual(AppState.InWorld, app.State);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int count = attempt + 1;
                yield return Wait.For(() => fake.Of(Kind.AssetGet).Count == count, 5f, "terrain attempt " + count);
                AssetEvidence.Refuse(fake, fake.Of(Kind.AssetGet)[attempt], P.ErrorCode.RateLimited);
            }
            yield return Wait.For(() => app.State == AppState.FrontEnd, 5f, "the front end");
            Assert.AreEqual(UIScreen.Connect, app.UI.Screen);
            StringAssert.Contains("Terrain groundmap", app.UI.Connect.ErrorText);
            StringAssert.Contains("joining again", app.UI.Connect.ErrorText);
            Assert.IsNull(app.Session);

            app.Connect(server.Url, "Second try", "");
            yield return Wait.For(() => app.State == AppState.InWorld && app.Session != null && app.Session.SnapshotComplete, 15f, "the second join");
            Assert.AreEqual(UIScreen.Hud, app.UI.Screen);
        }
    }
}
