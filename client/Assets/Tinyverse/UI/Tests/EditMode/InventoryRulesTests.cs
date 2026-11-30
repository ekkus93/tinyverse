using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.UI.Tests
{
    public class InventoryRulesTests
    {
        [Test]
        public void ModelKeepsItemsSortedByNameThenId()
        {
            var m = new InventoryModel();
            m.SetItems(new[]
            {
                new InventoryItemInfo(3, "tree", 4),
                new InventoryItemInfo(1, "Bench", 1),
                new InventoryItemInfo(2, "bench", 2),
            });
            var names = m.Sorted();
            Assert.That(names[0].Id, Is.EqualTo(1UL));
            Assert.That(names[1].Id, Is.EqualTo(2UL));
            Assert.That(names[2].Id, Is.EqualTo(3UL));
        }

        [Test]
        public void AddOrUpdateReplacesById()
        {
            var m = new InventoryModel();
            m.AddOrUpdate(new InventoryItemInfo(1, "a", 1));
            m.AddOrUpdate(new InventoryItemInfo(1, "b", 2));
            Assert.That(m.Count, Is.EqualTo(1));
            Assert.That(m.TryGet(1, out var i) && i.Name == "b" && i.ObjectCount == 2);
        }

        [Test]
        public void RemoveReportsWhetherItWasThere()
        {
            var m = new InventoryModel();
            m.AddOrUpdate(new InventoryItemInfo(1, "a", 1));
            Assert.That(m.Remove(1), Is.True);
            Assert.That(m.Remove(1), Is.False);
            Assert.That(m.Count, Is.EqualTo(0));
        }

        [Test]
        public void SetItemsReplacesEverything()
        {
            var m = new InventoryModel();
            m.AddOrUpdate(new InventoryItemInfo(9, "old", 1));
            m.SetItems(new[] { new InventoryItemInfo(1, "new", 1) });
            Assert.That(m.Count, Is.EqualTo(1));
            Assert.That(m.TryGet(9, out _), Is.False);
        }

        [Test]
        public void RowAndCountText()
        {
            Assert.That(InventoryRules.ObjectsText(1), Is.EqualTo("1 object"));
            Assert.That(InventoryRules.ObjectsText(5), Is.EqualTo("5 objects"));
            Assert.That(InventoryRules.CountText(3, 200), Is.EqualTo("3 / 200 items"));
            Assert.That(InventoryRules.CountText(3, 0), Is.EqualTo("3 items"), "no limit announced");
        }

        [Test]
        public void LimitCheck()
        {
            Assert.That(InventoryRules.IsFull(15, 16), Is.False);
            Assert.That(InventoryRules.IsFull(16, 16), Is.True);
            Assert.That(InventoryRules.IsFull(99, 0), Is.False, "no limit announced");
        }

        [Test]
        public void VisitorsCannotPlace()
        {
            Assert.That(InventoryRules.CanPlace(Role.Visitor), Is.False);
            Assert.That(InventoryRules.CanPlace(Role.Builder), Is.True);
            Assert.That(InventoryRules.CanPlace(Role.Owner), Is.True);
        }

        [Test]
        public void TakeNeedsCreatorOrOwner()
        {
            Assert.That(InventoryRules.CanTakeObject(Role.Builder, "me", "me"), Is.True);
            Assert.That(InventoryRules.CanTakeObject(Role.Builder, "me", "you"), Is.False);
            Assert.That(InventoryRules.CanTakeObject(Role.Owner, "me", "you"), Is.True);
            Assert.That(InventoryRules.CanTakeObject(Role.Builder, "", ""), Is.False);
        }

        [Test]
        public void TakeStatePicksTheFirstReason()
        {
            Assert.That(InventoryRules.TakeState(false, true, false, false), Is.EqualTo(TakeAvailability.NothingSelected));
            Assert.That(InventoryRules.TakeState(true, false, true, true), Is.EqualTo(TakeAvailability.NotYours));
            Assert.That(InventoryRules.TakeState(true, true, true, true), Is.EqualTo(TakeAvailability.Scripted));
            Assert.That(InventoryRules.TakeState(true, true, false, true), Is.EqualTo(TakeAvailability.InventoryFull));
            Assert.That(InventoryRules.TakeState(true, true, false, false), Is.EqualTo(TakeAvailability.Available));
            Assert.That(InventoryRules.TakeText(TakeAvailability.InventoryFull), Is.Not.Empty);
        }

        [Test]
        public void RenameTrimsCutsAndIgnoresNoChange()
        {
            Assert.That(InventoryRules.RenameTo("a", "  b  ", 64), Is.EqualTo("b"));
            Assert.That(InventoryRules.RenameTo("a", "abcdef", 3), Is.EqualTo("abc"));
            Assert.That(InventoryRules.RenameTo("a", "a", 64), Is.Null);
            Assert.That(InventoryRules.RenameTo("a", "   ", 64), Is.Null);
            Assert.That(InventoryRules.RenameTo("a", null, 64), Is.Null);
        }

        [Test]
        public void PointInFrontIsFlatAndAtTheDistance()
        {
            var p = InventoryRules.PointInFront(new Vector3(1, 5, 1), new Vector3(0, 0.7f, 1), 2f);
            Assert.That(p.x, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(p.y, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(p.z, Is.EqualTo(3f).Within(1e-4f));
            var up = InventoryRules.PointInFront(Vector3.zero, Vector3.up, 2f);
            Assert.That(up.magnitude, Is.EqualTo(2f).Within(1e-4f), "straight up falls back to a direction");
        }

        [Test]
        public void FlagsReadInPlainWords()
        {
            Assert.That(InventoryRules.FlagsText(true, true, true), Is.EqualTo("can copy, can give, can change"));
            Assert.That(InventoryRules.FlagsText(false, false, false), Is.EqualTo("can't copy, can't give, can't change"));
            Assert.That(InventoryRules.FlagsText(true, false, true), Is.EqualTo("can copy, can't give, can change"));
        }

        [Test]
        public void RightsTextSaysWhetherYouMadeIt()
        {
            var mine = new InventoryItemInfo(1, "a", 1, true, true, false, true);
            var theirs = new InventoryItemInfo(2, "b", 1, false, false, true, true);
            Assert.That(InventoryRules.RightsText(mine), Does.StartWith("You made this"));
            Assert.That(InventoryRules.RightsText(mine), Does.Contain("can't give"));
            Assert.That(InventoryRules.RightsText(theirs), Is.EqualTo("You can't copy, can give, can change"));
        }

        [Test]
        public void GiveShowsForTheCreatorAndForTransferOnly()
        {
            Assert.That(InventoryRules.CanGive(true, false), Is.True);
            Assert.That(InventoryRules.CanGive(false, true), Is.True);
            Assert.That(InventoryRules.CanGive(false, false), Is.False);
        }

        [Test]
        public void SetRightsIsForTheCreatorOnly()
        {
            Assert.That(InventoryRules.CanSetRights(true), Is.True);
            Assert.That(InventoryRules.CanSetRights(false), Is.False);
        }

        [Test]
        public void RenameNeedsModifyUnlessCreator()
        {
            Assert.That(InventoryRules.CanRename(false, false), Is.False);
            Assert.That(InventoryRules.CanRename(false, true), Is.True);
            Assert.That(InventoryRules.CanRename(true, false), Is.True);
        }

        [Test]
        public void PlaceNoteOnlyWhenPlacingMovesTheItem()
        {
            Assert.That(InventoryRules.PlaceNote(false, false), Does.Contain("moves it out"));
            Assert.That(InventoryRules.PlaceNote(false, true), Is.Empty);
            Assert.That(InventoryRules.PlaceNote(true, false), Is.Empty, "the creator keeps a copy");
        }

        [Test]
        public void GiveTargetsExcludeYourselfAndSortByName()
        {
            var list = InventoryRules.GiveTargets(new[]
            {
                new PersonInfo(1, "u1", "Zed", false, Role.Builder, false),
                new PersonInfo(2, "u2", "me", false, Role.Owner, true),
                new PersonInfo(3, "u3", "amy", true, Role.Visitor, false),
            });
            Assert.That(list.Count, Is.EqualTo(2));
            Assert.That(list[0].AvatarId, Is.EqualTo(3UL));
            Assert.That(list[1].AvatarId, Is.EqualTo(1UL));
            Assert.That(InventoryRules.GiveTargets(null), Is.Empty);
        }
    }
}
