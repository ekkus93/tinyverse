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
    }
}
