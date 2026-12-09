using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Wearing (SPEC 19.5) on a fake server: the messages, and what is drawn on which bone.</summary>
    public sealed class WearingSessionTests
    {
        const ulong Other = 30;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Welcome = () =>
            {
                var w = FakeServer.DefaultWelcome();
                w.Limits.MaxWornItems = 3;
                return w;
            };
            yield return h.Join();
            yield return Wait.For(() => h.Session.Inventory.MaxWorn == 3, 5f, "the welcome's worn limit");
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        static P.InventoryItem Item(ulong id, P.AttachPoint at, int objects = 2, Vector3? fitPosition = null)
        {
            var item = new P.InventoryItem { Id = id, Name = "item" + id, OwnerId = "owner-1", CreatorId = "owner-1", Copy = true, Transfer = true, Modify = true, WornAt = at };
            for (int i = 0; i < objects; i++)
                item.Objects.Add(new P.ObjectSpec
                {
                    Name = "o" + i,
                    Shape = P.Shape.Box,
                    Position = new P.Vec3 { X = i * 0.1f },
                    Scale = new P.Vec3 { X = 0.1f, Y = 0.1f, Z = 0.1f },
                    Color = new P.Color { R = 1f, A = 1f },
                    Solid = true,
                });
            if (fitPosition.HasValue) item.FitPosition = new P.Vec3 { X = fitPosition.Value.x, Y = fitPosition.Value.y, Z = fitPosition.Value.z };
            return item;
        }

        IEnumerator AddOther(params P.InventoryItem[] worn)
        {
            var info = new P.AvatarInfo { Id = Other, UserId = "u-30", Name = "Sue", Transform = new P.AvatarTransform() };
            info.Worn.AddRange(worn);
            h.Server.Send(new P.ServerMessage { AvatarJoined = new P.AvatarJoined { Avatar = info } });
            yield return Wait.For(() => h.Session.RemoteAvatars.ContainsKey(Other), 5f, "Sue present");
        }

        /// <summary>
        /// Sends what <paramref name="avatar"/> wears and waits until <paramref name="applied"/> holds, rather than a
        /// fixed number of frames: on a loaded machine the session can take longer to apply the message.
        /// </summary>
        IEnumerator Announce(ulong avatar, Func<bool> applied, string what, params P.InventoryItem[] items)
        {
            var m = new P.AvatarWorn { AvatarId = avatar };
            m.Items.AddRange(items);
            h.Server.Send(new P.ServerMessage { AvatarWorn = m });
            yield return Wait.For(applied, 5f, what);
        }

        [UnityTest]
        public IEnumerator TheWelcomeLimitReachesThePanel()
        {
            Assert.AreEqual(3, h.Session.Inventory.MaxWorn);
            Assert.AreEqual("0 of 3 worn", h.Session.Inventory.WornText);
            yield break;
        }

        [UnityTest]
        public IEnumerator WearSendsTheItemAndThePoint()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, P.AttachPoint.Unspecified) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            h.Session.Inventory.BeginWear(5);
            h.Session.Inventory.Wear(5, WearPoint.RightHand);
            yield return h.WaitFor(Kind.InventoryWear, 1, m =>
            {
                Assert.AreEqual(5UL, m.InventoryWear.ItemId);
                Assert.AreEqual(P.AttachPoint.RightHand, m.InventoryWear.Point);
            });
        }

        [UnityTest]
        public IEnumerator TakeOffAndFitSendTheirMessages()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, P.AttachPoint.Head) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            h.Session.Inventory.TakeOff(5);
            yield return h.WaitFor(Kind.InventoryTakeOff, 1, m => Assert.AreEqual(5UL, m.InventoryTakeOff.ItemId));
            h.Session.Inventory.BeginAdjust(5);
            h.Session.Inventory.FitField("px").value = "0.5";
            h.Session.Inventory.FitField("sy").value = "2";
            h.Session.Inventory.SaveFit();
            yield return h.WaitFor(Kind.InventoryFit, 1, m =>
            {
                Assert.AreEqual(5UL, m.InventoryFit.ItemId);
                Assert.AreEqual(0.5f, m.InventoryFit.Position.X, 1e-4f);
                Assert.AreEqual(2f, m.InventoryFit.Scale.Y, 1e-4f);
            });
        }

        [UnityTest]
        public IEnumerator AWornItemAppearsUnderTheRightBoneOfARemoteAvatarAndTakeOffRemovesIt()
        {
            yield return AddOther();
            var remote = h.Session.RemoteAvatars[Other];
            Assert.IsNull(h.Session.Worn.HolderOf(Other, AttachPoint.Head));

            yield return Announce(Other, () => h.Session.Worn.HolderOf(Other, AttachPoint.Head) != null, "drawn after AvatarWorn",
                Item(7, P.AttachPoint.Head));
            var holder = h.Session.Worn.HolderOf(Other, AttachPoint.Head);
            Assert.IsNotNull(holder, "drawn after AvatarWorn");
            var bone = remote.Attachments.BoneOf(AttachPoint.Head);
            Assert.IsNotNull(bone, "the avatar has a humanoid skeleton");
            Assert.AreSame(bone, holder.parent, "under the head bone");
            StringAssert.Contains("head", bone.name.ToLowerInvariant());
            Assert.AreEqual(2, holder.childCount, "one shape per object");
            // The session disables a worn shape's colliders at once and destroys them at the end of the frame, so count the
            // enabled ones: a disabled collider waiting to be destroyed touches nothing.
            Assert.AreEqual(0, h.Session.Worn.DrawnColliders(Other, AttachPoint.Head), "worn items have no colliders");
            Assert.AreEqual(2, h.Session.Worn.DrawnShapes(Other, AttachPoint.Head));

            yield return Announce(Other, () => h.Session.Worn.HolderOf(Other, AttachPoint.Head) == null, "taken off");
            yield return Wait.For(() => holder == null, 5f, "the holder is destroyed");
            Assert.AreEqual(0, h.Session.Worn.ItemsOf(Other).Count);
        }

        [UnityTest]
        public IEnumerator EachPointHasItsOwnBone()
        {
            yield return AddOther();
            var remote = h.Session.RemoteAvatars[Other];
            yield return Announce(Other, () => AttachmentRules.All.All(p => h.Session.Worn.HolderOf(Other, p) != null), "all five drawn",
                Item(1, P.AttachPoint.Head), Item(2, P.AttachPoint.LeftHand), Item(3, P.AttachPoint.RightHand),
                Item(4, P.AttachPoint.Back), Item(5, P.AttachPoint.Chest));
            foreach (var point in AttachmentRules.All)
            {
                var holder = h.Session.Worn.HolderOf(Other, point);
                Assert.IsNotNull(holder, point.ToString());
                Assert.AreSame(remote.Attachments.BoneOf(point), holder.parent, point.ToString());
            }
            Assert.AreEqual(5, remote.Attachments.Mounted.Count());
            Assert.AreNotSame(h.Session.Worn.HolderOf(Other, AttachPoint.LeftHand).parent, h.Session.Worn.HolderOf(Other, AttachPoint.RightHand).parent);
        }

        [UnityTest]
        public IEnumerator AJoiningAvatarShowsWhatItWears()
        {
            yield return AddOther(Item(7, P.AttachPoint.Back, objects: 3));
            Assert.IsNotNull(h.Session.Worn.HolderOf(Other, AttachPoint.Back));
            Assert.AreEqual(3, h.Session.Worn.DrawnShapes(Other, AttachPoint.Back));
        }

        [UnityTest]
        public IEnumerator ChangingTheFitMovesTheShapesWithoutRedrawingThem()
        {
            yield return AddOther();
            yield return Announce(Other, () => h.Session.Worn.HolderOf(Other, AttachPoint.Chest) != null, "drawn on the chest",
                Item(7, P.AttachPoint.Chest));
            var holder = h.Session.Worn.HolderOf(Other, AttachPoint.Chest);
            var child = holder.GetChild(0);
            var before = holder.position;
            yield return Announce(Other, () => Vector3.Distance(before, holder.position) > 0.3f, "the new fit applied",
                Item(7, P.AttachPoint.Chest, fitPosition: new Vector3(0f, 0.5f, 0f)));
            Assert.AreSame(holder, h.Session.Worn.HolderOf(Other, AttachPoint.Chest));
            Assert.AreSame(child, holder.GetChild(0), "the same shapes");
            Assert.That(Vector3.Distance(before, holder.position), Is.GreaterThan(0.3f));
        }

        [UnityTest]
        public IEnumerator TheOwnAvatarShowsWhatTheInventoryUpdateSays()
        {
            var own = h.Session.LocalAvatar;
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, P.AttachPoint.Head) } });
            yield return Wait.For(() => h.Session.Worn.HolderOf(h.Session.OwnAvatarId, AttachPoint.Head) != null, 5f, "worn");
            var holder = h.Session.Worn.HolderOf(h.Session.OwnAvatarId, AttachPoint.Head);
            Assert.AreSame(own.Attachments.BoneOf(AttachPoint.Head), holder.parent);
            Assert.AreEqual("1 of 3 worn", h.Session.Inventory.WornText);
            Assert.IsNotNull(h.Session.Inventory.RowButton(5, "inventoryTakeOff"));

            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, P.AttachPoint.Unspecified) } });
            yield return Wait.For(() => h.Session.Worn.HolderOf(h.Session.OwnAvatarId, AttachPoint.Head) == null, 5f, "taken off");
            Assert.AreEqual("0 of 3 worn", h.Session.Inventory.WornText);
        }

        [UnityTest]
        public IEnumerator AnAvatarThatLeavesTakesItsItemsAway()
        {
            yield return AddOther(Item(7, P.AttachPoint.Head));
            h.Server.Send(new P.ServerMessage { AvatarLeft = new P.AvatarLeft { AvatarId = Other } });
            yield return Wait.For(() => !h.Session.RemoteAvatars.ContainsKey(Other), 5f, "Sue gone");
            Assert.AreEqual(0, h.Session.Worn.ItemsOf(Other).Count);
        }
    }
}
