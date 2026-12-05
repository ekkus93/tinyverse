using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using Google.Protobuf;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    public sealed class AssetFailureSessionTests
    {
        FakeSessionHarness h;
        string ended;
        int ready;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            ended = null;
            ready = 0;
            h = new FakeSessionHarness();
            h.Server.Welcome = () =>
            {
                var w = FakeServer.DefaultWelcome();
                w.World.Terrain = "groundmap";
                w.World.GroundSize = 64;
                return w;
            };
            var decoration = FakeServer.Object(40, "decoration", new Vector3(2, 1, 2));
            decoration.Spec.Mesh = "decoration";
            h.Server.Objects.Add(decoration);
            yield return h.Join();
            h.Session.Ended += (reason, _) => ended = reason;
            h.Session.Ready += () => ready++;
            Assert.IsTrue(h.Session.TerrainPending);
            Assert.IsTrue(h.Session.LocalAvatar.WaitingForGround);
            yield return h.WaitFor(Kind.AssetGet, 1, _ => { });
            Assert.AreEqual("groundmap", h.Server.Of(Kind.AssetGet).First().AssetGet.Name, "terrain starts before decoration");
        }

        [TearDown]
        public void TearDown() { h?.Dispose(); }

        P.ClientMessage[] TerrainRequests => h.Server.Of(Kind.AssetGet).Where(m => m.AssetGet.Name == "groundmap").ToArray();

        [UnityTest]
        public IEnumerator ExhaustedTerrainRetriesEndTheJoinWithAReadableRetryPath()
        {
            LogAssert.Expect(LogType.Warning, new Regex("Terrain groundmap could not be loaded"));
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int count = attempt + 1;
                yield return Wait.For(() => TerrainRequests.Length == count, 5f, "terrain attempt " + count);
                var request = TerrainRequests[attempt];
                h.Server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                    Error = new P.Error { Code = P.ErrorCode.RateLimited, Message = "busy" } });
            }
            yield return Wait.For(() => ended != null, 5f, "terrain failure to end the session");
            Assert.That(ended, Does.Contain("Terrain groundmap"));
            Assert.That(ended, Does.Contain("joining again"));
            Assert.AreEqual(0, ready);
            Assert.IsTrue(h.Session.LocalAvatar.WaitingForGround, "no flat-ground walking fallback");
            Assert.IsNull(h.Session.Environment.Terrain);
            yield return FakeSessionHarness.Frames(30);
            Assert.AreEqual(5, TerrainRequests.Length);
        }

        [UnityTest]
        public IEnumerator InvalidTerrainEndsTheJoinWithoutRetryingOrReleasingTheAvatar()
        {
            LogAssert.Expect(LogType.Warning, new Regex("Terrain groundmap could not be loaded"));
            var request = TerrainRequests[0];
            h.Server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                AssetData = new P.AssetData { Name = "groundmap", Data = ByteString.CopyFrom(new byte[] { 1, 2, 3 }) } });
            yield return Wait.For(() => ended != null, 5f, "invalid terrain to end the session");
            Assert.IsTrue(h.Session.LocalAvatar.WaitingForGround);
            Assert.AreEqual(0, ready);
            Assert.AreEqual(1, TerrainRequests.Length);
        }
    }
}
