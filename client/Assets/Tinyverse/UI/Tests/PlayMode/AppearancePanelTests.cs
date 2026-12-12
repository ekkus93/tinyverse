using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    public class AppearancePanelTests : UITestBase
    {
        AppearancePanel panel;
        readonly List<AppearanceChoice> changed = new List<AppearanceChoice>();
        readonly List<AppearanceChoice> saved = new List<AppearanceChoice>();
        readonly List<AppearanceChoice> cancelled = new List<AppearanceChoice>();
        int openRequests;

        static readonly AppearanceChoice Start = new AppearanceChoice
        {
            BodyPreset = "masculine",
            HairStyle = "short",
            Skin = AppearancePanel.SkinTones[2],
            Hair = AppearancePanel.HairColors[1],
            Top = AppearancePanel.ClothColors[4],
            Bottom = AppearancePanel.ClothColors[3],
        };

        [UnitySetUp]
        public IEnumerator Attach()
        {
            changed.Clear();
            saved.Clear();
            cancelled.Clear();
            openRequests = 0;
            panel = AppearancePanel.Attach(UI);
            panel.SetOptions(
                new[] { new AppearanceOption("masculine", "Masculine"), new AppearanceOption("feminine", "Feminine") },
                new[] { new AppearanceOption("short", "Short"), new AppearanceOption("long", "Long"), new AppearanceOption("bald", "Bald") });
            panel.OutfitOptions = body => body == "feminine"
                ? new[] { new AppearanceOption("", "Casual"), new AppearanceOption("shorts", "Shorts"), new AppearanceOption("formal", "Blouse and skirt") }
                : new[] { new AppearanceOption("", "Casual"), new AppearanceOption("sweater", "Long sleeves"), new AppearanceOption("formal", "Formal") };
            panel.Changed += changed.Add;
            panel.Saved += saved.Add;
            panel.Cancelled += cancelled.Add;
            panel.OpenRequested += () => openRequests++;
            UI.ShowScreen(UIScreen.Hud);
            yield return null;
        }

        [UnityTest]
        public IEnumerator OnAShortPhoneSheetTheTitleIsNotSqueezedOverTheChoices()
        {
            // A 1600x720 phone at 280 dpi with touchscreen controls: the sheet is short and the chips are tall.
            UIDensity.DpiOverride = 280f;
            try
            {
                UI.InputMode = UIInputMode.Touchscreen;
                panel.Open(Start);
                for (int i = 0; i < 4; i++) yield return null;
                Assert.That(UI.IsSheetLayout, Is.True);
                var title = panel.Root.Q<Label>(className: "tv-title");
                var firstSection = panel.Root.Q<ScrollView>("appearanceScroll").contentViewport;
                Assert.That(title.worldBound.height, Is.GreaterThanOrEqualTo(title.resolvedStyle.fontSize), "the title keeps its height");
                Assert.That(title.worldBound.yMax, Is.LessThanOrEqualTo(firstSection.worldBound.yMin + 0.5f), "and ends above the choices");
            }
            finally
            {
                UIDensity.DpiOverride = 0f;
            }
        }

        [UnityTest]
        public IEnumerator OnAPhoneCancelAndDoneStayWholeAndClearOfTheFields()
        {
            // The same short phone sheet. The Cancel/Done row must keep its height: squeezed, its buttons spilled out
            // of it, cut off at the screen's bottom edge and, above a keyboard, over the field being typed in.
            UIDensity.DpiOverride = 280f;
            try
            {
                UI.InputMode = UIInputMode.Touchscreen;
                panel.Open(Start);
                for (int i = 0; i < 4; i++) yield return null;
                Assert.That(UI.IsSheetLayout, Is.True);
                var scroll = panel.Root.Q<ScrollView>("appearanceScroll");
                var done = panel.Root.Q<Button>("appearanceDone");
                var cancel = panel.Root.Q<Button>("appearanceCancel");
                AssertFooterWhole(scroll, done, cancel, "on a phone");

                // A landscape phone's keyboard can cover two thirds of the screen.
                float covered = Screen.height * 0.65f;
                UI.KeyboardCoverProvider = () => covered;
                var field = panel.Root.Q<TextField>("appearanceBottomHex");
                field.Focus();
                for (int i = 0; i < 4; i++) yield return null;
                yield return new WaitForSecondsRealtime(0.8f);
                for (int i = 0; i < 2; i++) yield return null;
                // Too short for the row: the title and Cancel/Done step aside while typing, and the field has the room.
                Assert.That(panel.IsMakingRoomForKeyboard, Is.True);
                Assert.That(done.parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "Cancel and Done step aside");
                float keyboardTop = UIDensity.KeyboardTop(Screen.height, covered, UI.PanelSettings.scale);
                var view = scroll.contentViewport.worldBound;
                Assert.That(field.worldBound.yMax, Is.LessThanOrEqualTo(keyboardTop + 0.5f), "the trousers field clears the keyboard");
                Assert.That(field.worldBound.yMin, Is.GreaterThanOrEqualTo(view.yMin - 0.5f), "and is inside the view");
                Assert.That(field.worldBound.yMax, Is.LessThanOrEqualTo(view.yMax + 0.5f), "and is not cut off below");

                field.Blur();
                UI.KeyboardCoverProvider = () => 0f;
                for (int i = 0; i < 4; i++) yield return null;
                Assert.That(panel.IsMakingRoomForKeyboard, Is.False);
                AssertFooterWhole(scroll, done, cancel, "after the keyboard closes");
            }
            finally
            {
                UI.KeyboardCoverProvider = () => 0f;
                UIDensity.DpiOverride = 0f;
            }
        }

        [UnityTest]
        public IEnumerator OnTheDesktopTypingAColourKeepsCancelAndDone()
        {
            panel.Open(Start);
            for (int i = 0; i < 3; i++) yield return null;
            panel.TopHexField.Focus();
            for (int i = 0; i < 3; i++) yield return null;
            Assert.That(panel.IsMakingRoomForKeyboard, Is.False);
            Assert.That(panel.Root.Q<Button>("appearanceDone").parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            panel.TopHexField.Blur();
        }

        void AssertFooterWhole(ScrollView scroll, Button done, Button cancel, string when)
        {
            var sheet = panel.Root.worldBound;
            float screenBottom = UI.RootElement.worldBound.yMax;
            foreach (var b in new[] { done, cancel })
            {
                Assert.That(b.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.worldBound.yMax - 0.5f), $"{when}: {b.text} lies below the choices");
                Assert.That(b.worldBound.yMax, Is.LessThanOrEqualTo(sheet.yMax + 0.5f), $"{when}: {b.text} ends inside the sheet");
                Assert.That(b.worldBound.yMax, Is.LessThanOrEqualTo(screenBottom + 0.5f), $"{when}: {b.text} ends on the screen");
            }
            var footer = done.parent;
            Assert.That(footer.worldBound.height, Is.GreaterThanOrEqualTo(done.worldBound.height - 0.5f), $"{when}: the row is as tall as Done");
        }

        [UnityTest]
        public IEnumerator MenuButtonRequestsTheEditor()
        {
            Assert.That(panel.IsVisible, Is.False);
            UI.OpenMenu();
            yield return null;
            Assert.That(panel.MenuButton.panel, Is.Not.Null, "the button is in the menu");
            Assert.That(UI.Menu.Root.Q<Button>("menuAppearance"), Is.SameAs(panel.MenuButton));
            Click(panel.MenuButton);
            Assert.That(openRequests, Is.EqualTo(1));
            Assert.That(UI.Menu.IsVisible, Is.False, "the menu closes");
        }

        [UnityTest]
        public IEnumerator EditsPreviewLiveAndDoneSaves()
        {
            panel.Open(Start);
            yield return null;
            Assert.That(Shown(panel.Root), Is.True);
            Assert.That(panel.BodyOptionCount, Is.EqualTo(2));
            Assert.That(panel.HairOptionCount, Is.EqualTo(3));

            panel.PickBody("feminine");
            panel.PickHairStyle("long");
            panel.PickSkin(7);
            panel.PickHairColor(5);
            panel.PickTop(10);
            panel.PickBottom(0);
            Assert.That(changed.Count, Is.EqualTo(6), "every pick previews");
            var last = changed[changed.Count - 1];
            Assert.That(last.BodyPreset, Is.EqualTo("feminine"));
            Assert.That(last.HairStyle, Is.EqualTo("long"));
            Assert.That(last.Skin, Is.EqualTo(AppearancePanel.SkinTones[7]));
            Assert.That(last.Hair, Is.EqualTo(AppearancePanel.HairColors[5]));
            Assert.That(last.Top, Is.EqualTo(AppearancePanel.ClothColors[10]));
            Assert.That(last.Bottom, Is.EqualTo(AppearancePanel.ClothColors[0]));
            Assert.That(saved, Is.Empty, "nothing is kept before Done");

            Click(UIUtil.Require<Button>(panel.Root, "appearanceDone"));
            Assert.That(panel.IsVisible, Is.False);
            Assert.That(saved.Count, Is.EqualTo(1));
            Assert.That(saved[0].BodyPreset, Is.EqualTo("feminine"));
            Assert.That(saved[0].Top, Is.EqualTo(AppearancePanel.ClothColors[10]));
        }

        [UnityTest]
        public IEnumerator TheOutfitRowFollowsTheBody_AndAnOutfitTheNewBodyLacksFallsBackToTheDefault()
        {
            panel.Open(Start);
            yield return null;
            Assert.That(panel.OutfitRowShown, Is.True);
            Assert.That(panel.OutfitOptionCount, Is.EqualTo(3));
            Assert.That(UIUtil.Require<Button>(panel.Root, "appearanceOutfit-default").ClassListContains("tv-toggle-button--on"), Is.True, "no outfit chosen: the default is marked");

            panel.PickOutfit("sweater");
            Assert.That(panel.Choice.Outfit, Is.EqualTo("sweater"));
            Assert.That(changed[changed.Count - 1].Outfit, Is.EqualTo("sweater"), "previewed");
            Assert.That(UIUtil.Require<Button>(panel.Root, "appearanceOutfit-sweater").ClassListContains("tv-toggle-button--on"), Is.True);
            Assert.That(UIUtil.Require<Button>(panel.Root, "appearanceOutfit-default").ClassListContains("tv-toggle-button--on"), Is.False);

            panel.PickBody("feminine");
            Assert.That(panel.Choice.Outfit, Is.EqualTo(""), "the feminine bodies have no sweater");
            Assert.That(changed[changed.Count - 1].Outfit, Is.EqualTo(""), "and the preview says so");
            Assert.That(UIUtil.Require<Button>(panel.Root, "appearanceOutfit-shorts"), Is.Not.Null, "their own outfits are listed");
            panel.PickOutfit("formal");
            panel.PickBody("masculine");
            Assert.That(panel.Choice.Outfit, Is.EqualTo("formal"), "an outfit both bodies have stays");

            Click(UIUtil.Require<Button>(panel.Root, "appearanceDone"));
            Assert.That(saved[0].Outfit, Is.EqualTo("formal"));
        }

        [UnityTest]
        public IEnumerator CancelAndEscapeRestoreTheOriginal()
        {
            panel.Open(Start);
            panel.PickBody("feminine");
            Click(UIUtil.Require<Button>(panel.Root, "appearanceCancel"));
            Assert.That(cancelled.Count, Is.EqualTo(1));
            Assert.That(cancelled[0].BodyPreset, Is.EqualTo("masculine"));
            Assert.That(panel.Choice.BodyPreset, Is.EqualTo("masculine"));

            panel.Open(Start);
            panel.PickTop(1);
            yield return null;
            UI.HandleEscape(); // opens the menu, which cancels the editor
            Assert.That(panel.IsVisible, Is.False);
            Assert.That(cancelled.Count, Is.EqualTo(2));

            panel.Open(Start);
            UI.ShowScreen(UIScreen.Connect); // leaving the world
            Assert.That(panel.IsVisible, Is.False);
            Assert.That(cancelled.Count, Is.EqualTo(3));
            Assert.That(saved, Is.Empty);
        }

        [UnityTest]
        public IEnumerator HexFieldSetsACustomColour()
        {
            panel.Open(Start);
            yield return null;
            var field = panel.TopHexField;
            Assert.That(field.value, Is.EqualTo(ColorMath.ToHex(Start.Top)));
            field.value = "#123456";
            PressKey(field, KeyCode.Return);
            Assert.That(ColorMath.ToHex(panel.Choice.Top), Is.EqualTo("#123456"));
            Assert.That(changed.Count, Is.EqualTo(1));
            field.value = "nonsense";
            PressKey(field, KeyCode.Return);
            Assert.That(ColorMath.ToHex(panel.Choice.Top), Is.EqualTo("#123456"), "invalid text is ignored");
            Assert.That(field.value, Is.EqualTo("#123456"));
        }

        [UnityTest]
        public IEnumerator FitsOnA720pScreen()
        {
            panel.Open(Start);
            for (int i = 0; i < 3; i++) yield return null;
            var bounds = panel.Root.worldBound;
            var root = UI.RootElement.worldBound;
            Assert.That(bounds.width, Is.GreaterThan(100f));
            Assert.That(bounds.xMax, Is.LessThanOrEqualTo(root.xMax + 0.5f));
            Assert.That(bounds.yMax, Is.LessThanOrEqualTo(root.yMax + 0.5f));
            Assert.That(bounds.yMin, Is.GreaterThanOrEqualTo(root.yMin - 0.5f));
        }
    }
}
