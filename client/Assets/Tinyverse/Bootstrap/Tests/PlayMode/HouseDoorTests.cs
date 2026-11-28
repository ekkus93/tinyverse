using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The real server with the house template: a visitor clicks the front door and sees it slide open.</summary>
    public sealed class HouseDoorTests
    {
        ServerFixture server;
        SessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            server = new ServerFixture("The House", template: "house");
            yield return server.Start();
            h = new SessionHarness();
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
        }

        [UnityTest]
        public IEnumerator Visitor_ClicksTheFrontDoor_AndItSlidesOpen()
        {
            yield return h.Join(server.Url, "Guest");
            var s = h.Session;
            Assert.IsTrue(s.ScriptsEnabled);
            var door = s.Objects.All.FirstOrDefault(d => d.Name == "front door");
            Assert.AreNotEqual(0UL, door.Id, "the house has a front door");
            Assert.IsTrue(door.Scripted && door.Touchable, "its script runs and reacts to touch");
            yield return Wait.For(() => s.Touch.enabled, 5f, "touch on");

            // Point straight at the door from the garden path; the avatar stands at the spawn point, within reach.
            s.Touch.PointerRay = _ => new Ray(door.Position + new Vector3(0f, 0f, -2f), Vector3.forward);
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            yield return Wait.For(() => s.Touch.Hovered == door.Id, 5f, "the door highlighted");
            Assert.IsTrue(s.Objects.IsHovered(door.Id));
            h.TouchInput.Click();

            float x = door.Position.x;
            yield return Wait.For(() => s.Objects.TryGet(door.Id, out var d) && Mathf.Abs(d.Position.x - (x + 1f)) < 1e-3f, 10f, "the door to slide open");
            Assert.AreEqual(1, s.TouchesSent);
            Assert.IsTrue(s.Objects.TryGet(door.Id, out var open));
            Assert.IsFalse(open.Solid, "an open door can be walked through");
            Assert.IsFalse(s.Notices.Any(n => n.Contains("too far") || n.Contains("does not react")), string.Join("\n", s.Notices));

            // The script closes it again after five seconds.
            yield return Wait.For(() => s.Objects.TryGet(door.Id, out var d) && Mathf.Abs(d.Position.x - x) < 1e-3f, 10f, "the door to close");
        }
    }
}
