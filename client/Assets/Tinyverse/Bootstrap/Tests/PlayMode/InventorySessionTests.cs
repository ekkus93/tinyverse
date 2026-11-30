using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The inventory glue (SPEC 19.3) on a fake server.</summary>
    public sealed class InventorySessionTests
    {
        const ulong Mine = 11, Theirs = 12;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Objects.Add(FakeServer.Object(Mine, "mine", new Vector3(-3f, 1f, 3f)));
            h.Server.Objects.Add(FakeServer.Object(Theirs, "theirs", new Vector3(3f, 1f, 3f), owner: "someone-else"));
            yield return h.Join();
            yield return FakeSessionHarness.Frames(2);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        static P.InventoryItem Item(ulong id, string name, int objects)
        {
            var item = new P.InventoryItem { Id = id, Name = name, OwnerId = "owner-1", CreatorId = "owner-1" };
            for (int i = 0; i < objects; i++) item.Objects.Add(new P.ObjectSpec { Name = "o" + i });
            return item;
        }

        [UnityTest]
        public IEnumerator TheListIsRequestedOnWelcomeAndWhenThePanelOpens()
        {
            yield return Wait.For(() => h.Server.Of(Kind.InventoryRequest).Count >= 1, 5f, "the request after Welcome");
            int before = h.Server.Of(Kind.InventoryRequest).Count;
            h.Session.Inventory.Show();
            yield return Wait.For(() => h.Server.Of(Kind.InventoryRequest).Count > before, 5f, "the request on opening");
        }

        [UnityTest]
        public IEnumerator AnInventoryListFillsThePanel()
        {
            h.Server.Send(new P.ServerMessage
            {
                InventoryList = new P.InventoryList { Items = { Item(5, "Bench", 3), Item(6, "Lamp", 1) } },
            });
            yield return Wait.For(() => h.Session.Inventory.Count == 2, 5f, "two items");
            Assert.IsTrue(h.Session.Inventory.HasRow(5));
            Assert.AreEqual(3, h.Session.Inventory.Model.Sorted().First(i => i.Id == 5).ObjectCount);
        }

        [UnityTest]
        public IEnumerator UpdatedAndRemovedChangeTheRows()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, "Bench", 3) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the new row");
            h.Server.Send(new P.ServerMessage { InventoryRemoved = new P.InventoryRemoved { ItemId = 5 } });
            yield return Wait.For(() => !h.Session.Inventory.HasRow(5), 5f, "the row gone");
            Assert.AreEqual(0, h.Session.Inventory.Count);
        }

        [UnityTest]
        public IEnumerator ReconnectingAsksAgain()
        {
            yield return Wait.For(() => h.Server.Of(Kind.InventoryRequest).Count >= 1, 5f, "the first request");
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, "Bench", 3) } });
            yield return Wait.For(() => h.Session.Inventory.Count == 1, 5f, "an item");
            int before = h.Server.Of(Kind.InventoryRequest).Count;
            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.WelcomeCount >= 2, 15f, "the second Welcome");
            yield return Wait.For(() => h.Server.Of(Kind.InventoryRequest).Count > before, 5f, "a new request");
            Assert.AreEqual(0, h.Session.Inventory.Count, "the old list is dropped until the server answers");
        }

        [UnityTest]
        public IEnumerator TakeSendsInventoryTakeForYourObject()
        {
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Mine);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(h.Session.Inventory.TakeEnabled);
            h.Session.Build.TakeSelection();
            yield return h.WaitFor(Kind.InventoryTake, 1, m => Assert.AreEqual(Mine, m.InventoryTake.ObjectId));
        }


        [UnityTest]
        public IEnumerator TakeIsDisabledForSomeoneElsesObjectUnlessOwner()
        {
            h.Server.Welcome = () =>
            {
                var w = FakeServer.DefaultWelcome();
                w.Role = P.Role.Builder;
                return w;
            };
            h.Dispose();
            h = new FakeSessionHarness { };
            h.Server.Welcome = () =>
            {
                var w = FakeServer.DefaultWelcome();
                w.Role = P.Role.Builder;
                return w;
            };
            h.Server.Objects.Add(FakeServer.Object(Theirs, "theirs", new Vector3(3f, 1f, 3f), owner: "someone-else"));
            yield return h.Join();
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Theirs);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsFalse(h.Session.Inventory.TakeEnabled);
            h.Session.Build.TakeSelection();
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(0, h.Server.Of(Kind.InventoryTake).Count);
        }

        [UnityTest]
        public IEnumerator OwnersMayTakeOthersObjects()
        {
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Theirs);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(h.Session.Inventory.TakeEnabled);
        }

        [UnityTest]
        public IEnumerator TakeIsDisabledWhenTheInventoryIsFull()
        {
            h.Session.Inventory.SetLimits(1, 64);
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, "Bench", 3) } });
            yield return Wait.For(() => h.Session.Inventory.Count == 1, 5f, "an item");
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Mine);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsFalse(h.Session.Inventory.TakeEnabled);
        }

        [UnityTest]
        public IEnumerator PlaceSendsTheItemAndAPoint()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Item(5, "Bench", 3) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            h.Session.Inventory.Place(5);
            yield return h.WaitFor(Kind.InventoryPlace, 1, m =>
            {
                Assert.AreEqual(5UL, m.InventoryPlace.ItemId);
                Assert.IsNotNull(m.InventoryPlace.Position);
            });
        }
    }
}
