using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Tinyverse.UI;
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

        static P.InventoryItem Flagged(ulong id, string creator, bool copy, bool transfer, bool modify)
        {
            var item = Item(id, "Gadget " + id, 1);
            item.CreatorId = creator;
            item.Copy = copy;
            item.Transfer = transfer;
            item.Modify = modify;
            return item;
        }

        IEnumerator AddOther()
        {
            h.Server.Send(new P.ServerMessage
            {
                AvatarJoined = new P.AvatarJoined { Avatar = new P.AvatarInfo { Id = 30, UserId = "u-30", Name = "Sue", Transform = new P.AvatarTransform() } },
            });
            yield return Wait.For(() => h.Session.People.ContainsKey(30), 5f, "Sue present");
        }

        [UnityTest]
        public IEnumerator GiveSendsTheItemAndTheChosenAvatarAndTheListExcludesYou()
        {
            yield return AddOther();
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Flagged(5, "someone", true, true, true) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            Assert.IsNotNull(h.Session.Inventory.RowButton(5, "inventoryGive"));
            Assert.IsNull(h.Session.Inventory.RowButton(5, "inventorySetRights"), "not the creator");
            h.Session.Inventory.BeginGive(5);
            Assert.IsTrue(h.Session.Inventory.IsPickingRecipient);
            var targets = InventoryRules.GiveTargets(h.Session.Inventory.PeopleProvider());
            CollectionAssert.AreEqual(new ulong[] { 30 }, targets.Select(t => t.AvatarId).ToArray());
            h.Session.Inventory.Give(5, 30);
            yield return h.WaitFor(Kind.InventoryGive, 1, m =>
            {
                Assert.AreEqual(5UL, m.InventoryGive.ItemId);
                Assert.AreEqual(30UL, m.InventoryGive.AvatarId);
            });
        }

        [UnityTest]
        public IEnumerator GiveIsHiddenWithoutTransferForANonCreator()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Flagged(5, "someone", true, false, true) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            Assert.IsNull(h.Session.Inventory.RowButton(5, "inventoryGive"));
            h.Session.Inventory.BeginGive(5);
            Assert.IsFalse(h.Session.Inventory.IsPickingRecipient);
        }

        [UnityTest]
        public IEnumerator TheCreatorGivesAndSetsRights()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Flagged(5, "owner-1", true, false, true) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            Assert.IsNotNull(h.Session.Inventory.RowButton(5, "inventoryGive"), "the creator may always give");
            Assert.IsNotNull(h.Session.Inventory.RowButton(5, "inventorySetRights"));
            h.Session.Inventory.BeginSetRights(5);
            h.Session.Inventory.SetRightsToggles(false, true, false);
            h.Session.Inventory.SaveRights();
            yield return h.WaitFor(Kind.InventorySetFlags, 1, m =>
            {
                var f = m.InventorySetFlags;
                Assert.AreEqual(5UL, f.ItemId);
                Assert.IsFalse(f.Copy);
                Assert.IsTrue(f.Transfer);
                Assert.IsFalse(f.Modify);
            });
        }

        [UnityTest]
        public IEnumerator RenameIsDisabledWithoutModifyAndPlaceShowsTheNote()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Flagged(5, "someone", false, true, false) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            var rename = h.Session.Inventory.RowButton(5, "inventoryRenameButton");
            Assert.IsFalse(rename.enabledSelf);
            Assert.IsNotEmpty(rename.tooltip);
            Assert.IsNotNull(h.Session.Inventory.RowButton(5, "inventoryPlace"));
            h.Session.Inventory.BeginRename(5);
            Assert.IsFalse(h.Session.Inventory.IsRenaming);
        }

        static P.InventoryItem Scripted(ulong id, bool runWhileWorn)
        {
            var item = Item(id, "Hat", 1);
            item.Copy = item.Transfer = item.Modify = true;
            item.HasScript = true;
            item.RunWhileWorn = runWhileWorn;
            return item;
        }

        [UnityTest]
        public IEnumerator TheScriptEditorLoadsTheSourceAndSaveSendsInventoryScriptSet()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Scripted(5, true) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            Assert.IsNotNull(h.Session.Inventory.RowQuery(5, "inventoryHasScript"), "the row says it has a script");
            h.Session.Inventory.BeginScript(5);
            ulong seq = 0;
            yield return h.WaitFor(Kind.InventoryScriptGet, 1, m => seq = m.Seq);
            h.Server.Send(new P.ServerMessage { ReplyTo = (uint)seq, InventoryScript = new P.InventoryScript { ItemId = 5, Source = "-- hi" } });
            yield return Wait.For(() => h.Session.Inventory.ScriptLoaded, 5f, "the source");
            Assert.AreEqual("-- hi", h.Session.Inventory.ScriptSource);
            h.Session.Inventory.ScriptCode.ReplaceAll("function on_wear(who) end");
            h.Session.Inventory.SaveScript();
            yield return h.WaitFor(Kind.InventoryScriptSet, 1, m =>
            {
                Assert.AreEqual(5UL, m.InventoryScriptSet.ItemId);
                Assert.AreEqual("function on_wear(who) end", m.InventoryScriptSet.Source);
            });
        }

        [UnityTest]
        public IEnumerator TheRunsWhileWornToggleSendsItsMessage()
        {
            h.Server.Send(new P.ServerMessage { InventoryUpdated = new P.InventoryUpdated { Item = Scripted(5, true) } });
            yield return Wait.For(() => h.Session.Inventory.HasRow(5), 5f, "the row");
            ((UnityEngine.UIElements.Toggle)h.Session.Inventory.RowQuery(5, "inventoryRunWhileWorn")).value = false;
            yield return h.WaitFor(Kind.InventoryRunWhileWornSet, 1, m =>
            {
                Assert.AreEqual(5UL, m.InventoryRunWhileWornSet.ItemId);
                Assert.IsFalse(m.InventoryRunWhileWornSet.RunWhileWorn);
            });
        }
    }
}
