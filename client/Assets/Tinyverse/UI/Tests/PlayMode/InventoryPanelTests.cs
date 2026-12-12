using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    public class InventoryPanelTests : UITestBase
    {
        InventoryPanel Panel;

        [UnitySetUp]
        public IEnumerator MakePanel()
        {
            UI.ShowScreen(UIScreen.Hud);
            Panel = InventoryPanel.Create(UI);
            Panel.SetItems(new[] { new InventoryItemInfo(1, "Bench", 3), new InventoryItemInfo(2, "Lamp", 1) });
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator Remove()
        {
            Panel.Detach();
            yield return null;
        }

        [Test]
        public void OpeningAsksForTheList()
        {
            int asked = 0;
            Panel.RefreshRequested += () => asked++;
            Assert.That(Panel.IsVisible, Is.False);
            Panel.Show();
            Assert.That(asked, Is.EqualTo(1));
            Panel.Hide();
            Panel.TopBarButton.SendEvent(NavSubmit(Panel.TopBarButton));
            Assert.That(asked, Is.EqualTo(2));
            Assert.That(Panel.IsVisible, Is.True);
        }

        static UnityEngine.UIElements.NavigationSubmitEvent NavSubmit(UnityEngine.UIElements.VisualElement target)
        {
            var e = UnityEngine.UIElements.NavigationSubmitEvent.GetPooled();
            e.target = target;
            return e;
        }

        [Test]
        public void RowsShowNameAndObjectCountWithTheLimit()
        {
            Panel.SetLimits(16, 64);
            Assert.That(Panel.HasRow(1), Is.True);
            Assert.That(Panel.HasRow(2), Is.True);
            Assert.That(Panel.CountText, Is.EqualTo("2 / 16 items"));
            var texts = new List<string>();
            foreach (var l in Panel.Root.Query<UnityEngine.UIElements.Label>().ToList()) texts.Add(l.text);
            Assert.That(texts, Does.Contain("Bench"));
            Assert.That(texts, Does.Contain("3 objects"));
            Assert.That(texts, Does.Contain("1 object"));
        }

        [Test]
        public void ASearchSaysHowManyItemsItShows()
        {
            Panel.SetLimits(16, 64);
            var search = Panel.Root.Q<UnityEngine.UIElements.TextField>("inventorySearch");
            search.value = "bench";
            Assert.That(Panel.CountText, Is.EqualTo("1 of 2 shown"));
            Assert.That(Panel.HasRow(1), Is.True);
            Assert.That(Panel.HasRow(2), Is.False);
            search.value = "";
            Assert.That(Panel.CountText, Is.EqualTo("2 / 16 items"), "clearing the search gives the usual count back");
        }

        [Test]
        public void RemovingAnItemRemovesItsRow()
        {
            Panel.Remove(1);
            Assert.That(Panel.HasRow(1), Is.False);
            Assert.That(Panel.HasRow(2), Is.True);
            Assert.That(Panel.Count, Is.EqualTo(1));
        }

        [Test]
        public void PlaceRaisesTheItemId()
        {
            var got = new List<ulong>();
            Panel.PlaceRequested += got.Add;
            Click(Panel.RowButton(2, "inventoryPlace"));
            Assert.That(got, Is.EqualTo(new ulong[] { 2 }));
        }

        [Test]
        public void VisitorsGetNoPlaceButtonAndANote()
        {
            Panel.SetRole(Role.Visitor);
            Assert.That(Panel.RowButton(1, "inventoryPlace"), Is.Null);
            Assert.That(Panel.NoteText, Does.Contain("Visitors"));
            Panel.SetRole(Role.Builder);
            Assert.That(Panel.RowButton(1, "inventoryPlace"), Is.Not.Null);
            Assert.That(Panel.NoteText, Is.Empty);
        }

        [Test]
        public void RenameEditsInlineAndRaisesTheNewName()
        {
            var got = new List<(ulong, string)>();
            Panel.RenameRequested += (id, n) => got.Add((id, n));
            Click(Panel.RowButton(1, "inventoryRenameButton"));
            Assert.That(Panel.IsRenaming, Is.True);
            var field = Panel.RowRenameField(1);
            Assert.That(field, Is.Not.Null);
            field.value = "  Long bench ";
            Click(Panel.RowButton(1, "inventorySave"));
            Assert.That(got, Is.EqualTo(new[] { ((ulong)1, "Long bench") }));
            Assert.That(Panel.IsRenaming, Is.False);
        }

        [Test]
        public void DeleteAsksFirst()
        {
            var got = new List<ulong>();
            Panel.DeleteRequested += got.Add;
            Click(Panel.RowButton(2, "inventoryDelete"));
            Assert.That(UI.Confirm.IsVisible, Is.True);
            Assert.That(got, Is.Empty);
            UI.Confirm.Confirm();
            Assert.That(got, Is.EqualTo(new ulong[] { 2 }));
        }

        [Test]
        public void CancellingTheConfirmationDeletesNothing()
        {
            var got = new List<ulong>();
            Panel.DeleteRequested += got.Add;
            Click(Panel.RowButton(2, "inventoryDelete"));
            UI.Confirm.Cancel();
            Assert.That(got, Is.Empty);
        }

        [Test]
        public void TakeButtonFollowsTheAvailability()
        {
            Panel.SetTake(TakeAvailability.Available);
            Assert.That(Panel.TakeEnabled, Is.True);
            Panel.SetTake(TakeAvailability.NotYours);
            Assert.That(Panel.TakeEnabled, Is.False);
            Assert.That(Panel.TakeNote, Is.Not.Empty);
            Panel.SetTake(TakeAvailability.InventoryFull);
            Assert.That(Panel.TakeEnabled, Is.False);
        }

        [Test]
        public void TakeButtonRaisesWhenEnabled()
        {
            int n = 0;
            Panel.TakeRequested += () => n++;
            Panel.SetTake(TakeAvailability.Available);
            Click(Panel.TakeButton);
            Assert.That(n, Is.EqualTo(1));
        }

        static InventoryItemInfo Worn(ulong id, string name, WearPoint at) =>
            new InventoryItemInfo(id, name, 1, true, true, true, true, at, UnityEngine.Vector3.zero, UnityEngine.Quaternion.identity, UnityEngine.Vector3.one);

        [UnityTest]
        public IEnumerator OnTheDesktopTypingInADialogKeepsTheSearchField()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            Panel.Show();
            Panel.BeginAdjust(3);
            yield return null;
            Panel.FitField("sx").Focus();
            yield return null;
            Assert.That(Panel.IsMakingRoomForKeyboard, Is.False, "only a touchscreen has a keyboard to make room for");
            Assert.That(Panel.Root.Q("inventorySearch").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void RowsOfWornAndUnwornItemsHaveTheRightButtons()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            Assert.That(Panel.RowButton(1, "inventoryWear"), Is.Not.Null);
            Assert.That(Panel.RowButton(1, "inventoryTakeOff"), Is.Null);
            Assert.That(Panel.RowButton(1, "inventoryAdjust"), Is.Null);
            Assert.That(Panel.RowButton(3, "inventoryWear"), Is.Null);
            Assert.That(Panel.RowButton(3, "inventoryTakeOff").enabledSelf, Is.True);
            Assert.That(Panel.RowButton(3, "inventoryAdjust"), Is.Not.Null);
        }

        [Test]
        public void VisitorsCanWearButNotPlace()
        {
            Panel.SetRole(Role.Visitor);
            Assert.That(Panel.RowButton(1, "inventoryPlace"), Is.Null);
            Assert.That(Panel.RowButton(1, "inventoryWear").enabledSelf, Is.True);
        }

        [Test]
        public void WearOpensTheChooserWithTakenPointsDisabledAndSendsThePick()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            (ulong, WearPoint)? got = null;
            Panel.WearRequested += (id, p) => got = (id, p);
            Click(Panel.RowButton(1, "inventoryWear"));
            Assert.That(Panel.IsChoosingPoint, Is.True);
            Assert.That(Panel.Root.Q<Button>("inventoryWearAtHead").enabledSelf, Is.False);
            Assert.That(Panel.Root.Q<Button>("inventoryWearAtChest").enabledSelf, Is.True);
            Click(Panel.Root.Q<Button>("inventoryWearAtHead"));
            Assert.That(got, Is.Null, "a taken point does nothing");
            Click(Panel.Root.Q<Button>("inventoryWearAtLeftHand"));
            Assert.That(got, Is.EqualTo((1UL, WearPoint.LeftHand)));
            Assert.That(Panel.IsChoosingPoint, Is.False);
        }

        [Test]
        public void TakeOffRaises()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            ulong got = 0;
            Panel.TakeOffRequested += id => got = id;
            Click(Panel.RowButton(3, "inventoryTakeOff"));
            Assert.That(got, Is.EqualTo(3UL));
        }

        [Test]
        public void TheCountOfWornItemsShowsAgainstTheLimit()
        {
            Assert.That(Panel.WornText, Is.EqualTo("0 worn"));
            Panel.SetWornLimit(3);
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            Assert.That(Panel.WornText, Is.EqualTo("1 of 3 worn"));
            Panel.AddOrUpdate(Worn(4, "Cape", WearPoint.Back));
            Panel.AddOrUpdate(Worn(5, "Bag", WearPoint.Chest));
            Assert.That(Panel.WornText, Is.EqualTo("3 of 3 worn"));
            Assert.That(Panel.RowButton(1, "inventoryWear").enabledSelf, Is.False, "at the limit");
        }

        [UnityTest]
        public IEnumerator TheScriptEditorIsTallEnoughForManyLines()
        {
            UI.ShowScreen(UIScreen.Hud);
            Panel.Show();
            // An unworn item the user made: its script can be edited.
            Panel.AddOrUpdate(new InventoryItemInfo(4, "Hat", 1, true, true, true, true, WearPoint.None,
                UnityEngine.Vector3.zero, UnityEngine.Quaternion.identity, UnityEngine.Vector3.one));
            Panel.BeginScript(4);
            var field = Panel.Root.Q<TextField>("scriptEditor");
            Assert.That(field, Is.Not.Null, "the script editor is open");
            // Layout runs a few frames after the element is shown. NaN until then.
            for (int i = 0; i < 30 && !(field.resolvedStyle.height > 0f); i++) yield return null;
            Assert.That(field.resolvedStyle.height, Is.GreaterThan(150f), "room for many lines, not only one");
        }

        [Test]
        public void AdjustShowsNoNoteUntilAValueIsWrong()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            int sent = 0;
            Panel.FitRequested += (id, p, r, s) => sent++;
            Click(Panel.RowButton(3, "inventoryAdjust"));
            var note = Panel.Root.Q<Label>("inventoryFitError");
            Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None), "no empty red bar on open");
            Panel.FitField("px").value = "5";
            Click(Panel.Root.Q<Button>("inventoryFitSave"));
            Assert.That(sent, Is.EqualTo(0), "out of range is not sent");
            Assert.That(Panel.IsAdjusting, Is.True, "the dialog stays open");
            Assert.That(Panel.FitErrorText, Does.Contain("Position"));
            Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Panel.FitField("px").value, Is.EqualTo("5"), "what was typed stays");
        }

        [Test]
        public void AdjustSendsTheFieldsAndAWrongNumberKeepsItOpen()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            (ulong, UnityEngine.Vector3, UnityEngine.Quaternion, UnityEngine.Vector3)? got = null;
            Panel.FitRequested += (id, p, r, s) => got = (id, p, r, s);
            Click(Panel.RowButton(3, "inventoryAdjust"));
            Assert.That(Panel.IsAdjusting, Is.True);
            Assert.That(Panel.FitField("sx").value, Is.EqualTo("1"));
            Panel.FitField("py").value = "0.25";
            Panel.FitField("ry").value = "90";
            Panel.FitField("sz").value = "oops";
            Click(Panel.Root.Q<Button>("inventoryFitSave"));
            Assert.That(got, Is.Null);
            Assert.That(Panel.IsAdjusting, Is.True);
            Assert.That(Panel.FitErrorText, Is.Not.Empty);
            Assert.That(Panel.FitField("py").value, Is.EqualTo("0.25"), "what was typed stays");
            Panel.FitField("sz").value = "2";
            Click(Panel.Root.Q<Button>("inventoryFitSave"));
            Assert.That(got.HasValue, Is.True);
            Assert.That(got.Value.Item1, Is.EqualTo(3UL));
            Assert.That(got.Value.Item2, Is.EqualTo(new UnityEngine.Vector3(0f, 0.25f, 0f)));
            Assert.That(UnityEngine.Quaternion.Angle(UnityEngine.Quaternion.Euler(0f, 90f, 0f), got.Value.Item3), Is.LessThan(1e-3f));
            Assert.That(got.Value.Item4, Is.EqualTo(new UnityEngine.Vector3(1f, 1f, 2f)));
            Assert.That(Panel.IsAdjusting, Is.False);
        }

        [Test]
        public void AdjustCancelSendsNothing()
        {
            Panel.AddOrUpdate(Worn(3, "Hat", WearPoint.Head));
            bool sent = false;
            Panel.FitRequested += (a, b, c, d) => sent = true;
            Click(Panel.RowButton(3, "inventoryAdjust"));
            Click(Panel.Root.Q<Button>("inventoryFitCancel"));
            Assert.That(Panel.IsAdjusting, Is.False);
            Assert.That(sent, Is.False);
        }

        [Test]
        public void FullInventoryShowsInTheCount()
        {
            Panel.SetLimits(2, 64);
            Assert.That(Panel.IsFull, Is.True);
        }
    }
}
