using System.Collections;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Avatars;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Clicking worn items (SPEC 19.6): touchable ones carry trigger colliders and send ObjectTouch with the item id.</summary>
    public sealed class WornTouchSessionTests
    {
        const ulong Other = 30;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            yield return h.Join();
            yield return FakeSessionHarness.Frames(2);
            var info = new P.AvatarInfo { Id = Other, UserId = "u-30", Name = "Sue", Transform = new P.AvatarTransform() };
            h.Server.Send(new P.ServerMessage { AvatarJoined = new P.AvatarJoined { Avatar = info } });
            yield return Wait.For(() => h.Session.RemoteAvatars.ContainsKey(Other), 5f, "Sue present");
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        static P.InventoryItem Item(ulong id, bool touchable)
        {
            var item = new P.InventoryItem
            {
                Id = id, Name = "item" + id, OwnerId = "u-30", CreatorId = "u-30", Copy = true, Transfer = true, Modify = true,
                WornAt = P.AttachPoint.Head, HasScript = touchable, Touchable = touchable,
            };
            item.Objects.Add(new P.ObjectSpec
            {
                Name = "o", Shape = P.Shape.Box, Scale = new P.Vec3 { X = 0.3f, Y = 0.3f, Z = 0.3f }, Color = new P.Color { R = 1f, A = 1f },
            });
            return item;
        }

        IEnumerator Announce(P.InventoryItem item)
        {
            var m = new P.AvatarWorn { AvatarId = Other };
            m.Items.Add(item);
            h.Server.Send(new P.ServerMessage { AvatarWorn = m });
            yield return FakeSessionHarness.Frames(3);
        }

        // Redrawing a worn item can take more than a few frames under load; wait for the state, not a frame count.
        IEnumerator Drawn(int colliders)
        {
            yield return Wait.For(() => h.Session.Worn.HolderOf(Other, AttachPoint.Head) != null
                && h.Session.Worn.DrawnColliders(Other, AttachPoint.Head) == colliders, 5f, colliders + " worn collider(s)");
        }

        Collider ShapeCollider() =>
            h.Session.Worn.HolderOf(Other, AttachPoint.Head).GetComponentsInChildren<Collider>().FirstOrDefault();

        IEnumerator ClickOnShape()
        {
            var c = ShapeCollider();
            Assert.IsNotNull(c, "a collider to click");
            Physics.SyncTransforms();
            var at = c.bounds.center;
            h.Session.Touch.PointerRay = _ => new Ray(at + new Vector3(0f, 0f, -2f), Vector3.forward);
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            yield return FakeSessionHarness.Frames(2);
            h.TouchInput.Click();
            yield return FakeSessionHarness.Frames(2);
        }

        [UnityTest]
        public IEnumerator AClickOnATouchableWornItemSendsObjectTouchWithTheItemId()
        {
            yield return Announce(Item(7, true));
            yield return Drawn(1);
            Assert.IsTrue(ShapeCollider().isTrigger, "a trigger only");
            yield return ClickOnShape();
            Assert.AreEqual(7UL, h.Session.Touch.HoveredWorn);
            P.ClientMessage touch = null;
            yield return h.WaitFor(Kind.ObjectTouch, 1, m => touch = m);
            Assert.AreEqual(7UL, touch.ObjectTouch.ObjectId);
            Assert.AreEqual(1, h.Session.TouchesSent);
        }

        [UnityTest]
        public IEnumerator AnUnscriptedWornItemHasNoColliderAndSendsNothing()
        {
            yield return Announce(Item(8, false));
            yield return Drawn(0);
            Assert.IsNull(ShapeCollider());
            var at = h.Session.Worn.HolderOf(Other, AttachPoint.Head).position;
            h.Session.Touch.PointerRay = _ => new Ray(at + new Vector3(0f, 0f, -2f), Vector3.forward);
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            yield return FakeSessionHarness.Frames(2);
            h.TouchInput.Click();
            yield return FakeSessionHarness.Frames(2);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectTouch).Count);
            Assert.IsNull(h.Session.Touch.HoveredWorn);
        }

        [UnityTest]
        public IEnumerator AWornItemLosesItsColliderWhenItStopsBeingTouchable()
        {
            yield return Announce(Item(9, true));
            yield return Drawn(1);
            yield return Announce(Item(9, false));
            yield return Drawn(0);
            Assert.IsNull(ShapeCollider());
            yield return Announce(Item(9, true));
            yield return Drawn(1); // and gains it again
        }
    }
}
