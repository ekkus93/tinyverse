using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The real server with the tea party template: a visitor clicks the chair nearest the spawn point, the server
    /// seats them (seated_on comes back, and another client sees it), then walking stands them up without a
    /// correction.
    /// </summary>
    public sealed class TeaPartySeatTests
    {
        ServerFixture server;
        SessionHarness h;
        Observer watcher;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            server = new ServerFixture("Tea Party", template: "teaparty");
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
        public IEnumerator Visitor_SitsOnAChair_OthersSeeIt_AndWalkingStandsUp()
        {
            yield return watcher.Join(server.Url, "Watcher", "");
            yield return h.Join(server.Url, "Guest");
            var s = h.Session;
            ulong me = s.OwnAvatarId;
            ulong seenOn = ulong.MaxValue;
            watcher.Conn.AvatarStates += (m, _) =>
            {
                foreach (var e in m.States)
                    if (e.AvatarId == me && e.Transform != null) seenOn = e.Transform.SeatedOn;
            };

            var start = s.LocalAvatar.transform.position;
            var seats = s.Objects.All.Where(d => d.Seat).ToList();
            Assert.GreaterOrEqual(seats.Count, 9, "the tea party's chairs are seats");
            var chair = seats.OrderBy(d => Touch.TouchControllerDistance(start, d)).First();
            Assert.LessOrEqual(Touch.TouchControllerDistance(start, chair), s.Touch.TouchDistance, $"{chair.Name} is within reach of the spawn point");
            yield return Wait.For(() => s.Touch.enabled, 5f, "clicking on");

            s.Touch.PointerRay = _ => new Ray(chair.Position + new Vector3(0f, 1.5f, 0f), Vector3.down);
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            yield return Wait.For(() => s.Touch.Hovered == chair.Id, 5f, $"{chair.Name} highlighted");
            h.TouchInput.Click();
            yield return Wait.For(() => s.OwnSeat == chair.Id, 5f, $"seated on {chair.Name}");
            h.TouchInput.HasPointer = false;
            Assert.AreEqual(1, s.SitsSent);
            Assert.IsTrue(s.LocalAvatar.IsSeated);
            var seat = s.LocalAvatar.transform.position;
            Assert.Less(Mathf.Abs(seat.x - chair.Position.x), 0.05f, "on the chair");
            Assert.Less(Mathf.Abs(seat.z - chair.Position.z), 0.05f);
            Assert.Greater(seat.y, chair.Position.y, "on top of it");
            yield return Wait.For(() => seenOn == chair.Id, 5f, "the other client to see us seated");

            // Stay seated through a few idle reports.
            yield return Wait.Seconds(2.5f);
            Assert.AreEqual(chair.Id, s.OwnSeat, "still seated");
            Assert.AreEqual(0, s.CorrectionCount);

            // Walk off: we stand at once, the server agrees, no correction.
            h.Input.Move = new Vector2(0f, -1f);
            yield return Wait.For(() => !s.LocalAvatar.IsSeated, 2f, "standing up");
            yield return Wait.Seconds(0.6f);
            h.Input.Move = Vector2.zero;
            yield return Wait.For(() => seenOn == 0, 5f, "the other client to see us standing");
            yield return Wait.Seconds(1f);
            Assert.AreEqual(0, s.CorrectionCount, "standing up passed the server's movement check: " + s.LastCorrectionReason);
            Assert.AreEqual(0ul, s.OwnSeat);
            Assert.Greater(Vector3.Distance(s.LocalAvatar.transform.position, seat), 0.3f, "moved away from the seat");
            Assert.IsFalse(s.Notices.Any(n => n.Contains("seat")), string.Join("\n", s.Notices));
        }
    }

    static class Touch
    {
        public static float TouchControllerDistance(Vector3 from, in World.PrimData d) => World.TouchController.DistanceTo(from, d);
    }
}
