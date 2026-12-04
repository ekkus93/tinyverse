using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The real server with the hills template (SPEC 23): the client fetches the terrain, builds it, holds the avatar
    /// until it has, then walks it up a hill. The server accepts every report on the way, and the avatar stands on
    /// the same surface the server walks on; another client sees it up there.
    /// </summary>
    public sealed class TerrainPlayTests
    {
        ServerFixture server;
        SessionHarness h;
        Observer watcher;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            server = new ServerFixture("Hills", template: "hills");
            yield return server.Start();
            h = new SessionHarness();
            watcher = new Observer();
        }

        [TearDown]
        public void TearDown()
        {
            watcher?.Dispose();
            h?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
        }

        [UnityTest]
        public IEnumerator Visitor_WalksUpAHill_WithoutACorrection()
        {
            yield return watcher.Join(server.Url, "Watcher", "");
            yield return h.Join(server.Url, "Hiker");
            var s = h.Session;
            ulong me = s.OwnAvatarId;
            Vector3? seen = null;
            watcher.Conn.AvatarStates += (m, _) =>
            {
                foreach (var e in m.States)
                    if (e.AvatarId == me && e.Transform?.Position != null)
                        seen = new Vector3(e.Transform.Position.X, e.Transform.Position.Y, e.Transform.Position.Z);
            };
            yield return Wait.For(() => !s.TerrainPending, 10f, "the terrain to arrive");
            var map = s.Environment.Terrain;
            Assert.That(map, Is.Not.Null, "the hills template has terrain");
            Assert.That(s.Environment.TerrainRoot, Is.Not.Null, "and it is built");
            Assert.That(s.LocalAvatar.WaitingForGround, Is.False);

            // The way up: from the spawn point, the direction whose ground 34 m out is highest while no stretch of
            // the way is steeper than 30 degrees.
            var start = s.LocalAvatar.transform.position;
            float bestYaw = 0f, bestHeight = float.NegativeInfinity;
            for (int deg = 0; deg < 360; deg += 5)
            {
                var dir = new Vector3(Mathf.Sin(deg * Mathf.Deg2Rad), 0f, Mathf.Cos(deg * Mathf.Deg2Rad));
                bool gentle = true;
                for (float d = 0.5f; d <= 34f && gentle; d += 0.5f)
                {
                    var a = start + dir * (d - 0.5f);
                    var b = start + dir * d;
                    gentle = Mathf.Abs(map.HeightAt(b.x, b.z) - map.HeightAt(a.x, a.z)) <= 0.5f * Mathf.Tan(30f * Mathf.Deg2Rad);
                }
                var end = start + dir * 34f;
                float hEnd = map.HeightAt(end.x, end.z);
                if (gentle && hEnd > bestHeight) (bestYaw, bestHeight) = (deg, hEnd);
            }
            Assert.That(bestHeight, Is.GreaterThan(2f), "a hill worth walking up within reach");

            s.LocalAvatar.ViewYaw = () => bestYaw;
            h.Input.Run = true;
            h.Input.Move = new Vector2(0f, 1f);
            yield return Wait.For(() => Horizontal(s.LocalAvatar.transform.position - start) >= 30f, 20f, "walking 30 m up the hill");
            h.Input.Move = Vector2.zero;
            h.Input.Run = false;
            yield return Wait.Seconds(1.5f);

            var at = s.LocalAvatar.transform.position;
            float ground = map.HeightAt(at.x, at.z);
            Assert.That(at.y, Is.EqualTo(ground).Within(0.1f), "standing on the terrain");
            Assert.That(at.y, Is.GreaterThan(start.y + 1.5f), "up the hill");
            Assert.AreEqual(0, s.CorrectionCount, "the server accepted the climb: " + s.LastCorrectionReason);
            yield return Wait.For(() => seen.HasValue && Vector3.Distance(seen.Value, at) < 0.2f, 5f,
                "the other client to see us up there");
        }

        static float Horizontal(Vector3 v) => new Vector2(v.x, v.z).magnitude;
    }
}
