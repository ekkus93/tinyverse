using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.UI.Tests
{
    public class InventoryRulesTests
    {
        [Test]
        public void NameMatches_IsAPartMatchIgnoringCaseAndEdgeSpaces()
        {
            Assert.IsTrue(InventoryRules.NameMatches("Blue Box 12", "blue"));
            Assert.IsTrue(InventoryRules.NameMatches("Blue Box 12", "BOX 1"));
            Assert.IsTrue(InventoryRules.NameMatches("Blue Box 12", "  12  "));
            Assert.IsFalse(InventoryRules.NameMatches("Blue Box 12", "red"));
            Assert.IsFalse(InventoryRules.NameMatches("Blue Box 12", "blue box 13"));
        }

        [Test]
        public void NameMatches_ABlankSearchMatchesEverything()
        {
            Assert.IsTrue(InventoryRules.NameMatches("anything", ""));
            Assert.IsTrue(InventoryRules.NameMatches("anything", "   "));
            Assert.IsTrue(InventoryRules.NameMatches("anything", null));
            Assert.IsTrue(InventoryRules.NameMatches(null, ""));
        }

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
        public void CountLineSaysHowManyASearchShows()
        {
            Assert.That(InventoryRules.CountLabel(5, 200, "", 5), Is.EqualTo("5 / 200 items"), "no search: the usual count");
            Assert.That(InventoryRules.CountLabel(5, 200, "   ", 5), Is.EqualTo("5 / 200 items"), "a blank search is no search");
            Assert.That(InventoryRules.CountLabel(5, 200, "ha", 2), Is.EqualTo("2 of 5 shown"));
            Assert.That(InventoryRules.CountLabel(5, 200, "zzz", 0), Is.EqualTo("0 of 5 shown"));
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

        static InventoryItemInfo Worn(ulong id, WearPoint at) =>
            new InventoryItemInfo(id, "i" + id, 1, true, true, true, true, at, Vector3.zero, Quaternion.identity, Vector3.one);

        [Test]
        public void TheChooserDisablesThePointsAlreadyTaken()
        {
            var taken = InventoryRules.TakenPoints(new[] { Worn(1, WearPoint.Head), Worn(2, WearPoint.None), Worn(3, WearPoint.Back) });
            Assert.That(taken, Is.EquivalentTo(new[] { WearPoint.Head, WearPoint.Back }));
            Assert.That(InventoryRules.TakenPoints(null), Is.Empty);
            Assert.That(InventoryRules.WearPoints, Is.EqualTo(new[] { WearPoint.Head, WearPoint.LeftHand, WearPoint.RightHand, WearPoint.Back, WearPoint.Chest }));
            Assert.That(InventoryRules.PointName(WearPoint.LeftHand), Is.EqualTo("Left hand"));
        }

        [Test]
        public void ARowOffersWearWhenNotWornAndTakeOffAndAdjustWhenWorn()
        {
            var off = InventoryRules.RowWearButtons(false, 1, 4, 4);
            Assert.That(off.ShowWear && off.WearEnabled && !off.ShowTakeOff && !off.ShowAdjust, Is.True);
            var on = InventoryRules.RowWearButtons(true, 1, 4, 4);
            Assert.That(!on.ShowWear && on.ShowTakeOff && on.ShowAdjust, Is.True);
        }

        [Test]
        public void WearIsOffAtTheLimitOrWithNoFreePointButTakeOffStaysOn()
        {
            Assert.That(InventoryRules.RowWearButtons(false, 4, 4, 1).WearEnabled, Is.False);
            Assert.That(InventoryRules.RowWearButtons(false, 1, 4, 0).WearEnabled, Is.False);
            Assert.That(InventoryRules.RowWearButtons(false, 9, 0, 3).WearEnabled, Is.True, "no limit announced");
            Assert.That(InventoryRules.RowWearButtons(true, 4, 4, 0).ShowTakeOff, Is.True);
            Assert.That(InventoryRules.WearBlockedText(4, 4, 1), Does.Contain("as many"));
            Assert.That(InventoryRules.WearBlockedText(1, 4, 0), Does.Contain("taken"));
        }

        [Test]
        public void TheLimitText()
        {
            Assert.That(InventoryRules.WornText(2, 4), Is.EqualTo("2 of 4 worn"));
            Assert.That(InventoryRules.WornText(0, 4), Is.EqualTo("0 of 4 worn"));
            Assert.That(InventoryRules.WornText(2, 0), Is.EqualTo("2 worn"));
            Assert.That(InventoryRules.WornCount(new[] { Worn(1, WearPoint.Head), Worn(2, WearPoint.None) }), Is.EqualTo(1));
        }

        [Test]
        public void TheFitFieldsParseAndRoundTrip()
        {
            Assert.That(InventoryRules.TryParseFit(new[] { "0.1", "-0,2", " 0 ", "0", "90", "0", "1", "2", "0.5" }, out var v), Is.True);
            Assert.That(v.Position, Is.EqualTo(new Vector3(0.1f, -0.2f, 0f)));
            Assert.That(v.EulerDegrees, Is.EqualTo(new Vector3(0f, 90f, 0f)));
            Assert.That(v.Scale, Is.EqualTo(new Vector3(1f, 2f, 0.5f)));
            Assert.That(Quaternion.Angle(Quaternion.Euler(0f, 90f, 0f), v.Rotation), Is.LessThan(1e-3f));
            Assert.That(InventoryRules.TryParseFit(new[] { "x", "0", "0", "0", "0", "0", "1", "1", "1" }, out _), Is.False);
            Assert.That(InventoryRules.TryParseFit(new[] { "NaN", "0", "0", "0", "0", "0", "1", "1", "1" }, out _), Is.False);
            Assert.That(InventoryRules.TryParseFit(new[] { "0", "0" }, out _), Is.False);
        }

        [Test]
        public void AFitOutsideTheLimitsGivesANote()
        {
            Assert.That(InventoryRules.FitRangeProblem(new FitValues { Position = new Vector3(1f, -1f, 0f), Scale = Vector3.one }), Is.Null, "the edges are allowed");
            Assert.That(InventoryRules.FitRangeProblem(new FitValues { Position = new Vector3(5f, 0f, 0f), Scale = Vector3.one }), Does.Contain("Position"));
            Assert.That(InventoryRules.FitRangeProblem(new FitValues { Position = new Vector3(0f, 0f, -1.5f), Scale = Vector3.one }), Does.Contain("Position"));
            Assert.That(InventoryRules.FitRangeProblem(new FitValues { Scale = new Vector3(1f, 0.001f, 1f) }), Does.Contain("Size"));
            Assert.That(InventoryRules.FitRangeProblem(new FitValues { Scale = new Vector3(65f, 1f, 1f) }), Does.Contain("Size"));
            Assert.That(InventoryRules.FitRangeProblem(new FitValues { EulerDegrees = new Vector3(0f, 720f, 0f), Scale = Vector3.one }), Is.Null, "rotation is any angle");
        }

        [Test]
        public void TheFitFieldsStartFromTheItemsFit()
        {
            var item = new InventoryItemInfo(1, "a", 1, true, true, true, true, WearPoint.Head, new Vector3(0.1f, 0f, 0f), Quaternion.Euler(0f, 270f, 0f), new Vector3(2f, 2f, 2f));
            var v = FitValues.Of(item);
            Assert.That(v.Position.x, Is.EqualTo(0.1f));
            Assert.That(v.EulerDegrees.y, Is.EqualTo(-90f).Within(0.05f), "angles are shown in -180..180");
            Assert.That(v.Scale, Is.EqualTo(new Vector3(2f, 2f, 2f)));
            var unset = new InventoryItemInfo(1, "a", 1, true, true, true, true, WearPoint.Head, Vector3.zero, new Quaternion(0, 0, 0, 0), Vector3.zero);
            Assert.That(FitValues.Of(unset).Scale, Is.EqualTo(Vector3.one));
            Assert.That(InventoryRules.FieldText(0.5f), Is.EqualTo("0.5"));
            Assert.That(InventoryRules.FieldText(1f), Is.EqualTo("1"));
        }

        [Test]
        public void ScriptButtonNeedsTheRightAndAnItemThatIsNotWorn()
        {
            Assert.That(InventoryRules.CanEditScript(true, false, false), Is.True, "the creator needs no modify");
            Assert.That(InventoryRules.CanEditScript(false, true, false), Is.True);
            Assert.That(InventoryRules.CanEditScript(false, false, false), Is.False);
            Assert.That(InventoryRules.CanEditScript(true, true, true), Is.False, "not while worn");
            Assert.That(InventoryRules.ScriptBlockedText(true, true, true), Is.EqualTo(InventoryRules.ScriptWornText));
            Assert.That(InventoryRules.ScriptBlockedText(false, false, false), Is.EqualTo(InventoryRules.ScriptModifyText));
            Assert.That(InventoryRules.ScriptBlockedText(false, false, true), Is.EqualTo(InventoryRules.ScriptWornText), "worn is said first");
            Assert.That(InventoryRules.ScriptBlockedText(true, false, false), Is.EqualTo(""));
        }

        [Test]
        public void RunsWhileWornShowsForScriptedItemsAndNeedsTheRight()
        {
            Assert.That(InventoryRules.ShowRunWhileWorn(true), Is.True);
            Assert.That(InventoryRules.ShowRunWhileWorn(false), Is.False);
            Assert.That(InventoryRules.CanSetRunWhileWorn(true, false), Is.True);
            Assert.That(InventoryRules.CanSetRunWhileWorn(false, true), Is.True);
            Assert.That(InventoryRules.CanSetRunWhileWorn(false, false), Is.False);
        }

        [Test]
        public void TheWorldSwitchTextComesBeforeTheRightsText()
        {
            Assert.That(InventoryRules.RunWhileWornNote(false, true, true), Is.EqualTo(InventoryRules.WornScriptsOffText));
            Assert.That(InventoryRules.RunWhileWornNote(false, false, false), Is.EqualTo(InventoryRules.WornScriptsOffText));
            Assert.That(InventoryRules.RunWhileWornNote(true, false, false), Is.EqualTo(InventoryRules.ScriptModifyText));
            Assert.That(InventoryRules.RunWhileWornNote(true, true, false), Is.EqualTo(""));
            StringAssert.Contains("switched off", InventoryRules.WornScriptsOffText);
        }
    }
}
