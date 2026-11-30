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

        [Test]
        public void FullInventoryShowsInTheCount()
        {
            Panel.SetLimits(2, 64);
            Assert.That(Panel.IsFull, Is.True);
        }
    }
}
