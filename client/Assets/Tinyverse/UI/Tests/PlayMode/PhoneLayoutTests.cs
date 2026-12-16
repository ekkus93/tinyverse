using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>The UI on a phone (SPEC_ANDROID 4.1, 4.3 and 6): input mode, touch targets, safe area, sheets, shortcut row, keyboard.</summary>
    public class PhoneLayoutTests : UITestBase
    {
        [TearDown]
        public void ResetOverrides()
        {
            UIDensity.DpiOverride = 0f;
            UIDensity.SafeAreaOverride = null;
        }

        static IEnumerator Frames(int n = 3)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        /// <summary>Lets the theme's 0.12 s button transitions (and the chat's 0.6 s fade) finish.</summary>
        static IEnumerator Settle()
        {
            yield return Frames(2);
            yield return new WaitForSecondsRealtime(0.8f);
            yield return Frames(2);
        }

        [Test]
        public void TheDesktopStartsInDesktopMode()
        {
            Assert.That(UI.InputMode, Is.EqualTo(UIInputMode.Desktop));
            Assert.That(UI.RootElement.ClassListContains("tv-desktop"), Is.True);
            Assert.That(UI.RootElement.ClassListContains("tv-touch"), Is.False);
        }

        [Test]
        public void TheInputModeSwitchSetsClassesAndRaisesOnce()
        {
            var seen = new List<UIInputMode>();
            UI.InputModeChanged += seen.Add;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.InputMode = UIInputMode.Touchscreen;
            Assert.That(seen, Is.EqualTo(new[] { UIInputMode.Touchscreen }));
            Assert.That(UI.IsTouchscreen, Is.True);
            Assert.That(UI.RootElement.ClassListContains("tv-touch"), Is.True);
            Assert.That(UI.RootElement.ClassListContains("tv-desktop"), Is.False);
            UI.InputMode = UIInputMode.Desktop;
            Assert.That(seen, Is.EqualTo(new[] { UIInputMode.Touchscreen, UIInputMode.Desktop }));
            Assert.That(UI.RootElement.ClassListContains("tv-touch"), Is.False);
        }

        [UnityTest]
        public IEnumerator TheDesktopScaleIsTheReferenceResolutionScale()
        {
            yield return Frames();
            Assert.That(UI.UsesDensityScale, Is.False);
            Assert.That(UI.IsSheetLayout, Is.False);
            Assert.That(UI.PanelSettings.scale, Is.EqualTo(UIRoot.ComputeScale(Screen.width, Screen.height, 1f)).Within(1e-5f));
            Assert.That(UI.Insets.IsNone, Is.True);
        }

        [UnityTest]
        public IEnumerator ADensityOverrideScalesByDpi()
        {
            UIDensity.DpiOverride = 400f;
            yield return Frames();
            Assert.That(UI.UsesDensityScale, Is.True);
            Assert.That(UI.PanelSettings.scale, Is.EqualTo(2.5f).Within(1e-5f));
            UI.UIScale = 1.2f;
            yield return Frames();
            Assert.That(UI.PanelSettings.scale, Is.EqualTo(3f).Within(1e-5f), "the user's UI scale still applies");
            UIDensity.DpiOverride = 0f;
            yield return Frames();
            Assert.That(UI.UsesDensityScale, Is.False);
            Assert.That(UI.PanelSettings.scale, Is.EqualTo(UIRoot.ComputeScale(Screen.width, Screen.height, 1.2f)).Within(1e-5f));
        }

        [UnityTest]
        public IEnumerator TouchscreenModeHasFortyEightDpTargets()
        {
            UIDensity.DpiOverride = 160f; // one point per dp
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.People.Show();
            UI.OpenMenu();
            yield return Settle();
            var small = new List<string>();
            foreach (var b in UI.RootElement.Query<Button>().ToList())
            {
                if (!Shown(b) || float.IsNaN(b.layout.height) || b.layout.width <= 0f) continue;
                if (b.layout.height < 47.5f || b.layout.width < 47.5f) small.Add($"{b.name}/{b.text} {b.layout.width}x{b.layout.height} min {b.resolvedStyle.minHeight.value}/{b.resolvedStyle.minWidth.value} h {b.resolvedStyle.height} scale {UI.Scale} cls {string.Join(".", b.GetClasses())}");
            }
            Assert.That(small, Is.Empty, "buttons under 48 dp");
        }

        [UnityTest]
        public IEnumerator TargetsStayFortyEightDpAtEveryUiScale()
        {
            UIDensity.DpiOverride = 320f; // 2 pixels per dp
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenMenu();
            foreach (float setting in new[] { 0.75f, 0.8f, 0.85f, 0.9f, 0.95f, 1f, 1.5f })
            {
                UI.UIScale = setting;
                yield return Settle();
                Assert.That(UI.Scale, Is.EqualTo(UIDensity.DensityScale(320f) * setting).Within(1e-4f), "the setting scales the UI at " + setting);
                var small = new List<string>();
                foreach (var b in UI.RootElement.Query<Button>().ToList())
                {
                    if (!Shown(b) || float.IsNaN(b.layout.height) || b.layout.width <= 0f) continue;
                    float dpW = b.layout.width * UI.Scale / UI.DpScale, dpH = b.layout.height * UI.Scale / UI.DpScale;
                    if (dpH < 47.5f || dpW < 47.5f) small.Add($"{b.name}/{b.text} {dpW}x{dpH} dp");
                }
                Assert.That(small, Is.Empty, "buttons under 48 dp at UI scale " + setting);
            }
        }

        [UnityTest]
        public IEnumerator TouchButtonsAreSeventyTwoDpOnAnyScreen()
        {
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.Hud.Touch.Show();
            foreach (float dpi in new[] { 160f, 420f })
            foreach (float setting in new[] { 0.75f, 1.5f })
            {
                UIDensity.DpiOverride = dpi;
                UI.UIScale = setting;
                yield return Settle();
                float dp = dpi / 160f;
                foreach (var b in new[] { UI.Hud.Touch.FlyButton, UI.Hud.Touch.UpButton })
                {
                    Assert.That(b.layout.width * UI.Scale, Is.EqualTo(TouchControls.ButtonDp * dp).Within(0.5f), $"{b.name} width px at {dpi} dpi, setting {setting}");
                    Assert.That(b.layout.height * UI.Scale, Is.EqualTo(TouchControls.ButtonDp * dp).Within(0.5f), $"{b.name} height px at {dpi} dpi, setting {setting}");
                }
                // The joystick ring is drawn at exactly the pixel radius it is hit-tested with.
                float radiusPx = 56f * dp;
                UI.Hud.Touch.SetJoystick(true, new Vector2(300f, 300f), new Vector2(300f, 300f), radiusPx);
                yield return Frames(2);
                Assert.That(UI.Hud.Touch.JoystickElement.Q("touchJoystickRing").layout.width * UI.Scale, Is.EqualTo(2f * radiusPx).Within(0.5f), $"ring at {dpi} dpi");
            }
        }

        [UnityTest]
        public IEnumerator ASuppressedKeyHintAndItsCloseButtonTakeNoTaps()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.Hint.Show();
            yield return Settle();
            var close = UI.Hint.Root.Q<Button>("hintClose");
            var panel = UI.RootElement.panel;
            var at = close.worldBound.center;
            Assert.That(panel.Pick(at), Is.Not.Null.And.Matches<VisualElement>(e => close == e || close.Contains(e)), "desktop: the close button works");

            UI.InputMode = UIInputMode.Touchscreen;
            yield return Settle();
            Assert.That(UI.Hint.Suppressed, Is.True);
            Assert.That(Shown(close), Is.False);
            var hit = panel.Pick(at);
            Assert.That(hit == null || (hit != close && !close.Contains(hit) && !UI.Hint.Root.Contains(hit) ), Is.True, "a tap there reaches what is underneath, not the hint");

            UI.InputMode = UIInputMode.Desktop;
            yield return Settle();
            Assert.That(Shown(close), Is.True, "the hint is back with the keyboard");
        }

        [UnityTest]
        public IEnumerator TheDesktopKeepsItsSmallControls()
        {
            UI.ShowScreen(UIScreen.Hud);
            yield return Settle();
            Assert.That(UI.StatusBar.MenuButton.layout.height, Is.LessThan(36f), "the desktop button keeps its small size, not 48");
            Assert.That(UI.Hud.Shortcuts.Root.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "the shortcut row is for touchscreens");
        }

        [UnityTest]
        public IEnumerator TheShortcutRowShowsInTouchscreenModeInsteadOfTheStatusButtons()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.InputMode = UIInputMode.Touchscreen;
            yield return Frames(4);
            Assert.That(UI.Hud.Shortcuts.Root.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(UI.StatusBar.Root.Q(className: "tv-status__buttons").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            UI.InputMode = UIInputMode.Desktop;
            yield return Frames(3);
            Assert.That(UI.Hud.Shortcuts.Root.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(UI.StatusBar.Root.Q(className: "tv-status__buttons").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        [UnityTest]
        public IEnumerator ShortcutButtonsDoWhatTheKeysDo()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.InputMode = UIInputMode.Touchscreen;
            yield return Frames(3);
            var row = UI.Hud.Shortcuts;
            int builds = 0, items = 0;
            UI.BuildModeToggled += () => builds++;
            UI.InventoryRequested += () => items++;

            Click(row.ButtonFor(Shortcut.Chat));
            Assert.That(UI.Chat.IsInputOpen, Is.True, "Enter opens the chat box");
            UI.Chat.CloseInput();

            Click(row.ButtonFor(Shortcut.People));
            Assert.That(UI.People.IsVisible, Is.True, "P");
            Assert.That(row.ButtonFor(Shortcut.People).ClassListContains("tv-toggle-button--on"), Is.True);
            Click(row.ButtonFor(Shortcut.People));
            Assert.That(UI.People.IsVisible, Is.False);

            Click(row.ButtonFor(Shortcut.Build));
            Assert.That(builds, Is.EqualTo(1), "B");

            Click(row.ButtonFor(Shortcut.Inventory));
            Assert.That(items, Is.EqualTo(1), "I");

            Click(row.ButtonFor(Shortcut.Menu));
            Assert.That(UI.Menu.IsVisible, Is.True, "Esc");
            Click(row.ButtonFor(Shortcut.Menu));
            Assert.That(UI.Menu.IsVisible, Is.False);
        }

        [Test]
        public void TheBackButtonIsEscape()
        {
            // On Android the back button arrives as the Escape key; UIRoot's key handling closes the top panel, else opens the menu.
            UI.ShowScreen(UIScreen.Hud);
            Assert.That(UI.HandleKey(UnityEngine.InputSystem.Key.Escape), Is.True);
            Assert.That(UI.Menu.IsVisible, Is.True, "back with nothing open opens the menu");
            UI.HandleKey(UnityEngine.InputSystem.Key.Escape);
            Assert.That(UI.Menu.IsVisible, Is.False);
            UI.People.Show();
            UI.HandleKey(UnityEngine.InputSystem.Key.Escape);
            Assert.That(UI.People.IsVisible, Is.False, "back closes the top panel");
            Assert.That(UI.Menu.IsVisible, Is.False);
        }

        [UnityTest]
        public IEnumerator OnASmallScreenPanelsAreSheetsOneAtATime()
        {
            UIDensity.DpiOverride = 1000f; // a screen this dense is well under 600 dp tall at any test resolution
            UI.ShowScreen(UIScreen.Hud);
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            Assert.That(UI.RootElement.ClassListContains("tv-sheets"), Is.True);

            int builds = 0;
            UI.BuildModeToggled += () => builds++;
            UI.People.Show();
            yield return Frames();
            Assert.That(UI.People.Root.ClassListContains(SheetManager.SheetClass), Is.True);
            Assert.That(UI.People.Root.resolvedStyle.position, Is.EqualTo(Position.Absolute));
            Assert.That(UI.People.Root.layout.yMin, Is.EqualTo(0f).Within(0.5f), "a full-height sheet");
            Assert.That(UI.People.Root.layout.height, Is.EqualTo(UI.Hud.Root.layout.height).Within(1f));
            Assert.That(UI.People.Root.layout.xMax, Is.EqualTo(UI.Hud.Root.layout.width).Within(1f), "at the right edge");

            UI.People.SetPeople(new[]
            {
                new PersonInfo(1, "u1", "Ada", false, Role.Owner, true),
                new PersonInfo(2, "u2", "Bo", false, Role.Builder, false),
            });
            Assert.That(UI.People.OpenActions(2), Is.True);
            yield return Frames();
            var menu = UI.People.Actions.Root.worldBound;
            var screen = UI.Hud.Root.worldBound;
            Assert.That(menu.width, Is.GreaterThan(100f), "the owner's menu has room");
            Assert.That(menu.xMin, Is.GreaterThanOrEqualTo(screen.xMin - 0.5f), "the owner's menu starts on the screen");
            Assert.That(menu.xMax, Is.LessThanOrEqualTo(screen.xMax + 0.5f), "the owner's menu ends on the screen, not past the sheet");
            Assert.That(menu.yMin, Is.InRange(screen.yMin, screen.yMax), "the owner's menu starts on the screen (this test screen is too short to hold all of it)");
            UI.People.Actions.Close();

            UI.SetBuildMode(true);
            Assert.That(UI.People.IsVisible, Is.False, "opening the build sheet closes the people sheet");
            Assert.That(UI.Build.IsVisible, Is.True);

            UI.People.Show();
            Assert.That(builds, Is.EqualTo(1), "opening people asks for build mode to close, as its X does");
            Assert.That(UI.Build.IsVisible, Is.False);
            Assert.That(UI.People.IsVisible, Is.True);
        }

        [UnityTest]
        public IEnumerator OnAShortPhoneTheFlyingButtonsStayClearOfTheViewCube_AndUpStaysPut()
        {
            // The Galaxy A54 in landscape: 2340x1080 pixels, about 384 dp tall.
            UIDensity.DpiOverride = Screen.height * 160f / 384f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.ViewCube.SetVisible(true);
            UI.Hud.Touch.Show();
            yield return Settle();
            // The cube and the column of view buttons beside it, each as drawn (their row's box is wider than both).
            var cube = UI.ViewCube.Root.Q(className: "tv-viewcube__cube").worldBound;
            var viewButtons = UI.ViewCube.Root.Q(className: "tv-viewcube__buttons").worldBound;
            Assert.That(cube.height, Is.GreaterThan(0f), "the view cube is shown");
            var upWalking = UI.Hud.Touch.UpButton.worldBound;
            var flyWalking = UI.Hud.Touch.FlyButton.worldBound;

            UI.Hud.Touch.SetFlying(true);
            yield return Settle();
            foreach (var b in new[] { UI.Hud.Touch.UpButton, UI.Hud.Touch.DownButton, UI.Hud.Touch.FlyButton })
            {
                Assert.That(b.worldBound.Overlaps(cube), Is.False, $"{b.name} {b.worldBound} covers the view cube {cube}");
                Assert.That(b.worldBound.Overlaps(viewButtons), Is.False, $"{b.name} {b.worldBound} covers the view buttons {viewButtons}");
            }
            Assert.That(UI.Hud.Touch.UpButton.worldBound.position, Is.EqualTo(upWalking.position), "Up stays where it was when walking");
            Assert.That(UI.Hud.Touch.FlyButton.worldBound.position, Is.EqualTo(flyWalking.position), "and so does Fly");
            Assert.That(UI.Hud.Touch.DownButton.worldBound.Overlaps(UI.Hud.Touch.FlyButton.worldBound), Is.False);
            Assert.That(UI.Hud.Touch.DownButton.worldBound.Overlaps(UI.Hud.Touch.UpButton.worldBound), Is.False);

            UI.Hud.Touch.SetFlying(false);
            yield return Settle();
            Assert.That(UI.Hud.Touch.UpButton.worldBound.position, Is.EqualTo(upWalking.position), "back on the ground, Up has not moved");
        }

        [UnityTest]
        public IEnumerator FlyAndUpHideUnderAnOpenSheet_SoTheyDoNotCoverItsButtons()
        {
            UIDensity.DpiOverride = 1000f;
            UI.ShowScreen(UIScreen.Hud);
            UI.Hud.Touch.Show();
            yield return Frames();
            Assert.That(UI.Hud.Touch.FlyButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            var cluster = UI.Hud.Touch.FlyButton.parent;

            UI.SetBuildMode(true);
            yield return Frames();
            Assert.That(cluster.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "under the build sheet");

            UI.SetBuildMode(false);
            yield return Frames();
            Assert.That(cluster.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "back when it closes");
        }

        [UnityTest]
        public IEnumerator WithASheetOpenToastsShowLeftOfIt_NotOverIt()
        {
            // About 790x590 points: under 600 tall, so sheets, and as wide as a phone, so the status bar stays shown
            // beside the build sheet with its shortcut buttons wrapped onto a second line, as on a phone.
            UIDensity.DpiOverride = 130f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            yield return Settle();
            Assert.That(UI.IsSheetLayout, Is.True);
            Assert.That(UI.Hud.StatusBar.Root.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible), "the status bar has room beside the sheet");
            UI.Toasts.Warning("That position is outside the world bounds.");
            yield return Settle();
            var sheet = UI.Sheets.OpenElement.worldBound;
            var toast = UI.Toasts.Root[0].worldBound;
            var screen = UI.Hud.Root.worldBound;
            Assert.That(toast.xMax, Is.LessThanOrEqualTo(sheet.xMin + 0.5f), "the notice ends left of the build sheet");
            Assert.That(toast.xMin, Is.GreaterThanOrEqualTo(screen.xMin - 0.5f), "and starts on the screen");
            // Beside a sheet the shortcut buttons wrap onto a second line under the status bar; the notice stays
            // below them rather than covering them.
            foreach (var row in new[] { UI.Hud.StatusBar.Root, UI.Hud.Shortcuts.Root })
                if (row.resolvedStyle.display == DisplayStyle.Flex && row.resolvedStyle.visibility == Visibility.Visible)
                    Assert.That(toast.yMin, Is.GreaterThanOrEqualTo(row.worldBound.yMax - 0.5f), $"the notice starts below {row.name}");
            Assert.That(toast.yMax, Is.LessThanOrEqualTo(screen.yMax + 0.5f), "and ends on the screen");

            UI.SetBuildMode(false);
            yield return Settle();
            var centre = UI.Toasts.Root[0].worldBound.center.x;
            Assert.That(centre, Is.EqualTo(screen.center.x).Within(2f), "with the sheet closed it is centred again");
            Assert.That(UI.Toasts.Root.style.top.keyword, Is.EqualTo(StyleKeyword.Null), "and back at its usual height");
        }

        [UnityTest]
        public IEnumerator OnALargeScreenPanelsStayFloatingAndTogether()
        {
            UI.ShowScreen(UIScreen.Hud);
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.False);
            UI.People.Show();
            UI.SetBuildMode(true);
            Assert.That(UI.People.IsVisible && UI.Build.IsVisible, Is.True, "no one-at-a-time rule on a desktop");
            yield return Frames();
            Assert.That(UI.People.Root.resolvedStyle.width, Is.EqualTo(300f).Within(0.5f), "the floating people window is unchanged");
        }

        [UnityTest]
        public IEnumerator TheHudKeepsInsideTheSafeArea()
        {
            UIDensity.DpiOverride = 160f;
            UIDensity.SafeAreaOverride = new Vector4(40f, 12f, 30f, 20f);
            UI.ShowScreen(UIScreen.Hud);
            yield return Frames(4);
            Assert.That(UI.Insets, Is.EqualTo(new SafeInsets(40f, 12f, 30f, 20f)));
            var hud = UI.Hud.Root.worldBound;
            Assert.That(hud.xMin, Is.EqualTo(40f).Within(0.5f));
            Assert.That(hud.yMin, Is.EqualTo(12f).Within(0.5f));
            var panelSize = UI.RootElement.worldBound;
            Assert.That(panelSize.xMax - hud.xMax, Is.EqualTo(30f).Within(0.5f));
            Assert.That(panelSize.yMax - hud.yMax, Is.EqualTo(20f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator EverySettingsLabelFitsItsBoxOnAPhone()
        {
            UIDensity.DpiOverride = 400f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenSettings();
            yield return Frames(4);
            var labels = UI.Settings.Root.Query<Label>(className: "tv-setting__label").ToList();
            Assert.That(labels.Count, Is.GreaterThan(3));
            int wrapped = 0;
            foreach (var label in labels)
            {
                var box = label.contentRect;
                var oneLine = label.MeasureTextSize(label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
                if (oneLine.x <= box.width + 0.5f) continue;
                wrapped++;
                Assert.That(label.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.Normal), $"'{label.text}' is wider than its box and runs past it");
                Assert.That(box.height, Is.GreaterThanOrEqualTo(oneLine.y * 1.8f), $"'{label.text}' wraps onto a second line, and the row makes room for it");
            }
            Assert.That(wrapped, Is.GreaterThan(0), "the longest label (Ambient occlusion (SSAO)) needs two lines");
        }

        [UnityTest]
        public IEnumerator TheMenuDimsTheWholeScreenNotOnlyTheSafeArea()
        {
            UIDensity.DpiOverride = 160f;
            UIDensity.SafeAreaOverride = new Vector4(80f, 0f, 0f, 0f);
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenMenu();
            yield return Frames(4);
            var bleed = UI.RootElement.Q("menuPanelBleed");
            Assert.That(bleed, Is.Not.Null);
            var screen = UI.RootElement.worldBound;
            Assert.That(bleed.worldBound.xMin, Is.EqualTo(screen.xMin).Within(0.5f), "into the left inset");
            Assert.That(bleed.worldBound.xMax, Is.EqualTo(screen.xMax).Within(0.5f));
            Assert.That(bleed.resolvedStyle.backgroundColor.a, Is.GreaterThan(0.5f));
            var panel = UI.RootElement.Q("menuPanel").Q(className: "tv-card");
            Assert.That(panel.worldBound.xMin, Is.GreaterThanOrEqualTo(80f), "the menu itself stays inside the safe area");
            var picked = UI.RootElement.panel.Pick(new Vector2(screen.xMin + 20f, screen.center.y));
            Assert.That(picked, Is.SameAs(bleed), "a tap in the inset lands on the dimming, which closes the menu");
        }

        [UnityTest]
        public IEnumerator OnAPhoneTheChatLogCollapsesOutOfTheJoysticksWay()
        {
            // AR7, the A54 on December 12: the chat log covered most of the joystick's zone and could not be put away.
            UIDensity.DpiOverride = 200f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            for (int i = 1; i <= 40; i++) UI.Chat.AddLine(new ChatLine(System.DateTime.Now, "Watcher", false, ChatChannel.World, "line " + i));
            yield return Settle();
            var button = UI.Chat.CollapseButton;
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "a touchscreen shows the button");
            var log = UI.Chat.Root.Q<ScrollView>("chatLog");
            float tall = UI.Chat.Root.worldBound.height;

            Click(button);
            yield return Settle();
            Assert.That(UI.Chat.Collapsed, Is.True);
            float shortHeight = UI.Chat.Root.worldBound.height;
            Assert.That(shortHeight, Is.LessThan(tall * 0.5f), "collapsed, the log takes far less of the screen");
            var last = log.contentContainer[log.contentContainer.childCount - 1].worldBound;
            Assert.That(last.yMax, Is.LessThanOrEqualTo(log.worldBound.yMax + 1f), "the newest line still shows");
            Assert.That(last.yMin, Is.GreaterThanOrEqualTo(log.worldBound.yMin - last.height * 0.5f), "in the visible part");
            Assert.That(button.worldBound.yMin, Is.GreaterThanOrEqualTo(UI.Chat.Root.worldBound.yMin - 1f), "the button stays on the panel");

            Click(button);
            yield return Settle();
            Assert.That(UI.Chat.Collapsed, Is.False);
            Assert.That(UI.Chat.Root.worldBound.height, Is.EqualTo(tall).Within(2f), "and it comes back");

            UI.InputMode = UIInputMode.Desktop;
            yield return Frames();
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "the desktop has no such button");
        }

        static ChatLine LongObjectLine() => new ChatLine(System.DateTime.Now, "touch-test", false, ChatChannel.Local,
            "Linux pressed the button. That makes 2.") { SenderIsObject = true };

        /// <summary>The batch-mode test window is a few hundred pixels wide: give the box the width it has on an A54
        /// (40% of its 936 dp), 374 logical pixels, at the A54's 400 dpi.</summary>
        void UseA54Box()
        {
            UIDensity.DpiOverride = 400f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.Chat.Root.style.maxWidth = StyleKeyword.None;
            UI.Chat.Root.style.width = 374f;
        }

        static bool Overlaps(Rect a, Rect b) => a.xMin < b.xMax - 0.5f && a.xMax > b.xMin + 0.5f && a.yMin < b.yMax - 0.5f && a.yMax > b.yMin + 0.5f;

        [UnityTest]
        public IEnumerator TheCollapseButtonShowsTrianglesNotPlusAndMinus()
        {
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            yield return Settle();
            var icon = UI.Chat.CollapseIcon;
            Assert.That(UI.Chat.Collapsed, Is.False);
            Assert.That(icon.Kind, Is.EqualTo(IconKind.TriangleDown), "expanded: down, show less");
            Assert.That(UI.Chat.CollapseButton.tooltip, Is.EqualTo("Show less chat"));
            UI.Chat.Collapsed = true;
            Assert.That(icon.Kind, Is.EqualTo(IconKind.TriangleUp), "collapsed: up, show more");
            Assert.That(UI.Chat.CollapseButton.tooltip, Is.EqualTo("Show more chat"));
            UI.Chat.Collapsed = false;
            Assert.That(icon.Kind, Is.EqualTo(IconKind.TriangleDown));
        }

        [UnityTest]
        public IEnumerator NoChatTextRunsUnderTheCollapseButton()
        {
            UseA54Box();
            for (int i = 1; i <= 6; i++) UI.Chat.AddLine(new ChatLine(System.DateTime.Now, "Watcher", false, ChatChannel.World, "a rather long line of chat number " + i + " that wraps around the box more than once"));
            UI.Chat.AddLine(LongObjectLine());
            for (int pass = 0; pass < 2; pass++)
            {
                UI.Chat.Collapsed = pass == 1;
                yield return Settle();
                var button = UI.Chat.CollapseButton.worldBound;
                var log = UI.Chat.Root.Q<ScrollView>("chatLog");
                foreach (var line in log.contentContainer.Children())
                    foreach (var part in line.Children())
                        Assert.That(Overlaps(button, part.worldBound), Is.False, "collapsed=" + UI.Chat.Collapsed + ": " + (part as Label)?.text + " under the button");
                Assert.That(Overlaps(button, log.worldBound), Is.False, "the log, scrollbar included, keeps clear of the button");
            }
        }

        [UnityTest]
        public IEnumerator ACollapsedChatBoxShowsTheWholeNewestLongMessageOnAnA54()
        {
            UseA54Box();
            for (int i = 1; i <= 12; i++) UI.Chat.AddLine(new ChatLine(System.DateTime.Now, "Watcher", false, ChatChannel.World, "line " + i));
            UI.Chat.AddLine(LongObjectLine());
            UI.Chat.Collapsed = true;
            yield return Settle();
            var log = UI.Chat.Root.Q<ScrollView>("chatLog");
            var newest = log.contentContainer[log.contentContainer.childCount - 1];
            var view = log.contentViewport.worldBound;
            Assert.That(newest.worldBound.yMin, Is.GreaterThanOrEqualTo(view.yMin - 1f), "its top shows");
            Assert.That(newest.worldBound.yMax, Is.LessThanOrEqualTo(view.yMax + 1f), "its bottom shows");
            var text = newest.Q<Label>(className: "tv-chat-line__text");
            Assert.That(text.worldBound.width, Is.GreaterThan(newest.worldBound.width * 0.8f), "the text wraps under the name, not in a narrow column");
            Assert.That(UI.Chat.Root.worldBound.height / UI.PanelSettings.scale, Is.LessThan(160f), "still a small box (logical pixels; the A54 is 432 tall)");
        }

        [UnityTest]
        public IEnumerator AnObjectsMessageDoesNotWrapInANarrowColumn()
        {
            // The A54 on December 16: beside the time, the badge and "campfire", the text got a column a few letters
            // wide, and the box grew over the joystick. 273 is the box at 1920x1080, 333 at the A54's own 2340x1080.
            UseA54Box();
            UI.Chat.AddLine(new ChatLine(System.DateTime.Now, "campfire", false, ChatChannel.Local,
                "Come and warm yourself, tester.") { SenderIsObject = true });
            var log = UI.Chat.Root.Q<ScrollView>("chatLog");
            foreach (bool collapsed in new[] { false, true })
            foreach (float width in new[] { 273f, 333f, 374f })
            {
                UI.Chat.Collapsed = collapsed;
                UI.Chat.Root.style.width = width;
                yield return Settle();
                var line = log.contentContainer[0];
                var text = line.Q<Label>(className: "tv-chat-line__text");
                string where = $"box {width}, collapsed={collapsed}: text {text.layout}, line {line.layout}";
                Assert.That(text.layout.width, Is.GreaterThanOrEqualTo(119f), where);
                Assert.That(line.layout.height, Is.LessThan(100f), where);
            }
        }

        [UnityTest]
        public IEnumerator TheChatBoxStaysAboveTheKeyboard()
        {
            UI.ShowScreen(UIScreen.Hud);
            yield return Frames();
            float scale = UI.PanelSettings.scale;
            float covered = Screen.height * 0.45f;
            UI.KeyboardCoverProvider = () => covered;
            UI.OpenChat();
            yield return Settle();
            var input = UI.Chat.Root.Q<TextField>("chatInput");
            Assert.That(UI.IsTextInputFocused, Is.True);
            float keyboardTop = UIDensity.KeyboardTop(Screen.height, covered, scale);
            Assert.That(input.worldBound.yMax, Is.LessThanOrEqualTo(keyboardTop + 0.5f), "the chat field clears the keyboard");
            Assert.That(UI.Chat.Root.style.translate.value.y.value, Is.LessThan(0f), "by moving up");

            UI.KeyboardCoverProvider = () => 0f;
            yield return Settle();
            Assert.That(UI.Chat.Root.style.translate.value.y.value, Is.EqualTo(0f), "it comes back down when the keyboard goes");
        }

        [UnityTest]
        public IEnumerator AFieldLowInASheetIsScrolledAboveTheKeyboard()
        {
            UIDensity.DpiOverride = 200f; // about 380 points tall: a sheet, with room above a keyboard
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            UI.Build.ShowProperties();
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            float scale = UI.PanelSettings.scale;
            float covered = Screen.height * 0.4f;
            UI.KeyboardCoverProvider = () => covered;
            var picture = UI.Build.Root.Q<TextField>("inspectorTexture");
            picture.Focus();
            yield return Settle();
            float keyboardTop = UIDensity.KeyboardTop(Screen.height, covered, scale);
            Assert.That(picture.worldBound.yMax, Is.LessThanOrEqualTo(keyboardTop + 0.5f), "the Picture field clears the keyboard");
            Assert.That(picture.worldBound.yMin, Is.GreaterThanOrEqualTo(-0.5f), "and is still on screen");
        }

        // The inventory sheet at a phone's density (about 380 points tall), holding a hat worn on the head.
        IEnumerator OpenInventorySheet(InventoryPanel panel)
        {
            UIDensity.DpiOverride = 200f;
            UI.ShowScreen(UIScreen.Hud);
            UI.InputMode = UIInputMode.Touchscreen;
            panel.SetItems(new[]
            {
                new InventoryItemInfo(1, "Hat", 1, true, true, true, true, WearPoint.Head, Vector3.zero, Quaternion.identity, Vector3.one),
                new InventoryItemInfo(2, "Cone", 1),
            });
            panel.Show();
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            Assert.That(panel.Root.ClassListContains(SheetManager.SheetClass), Is.True);
        }

        // The parts of a dialog lie one below the other, none overlapping the next, and each is as tall as it wants.
        static void AssertStacked(ScrollView body, string what)
        {
            var parts = new List<VisualElement>();
            foreach (var c in body.contentContainer.Children())
                if (c.resolvedStyle.display == DisplayStyle.Flex) parts.Add(c);
            Assert.That(parts.Count, Is.GreaterThan(2), what);
            for (int i = 1; i < parts.Count; i++)
                Assert.That(parts[i].worldBound.yMin, Is.GreaterThanOrEqualTo(parts[i - 1].worldBound.yMax - 0.5f),
                    $"{what}: {parts[i].name} does not overlap {parts[i - 1].name}");
        }

        [UnityTest]
        public IEnumerator OnAPhoneTheWearAndAdjustDialogsScrollInsteadOfOverlapping()
        {
            var panel = InventoryPanel.Create(UI);
            try
            {
                yield return OpenInventorySheet(panel);
                var dialog = panel.Root.Q("inventoryDialog");

                panel.BeginWear(2);
                yield return Frames();
                var body = dialog.Q<ScrollView>("inventoryDialogBody");
                Assert.That(body, Is.Not.Null, "the Wear dialog scrolls");
                AssertStacked(body, "Wear");
                var cancel = dialog.Q<Button>("inventoryWearCancel");
                body.ScrollTo(cancel);
                yield return Frames();
                Assert.That(cancel.worldBound.yMax, Is.LessThanOrEqualTo(dialog.worldBound.yMax + 0.5f), "Cancel ends inside the dialog");
                Click(cancel);
                yield return Frames();

                panel.BeginAdjust(1);
                yield return Frames();
                body = dialog.Q<ScrollView>("inventoryDialogBody");
                Assert.That(body, Is.Not.Null, "the Adjust dialog scrolls");
                AssertStacked(body, "Adjust");
                var save = dialog.Q<Button>("inventoryFitSave");
                body.ScrollTo(save);
                yield return Frames();
                Assert.That(save.worldBound.yMax, Is.LessThanOrEqualTo(dialog.worldBound.yMax + 0.5f), "Save ends inside the dialog");

                // The keyboard: the last size field is scrolled into view above it. A landscape phone's keyboard can
                // take two thirds of the screen (an Android 15 emulator's: 687 of 1080 pixels); the search field and
                // the worn line step aside meanwhile, or the dialog had no room left.
                float covered = Screen.height * 0.65f;
                UI.KeyboardCoverProvider = () => covered;
                var field = panel.FitField("sz");
                field.Focus();
                yield return Settle();
                float keyboardTop = UIDensity.KeyboardTop(Screen.height, covered, UI.PanelSettings.scale);
                var view = body.contentViewport.worldBound;
                Assert.That(field.worldBound.yMax, Is.LessThanOrEqualTo(keyboardTop + 0.5f), "the size field clears the keyboard");
                Assert.That(field.worldBound.yMin, Is.GreaterThanOrEqualTo(view.yMin - 0.5f), "and is inside the dialog's view");
                Assert.That(field.worldBound.yMax, Is.LessThanOrEqualTo(view.yMax + 0.5f), "and is not cut off below");
                Assert.That(panel.IsMakingRoomForKeyboard, Is.True);
                Assert.That(panel.Root.Q("inventorySearch").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "the search field steps aside");
                field.Blur();
                UI.KeyboardCoverProvider = () => 0f;
                yield return Frames();
                Assert.That(panel.IsMakingRoomForKeyboard, Is.False);
                Assert.That(panel.Root.Q("inventorySearch").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "and comes back");
            }
            finally
            {
                panel.Detach();
            }
        }

        // The Build sheet at a phone's density, on Properties, with a box selected.
        IEnumerator OpenPropertiesSheet()
        {
            UIDensity.DpiOverride = 200f; // about 380 points tall: a sheet, with room above a keyboard
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            UI.Build.ShowProperties();
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
        }

        void AssertClearsTheKeyboard(VisualElement field, float covered, string what)
        {
            float keyboardTop = UIDensity.KeyboardTop(Screen.height, covered, UI.PanelSettings.scale);
            var viewport = UI.Build.Root.Q<ScrollView>("buildTools").contentViewport.worldBound;
            Assert.That(field.worldBound.yMax, Is.LessThanOrEqualTo(keyboardTop + 0.5f), what + " clears the keyboard");
            Assert.That(field.worldBound.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 0.5f), what + " is inside the sheet's view");
            Assert.That(field.worldBound.yMax, Is.LessThanOrEqualTo(viewport.yMax + 0.5f), what + " is not cut off below");
        }

        [UnityTest]
        public IEnumerator MovingFocusBetweenFieldsKeepsEachAboveTheKeyboard()
        {
            yield return OpenPropertiesSheet();
            float covered = Screen.height * 0.4f;
            UI.KeyboardCoverProvider = () => covered;
            foreach (var name in new[] { "inspectorMesh", "inspectorName", "inspectorTexture", "uploadName" })
            {
                var field = UI.Build.Root.Q<TextField>(name);
                field.Focus();
                yield return Settle();
                AssertClearsTheKeyboard(field, covered, name);
            }
        }

        [UnityTest]
        public IEnumerator ClosingTheKeyboardGivesTheSheetItsHeightBack()
        {
            yield return OpenPropertiesSheet();
            var sheet = UI.Build.Root;
            float fullBottom = sheet.worldBound.yMax;
            float covered = Screen.height * 0.4f;
            UI.KeyboardCoverProvider = () => covered;
            UI.Build.Root.Q<TextField>("inspectorTexture").Focus();
            yield return Settle();
            Assert.That(sheet.worldBound.yMax, Is.LessThan(fullBottom - 20f), "the sheet ends above the keyboard");

            UI.KeyboardCoverProvider = () => 0f;
            yield return Settle();
            Assert.That(sheet.worldBound.yMax, Is.EqualTo(fullBottom).Within(0.5f), "and reaches the bottom again once it closes");
            Assert.That(sheet.style.bottom.keyword, Is.EqualTo(StyleKeyword.Null), "with no bottom left set");
        }

        [UnityTest]
        public IEnumerator WithSafeAreaInsetsAFocusedFieldStillClearsTheKeyboard()
        {
            UIDensity.SafeAreaOverride = new Vector4(40f, 12f, 30f, 20f);
            yield return OpenPropertiesSheet();
            float covered = Screen.height * 0.4f;
            UI.KeyboardCoverProvider = () => covered;
            var picture = UI.Build.Root.Q<TextField>("inspectorTexture");
            picture.Focus();
            yield return Settle();
            AssertClearsTheKeyboard(picture, covered, "Picture");
            var sheet = UI.Build.Root.worldBound;
            var screen = UI.RootElement.worldBound;
            Assert.That(sheet.xMin, Is.GreaterThanOrEqualTo(UI.Insets.Left - 0.5f), "the sheet keeps inside the safe area");
            Assert.That(screen.xMax - sheet.xMax, Is.GreaterThanOrEqualTo(UI.Insets.Right - 0.5f));
        }

        [UnityTest]
        public IEnumerator ALongUploadErrorAlsoKeepsTheUploadButtonInsideTheSheet()
        {
            yield return OpenPropertiesSheet();
            UI.Build.SetUploadStatus("tv-too-big.glb is 7.6 MB; a mesh can be at most 1 MiB. Choose a smaller file and try again.", error: true);
            yield return Frames();
            var button = UI.Build.Root.Q<Button>("uploadImage");
            var status = UI.Build.Root.Q<Label>("uploadStatus");
            var sheet = UI.Build.Root.worldBound;
            Assert.That(button.worldBound.width, Is.GreaterThan(40f), "the button keeps its size");
            Assert.That(button.worldBound.xMax, Is.LessThanOrEqualTo(sheet.xMax + 0.5f), "Upload stays inside the sheet");
            Assert.That(status.worldBound.xMax, Is.LessThanOrEqualTo(button.worldBound.xMin + 0.5f), "the error wraps beside it");
            Assert.That(status.worldBound.yMax, Is.GreaterThan(button.worldBound.yMax - 0.5f), "taking more than one line");
        }

        [UnityTest]
        public IEnumerator WithTheBuildSheetOpen_TheWorldBesideItTakesFingers()
        {
            UIDensity.DpiOverride = 200f;
            UI.ShowScreen(UIScreen.Hud);
            UI.InputMode = UIInputMode.Touchscreen;
            UI.SetBuildMode(true);
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            float sheetLeft = UI.Build.Root.worldBound.xMin;
            var panel = UI.RootElement.panel;
            var blocked = new List<string>();
            // Points in the open world left of the sheet, below the status bar and above the chat panel, in screen
            // pixels (y up), as a finger reports them.
            for (float fx = 0.45f; fx <= 0.9f; fx += 0.15f)
            for (float fy = 0.35f; fy <= 0.65f; fy += 0.15f)
            {
                var panelPoint = new Vector2(sheetLeft * fx, UI.RootElement.worldBound.height * (1f - fy));
                var size = UI.RootElement.worldBound.size;
                var finger = new Vector2(panelPoint.x * Screen.width / size.x, Screen.height - panelPoint.y * Screen.height / size.y);
                if (UI.IsPointerOverUIAt(finger))
                {
                    var picked = panel.Pick(panelPoint);
                    blocked.Add(panelPoint + " picks " + picked?.name + " [" + string.Join(" ", picked?.GetClasses() ?? new string[0]) + "]");
                }
            }
            Assert.That(blocked, Is.Empty, string.Join("\n", blocked));
        }

        [UnityTest]
        public IEnumerator ALongUploadStatusKeepsTheUploadButtonInsideTheSheet()
        {
            UIDensity.DpiOverride = 200f;
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            UI.Build.ShowProperties();
            UI.Build.SetUploadStatus("Uploaded tv-owl. Type tv-owl in Mesh to show it on the selected object.");
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            var button = UI.Build.Root.Q<Button>("uploadImage");
            var status = UI.Build.Root.Q<Label>("uploadStatus");
            var sheet = UI.Build.Root.worldBound;
            Assert.That(button.worldBound.width, Is.GreaterThan(40f), "the button keeps its size");
            Assert.That(button.worldBound.xMax, Is.LessThanOrEqualTo(sheet.xMax + 0.5f), "Upload stays inside the sheet");
            Assert.That(status.worldBound.xMax, Is.LessThanOrEqualTo(button.worldBound.xMin + 0.5f), "the status wraps beside it");
        }

        [UnityTest]
        public IEnumerator InASheetTheTabsShareTheHeaderRow_AndTheObjectPageStartsAtItsFields()
        {
            UIDensity.DpiOverride = 200f;
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            var sheet = UI.Build.Root.worldBound;
            var tabs = UI.Build.Root.Q("buildTabs");
            var close = UI.Build.Root.Q<Button>("buildClose");
            // One row: the tabs stand where the title was, beside undo, redo and close; nothing else is pinned.
            Assert.That(tabs.worldBound.center.y, Is.EqualTo(close.worldBound.center.y).Within(2f), "the tabs and close on one row");
            Assert.That(close.worldBound.xMax, Is.LessThanOrEqualTo(sheet.xMax + 0.5f), "close inside the sheet");
            var scroll = UI.Build.Root.Q<ScrollView>("buildTools");
            Assert.That(scroll.worldBound.yMin - sheet.yMin, Is.LessThan(close.worldBound.height + 40f),
                "the scrolling page starts right under the header row");

            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            UI.Build.ShowProperties();
            yield return Frames();
            Assert.That(UI.Build.Tab, Is.EqualTo(BuildTab.Object));
            var nameField = UI.Build.Root.Q<TextField>("inspectorName");
            Assert.That(nameField.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.contentViewport.worldBound.yMin - 0.5f));
            Assert.That(nameField.worldBound.yMax, Is.LessThan(scroll.contentViewport.worldBound.yMax), "the first field in view, no jump");
        }

        [UnityTest]
        public IEnumerator WithASheetOpenTheStatusBarEndsLeftOfIt_KeepingWalkOrFlyInView()
        {
            UIDensity.DpiOverride = 130f; // about 790x590 points: under 600 tall, so sheets, and as wide as a phone
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.StatusBar.SetWorldName("A world with quite a long name indeed");
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.True);
            var bar = UI.StatusBar.Root;
            var info = bar.Q(className: "tv-status__info");
            var mode = bar.Q<Label>("statusMode");
            var position = bar.Q<Label>("statusPosition");
            Assert.That(position.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "with no sheet the position shows");

            foreach (var open in new System.Action[] { () => UI.TogglePeople(), () => UI.SetBuildMode(true) })
            {
                open();
                yield return Frames(4);
                var sheet = UI.Sheets.OpenElement.worldBound;
                Assert.That(info.worldBound.xMax, Is.LessThanOrEqualTo(sheet.xMin + 0.5f), "the status bar ends left of the sheet");
                Assert.That(mode.worldBound.width, Is.GreaterThan(10f), "Walk/Fly keeps its size");
                Assert.That(mode.worldBound.xMax, Is.LessThanOrEqualTo(info.worldBound.xMax + 0.5f), "and shows inside the bar");
                Assert.That(position.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "the position gives way");
                var shortcuts = bar.Q(className: "tv-shortcuts");
                Assert.That(shortcuts.worldBound.xMax, Is.LessThanOrEqualTo(sheet.xMin + 0.5f), "the shortcut buttons stay reachable beside it");
                if (UI.People.IsVisible) UI.TogglePeople(); else UI.SetBuildMode(false);
                yield return Frames(4);
            }
            Assert.That(position.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "and comes back when the sheet closes");
            Assert.That(bar.style.right.keyword, Is.EqualTo(StyleKeyword.Null), "with the bar's own right edge");
        }

        [UnityTest]
        public IEnumerator WithNoRoomBesideTheSheetTheStatusBarWaitsForItToClose()
        {
            UIDensity.DpiOverride = 280f; // the test screen is then about 365 points wide: a sheet leaves too little
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            yield return Frames();
            var bar = UI.StatusBar.Root;
            Assert.That(bar.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible));
            UI.TogglePeople();
            yield return Frames(4);
            Assert.That(bar.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden), "not squeezed under the sheet");
            UI.TogglePeople();
            yield return Frames(4);
            Assert.That(bar.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible), "back once it closes");
        }

        [UnityTest]
        public IEnumerator ABarBesideTheKeyboardKeepsTheSheetsRightEdgeClear()
        {
            yield return OpenPropertiesSheet();
            var sheet = UI.Build.Root;
            float rootWidth = UI.RootElement.worldBound.width;
            Assert.That(sheet.worldBound.xMax, Is.EqualTo(rootWidth).Within(0.5f), "the sheet reaches the right edge");
            float covered = Screen.height * 0.4f;
            float bar = Screen.width * 0.06f; // Android's navigation column beside the keyboard
            UI.KeyboardCoverProvider = () => covered;
            UI.KeyboardRightInsetProvider = () => bar;
            var field = UI.Build.Root.Q<TextField>("inspectorTexture");
            field.Focus();
            yield return Settle();
            float barLeft = rootWidth * (1f - bar / Screen.width);
            Assert.That(sheet.worldBound.xMax, Is.LessThanOrEqualTo(barLeft + 0.5f), "the sheet ends left of the bar");
            Assert.That(field.worldBound.xMax, Is.LessThanOrEqualTo(barLeft + 0.5f), "and so does the field");
            AssertClearsTheKeyboard(field, covered, "the Picture field");

            UI.KeyboardCoverProvider = () => 0f;
            yield return Settle();
            Assert.That(sheet.worldBound.xMax, Is.EqualTo(rootWidth).Within(0.5f), "the sheet reaches the edge again once the keyboard goes");
            Assert.That(sheet.style.right.keyword, Is.EqualTo(StyleKeyword.Null), "with no right left set");
        }

        [UnityTest]
        public IEnumerator WithoutABarTheKeyboardLeavesTheSheetsWidthAlone()
        {
            yield return OpenPropertiesSheet();
            var sheet = UI.Build.Root;
            float right = sheet.worldBound.xMax;
            UI.KeyboardCoverProvider = () => Screen.height * 0.4f;
            UI.KeyboardRightInsetProvider = () => 0f;
            UI.Build.Root.Q<TextField>("inspectorTexture").Focus();
            yield return Settle();
            Assert.That(sheet.worldBound.xMax, Is.EqualTo(right).Within(0.5f));
            Assert.That(sheet.style.right.keyword, Is.EqualTo(StyleKeyword.Null));
        }

        [UnityTest]
        public IEnumerator TheScriptHeadersButtonsLineUpWithItsTitle([Values] bool phone)
        {
            if (phone)
            {
                UIDensity.DpiOverride = 200f;
                UI.InputMode = UIInputMode.Touchscreen;
            }
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            UI.Build.ShowTab(BuildTab.Script);
            yield return Settle();
            var title = UI.Build.Root.Q<Label>(className: "tv-script__title");
            var title_ = title.worldBound;
            foreach (var name in new[] { "scriptHelpButton", "scriptWide", "scriptReload" })
            {
                var b = UI.Build.Root.Q<Button>(name).worldBound;
                Assert.That(b.center.y, Is.EqualTo(title_.center.y).Within(1f), name + " is centred on the title");
                var style = UI.Build.Root.Q<Button>(name).resolvedStyle;
                if (phone)
                {
                    // A finger needs the full touch height; drawn as text, it looks the title's size.
                    Assert.That(b.height, Is.GreaterThanOrEqualTo(47.5f), name + " keeps a finger-sized target");
                    Assert.That(style.borderTopWidth, Is.EqualTo(0f), name + " has no box");
                    Assert.That(style.backgroundColor.a, Is.EqualTo(0f), name + " has no fill");
                }
                else
                {
                    Assert.That(b.height, Is.LessThanOrEqualTo(26f), name + " is a small control beside the title");
                }
                Assert.That(b.xMax, Is.LessThanOrEqualTo(UI.Build.Root.worldBound.xMax + 0.5f), name + " inside the panel");
            }
        }

        [UnityTest]
        public IEnumerator ASettingsHintSitsInsideItsRow_WithTheBorderBelowIt([Values] bool phone)
        {
            if (phone)
            {
                UIDensity.DpiOverride = 200f;
                UI.InputMode = UIInputMode.Touchscreen;
            }
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenSettings();
            yield return Settle();
            var hint = UI.Settings.Root.Q<Label>(className: "tv-setting__hint");
            var row = UI.Settings.Root.Q(className: "tv-setting--hinted");
            Assert.That(row, Is.Not.Null);
            Assert.That(hint.worldBound.yMin, Is.GreaterThanOrEqualTo(row.worldBound.yMax - 0.5f), "the hint starts below its row, not over a border");
            Assert.That(row.resolvedStyle.borderBottomWidth, Is.EqualTo(0f), "the row itself has no border");
            Assert.That(hint.resolvedStyle.borderBottomWidth, Is.GreaterThan(0f), "the hint carries the row's border");
        }

        [UnityTest]
        public IEnumerator ThePhoneHidesTheDesktopOnlySettings()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenSettings();
            yield return Frames();
            var sensitivity = UI.Settings.Root.Q("settingsSensitivity").parent;
            var fullscreen = UI.Settings.Root.Q("settingsFullscreen").parent;
            Assert.That(UI.Settings.DesktopOnlySettingsShown, Is.True, "shown on a desktop");
            Assert.That(sensitivity.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            UI.Settings.ShowDesktopOnlySettings(false);
            yield return Frames();
            Assert.That(UI.Settings.DesktopOnlySettingsShown, Is.False);
            Assert.That(sensitivity.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "no mouse sensitivity without a mouse");
            Assert.That(fullscreen.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "no fullscreen without a window");
            Assert.That(UI.Settings.Root.Q("settingsInvertY").parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "the rest stay");
            UI.Settings.ShowDesktopOnlySettings(true);
            Assert.That(UI.Settings.DesktopOnlySettingsShown, Is.True);
        }

        [UnityTest]
        public IEnumerator WithoutSsaoTheAmbientOcclusionSettingAndItsHintAreHidden()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenSettings();
            yield return Frames();
            var toggle = UI.Settings.Root.Q("settingsAmbientOcclusion");
            var row = toggle.parent;
            var hint = row.parent[row.parent.IndexOf(row) + 1];
            Assert.That(hint.ClassListContains("tv-setting__hint"), Is.True, "the hint follows the row");
            Assert.That(UI.Settings.AmbientOcclusionSettingShown, Is.True, "shown by default");
            var saved = UI.Settings.Settings;
            saved.AmbientOcclusion = true;
            UI.Settings.SetSettings(saved);
            UI.Settings.ShowAmbientOcclusionSetting(false);
            yield return Frames();
            Assert.That(UI.Settings.AmbientOcclusionSettingShown, Is.False);
            Assert.That(row.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "no box that does nothing");
            Assert.That(hint.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "and no hint for it");
            Assert.That(UI.Settings.Root.Q("settingsQuality").parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "the rest stay");
            Assert.That(UI.Settings.Settings.AmbientOcclusion, Is.True, "the saved choice is kept");
            UI.Settings.ShowAmbientOcclusionSetting(true);
            yield return Frames();
            Assert.That(row.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(hint.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        [UnityTest]
        public IEnumerator OnAPhoneAConnectErrorLeavesTheConnectButtonWhereItIs()
        {
            UIDensity.DpiOverride = 200f; // a phone's density: sheet layout, the form just fits the card
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Connect);
            yield return Settle();
            Assert.That(UI.IsSheetLayout, Is.True);
            var button = UI.Connect.Root.Q<Button>("connectButton");
            var card = UI.Connect.Root.Q(className: "tv-connect__card").worldBound;
            var before = button.worldBound;
            Assert.That(before.yMax, Is.LessThanOrEqualTo(card.yMax + 0.5f), "without an error Connect is on the card");
            UI.Connect.ShowError("Could not reach ws://192.168.50.210:7879/ws: Nothing is answering at that address " +
                                 "(is the world running, and on this port?).");
            yield return Settle();
            var error = UI.Connect.Root.Q<Label>("connectError").worldBound;
            Assert.That(UI.Connect.ErrorBesideRecent, Is.True, "the error heads the recent-worlds column");
            Assert.That(button.worldBound.y, Is.EqualTo(before.y).Within(0.5f), "Connect does not move");
            Assert.That(button.worldBound.yMax, Is.LessThanOrEqualTo(card.yMax + 0.5f), "and stays on the card");
            Assert.That(error.yMin, Is.GreaterThanOrEqualTo(card.yMin - 0.5f), "the error is on the card");
            Assert.That(error.yMax, Is.LessThanOrEqualTo(card.yMax + 0.5f), "all of it");
            Assert.That(UI.Connect.ErrorText, Does.StartWith("Could not reach"));

            // Pushed down by the error, the recent-worlds heading and the hint under it still lie one below the other.
            var recent = UI.Connect.Root.Q(className: "tv-connect__recent");
            var heading = recent.Q<Label>(className: "tv-section__title").worldBound;
            var hint = UI.Connect.Root.Q<Label>("connectRecentEmpty").worldBound;
            Assert.That(heading.yMin, Is.GreaterThanOrEqualTo(error.yMax - 0.5f), "the heading lies below the error");
            Assert.That(hint.yMin, Is.GreaterThanOrEqualTo(heading.yMax - 0.5f), "the hint lies below the heading");
            Assert.That(hint.yMax, Is.LessThanOrEqualTo(recent.worldBound.yMax + 0.5f), "and inside the column");
        }

        [UnityTest]
        public IEnumerator OnAPhoneTheFirstTapOfADoubleTapDoesNotMoveTheRecentWorlds()
        {
            // The A54, December 12: the first tap removed the error over the list, the rows moved up, and the second
            // tap joined the world below the one meant.
            UIDensity.DpiOverride = 200f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Connect);
            UI.Connect.SetDisplayName("Phone");
            UI.Connect.SetRecentWorlds(new[]
            {
                new RecentWorld("Town", "ws://192.168.50.210:7881/ws", System.DateTime.Now.AddMinutes(-1)),
                new RecentWorld("Island", "ws://192.168.50.210:7878/ws", System.DateTime.Now.AddDays(-1)),
            });
            UI.Connect.ShowError("Could not reconnect after 8 attempts: Connecting timed out after 10 s");
            yield return Settle();
            Assert.That(UI.Connect.ErrorBesideRecent, Is.True);
            var first = UI.Connect.RecentRow(0).worldBound;

            PointerDown(UI.Connect.RecentRow(0), 1);
            yield return Settle();
            Assert.That(UI.Connect.ErrorText, Is.Null, "the tap dismisses the error");
            Assert.That(UI.Connect.RecentRow(0).worldBound.y, Is.EqualTo(first.y).Within(0.5f), "but the rows stay put");

            var got = new List<ConnectRequest>();
            UI.Connect.ConnectRequested += got.Add;
            PointerDown(UI.Connect.RecentRow(0), 2);
            Assert.That(got.Count, Is.EqualTo(1));
            Assert.That(got[0].Address, Is.EqualTo("ws://192.168.50.210:7881/ws"), "the second tap joins the same world");

            UI.Connect.ShowError("Another error");
            Assert.That(UI.Connect.ErrorText, Is.EqualTo("Another error"), "a later error shows again");
            PointerDown(UI.Connect.RecentRow(1), 1);
            UI.ShowScreen(UIScreen.Host);
            UI.ShowScreen(UIScreen.Connect);
            yield return Settle();
            Assert.That(UI.Connect.RecentRow(0).worldBound.y, Is.LessThan(first.y - 1f), "shown again, the held space is gone");
        }

        [UnityTest]
        public IEnumerator OnADesktopAConnectErrorStaysAboveTheConnectButton()
        {
            UI.ShowScreen(UIScreen.Connect);
            yield return Frames();
            Assert.That(UI.IsSheetLayout, Is.False);
            UI.Connect.ShowError("Nothing is answering at that address.");
            yield return Frames();
            Assert.That(UI.Connect.ErrorBesideRecent, Is.False);
            var error = UI.Connect.Root.Q<Label>("connectError").worldBound;
            var button = UI.Connect.Root.Q<Button>("connectButton").worldBound;
            Assert.That(error.yMax, Is.LessThanOrEqualTo(button.yMin + 0.5f), "the error sits just above Connect");
        }

        [UnityTest]
        public IEnumerator OnATouchscreenTheScriptTabLeavesTheKeyboardDown_UntilTheCodeIsTapped()
        {
            UIDensity.DpiOverride = 200f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            yield return Frames();
            Assert.That(UI.Build.CaretOnScriptTab, Is.False);
            Click(UI.Build.ScriptTabButton);
            yield return Frames();
            Assert.That(UI.Build.Tab, Is.EqualTo(BuildTab.Script));
            Assert.That(UI.IsTextInputFocused, Is.False, "no caret, so no keyboard, just from opening the tab");

            UI.Build.Script.FocusCode(); // what a tap in the code does
            yield return Frames();
            Assert.That(UI.IsTextInputFocused, Is.True, "a tap in the code still brings the keyboard up");
        }

        [UnityTest]
        public IEnumerator HintsSayTapOnATouchscreenAndClickOnADesktop()
        {
            yield return Settle();
            var nothing = UI.RootElement.Q<Label>("inspectorNothing");
            var recent = UI.RootElement.Q<Label>("connectRecentEmpty");
            Assert.That(nothing.text, Does.Contain("click an object"));
            Assert.That(recent.text, Does.Contain("Click one").And.Contain("double-click"));

            UI.InputMode = UIInputMode.Touchscreen;
            yield return Settle();
            Assert.That(nothing.text, Does.Contain("tap an object").And.Not.Contain("click"));
            Assert.That(recent.text, Does.Contain("Tap one").And.Contain("double-tap").And.Not.Contain("lick"));

            UI.InputMode = UIInputMode.Desktop;
            yield return Settle();
            Assert.That(nothing.text, Does.Contain("click an object"), "and back again");
        }

        [UnityTest]
        public IEnumerator OnADesktopTheScriptTabStillPutsTheCaretInTheCode()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Box", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada",
            });
            yield return Frames();
            Assert.That(UI.Build.CaretOnScriptTab, Is.True);
            Click(UI.Build.ScriptTabButton);
            yield return Frames();
            Assert.That(UI.IsTextInputFocused, Is.True, "typing can start at once");

            UI.InputMode = UIInputMode.Touchscreen;
            Assert.That(UI.Build.CaretOnScriptTab, Is.False, "switching to touch follows");
            UI.InputMode = UIInputMode.Desktop;
            Assert.That(UI.Build.CaretOnScriptTab, Is.True, "and back");
        }

        [UnityTest]
        public IEnumerator WithTheKeyboardUpTheCodeEditorFitsAboveIt_AndFollowsTheCaret()
        {
            UIDensity.DpiOverride = 200f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Door", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada", Scripted = true,
            });
            var lines = new System.Text.StringBuilder();
            for (int i = 1; i <= 40; i++) lines.Append("say(\"line ").Append(i).Append("\")\n");
            string code = lines.ToString();
            UI.Build.Script.ShowScript(7, code, ScriptState.Running);
            UI.Build.ShowScriptEditor();
            yield return Settle();
            var editor = UI.Build.Root.Q(className: "tv-code");
            float natural = editor.worldBound.height;
            var view = UI.Build.Root.Q<ScrollView>("buildTools").contentViewport;

            float covered = Screen.height * 0.42f;
            UI.KeyboardCoverProvider = () => covered;
            var field = UI.Build.Script.Code.Field;
            field.Focus();
            field.SelectRange(code.Length, code.Length); // the caret on the last line
            yield return Settle();
            yield return Settle();
            float keyboardTop = UIDensity.KeyboardTop(Screen.height, covered, UI.PanelSettings.scale);
            Assert.That(editor.worldBound.height, Is.LessThan(natural - 1f), "the editor shrinks to the room left");
            Assert.That(editor.worldBound.yMin, Is.GreaterThanOrEqualTo(view.worldBound.yMin - 0.5f), "its top is in the sheet's view");
            Assert.That(editor.worldBound.yMax, Is.LessThanOrEqualTo(keyboardTop + 0.5f), "and its bottom above the keyboard");
            Assert.That(UI.Build.Script.Code.Scroll.scrollOffset.y, Is.GreaterThan(0f), "it scrolled itself to the caret's line");

            UI.KeyboardCoverProvider = () => 0f;
            yield return Settle();
            Assert.That(editor.style.height.keyword, Is.EqualTo(StyleKeyword.Null), "its height is its own again once the keyboard goes");
            Assert.That(editor.worldBound.height, Is.EqualTo(natural).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator WhenTheKeyboardGoesTheSheetScrollsBackToWhereItWas()
        {
            UIDensity.DpiOverride = 200f;
            UI.InputMode = UIInputMode.Touchscreen;
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            UI.Build.SetSelection(new SelectedObjectInfo
            {
                Id = 7, Name = "Door", Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white,
                Material = MaterialKind.Matte, Solid = true, OwnerName = "Ada", Scripted = true,
            });
            UI.Build.Script.ShowScript(7, "say(\"hi\")\n", ScriptState.Running);
            UI.Build.ShowScriptEditor();
            yield return Settle();
            var scroll = UI.Build.Root.Q<ScrollView>("buildTools");
            var heading = UI.Build.Root.Q(className: "tv-script__title");
            Assert.That(scroll.scrollOffset.y, Is.EqualTo(0f).Within(0.5f), "the Script page starts at its top");

            UI.KeyboardCoverProvider = () => Screen.height * 0.42f;
            UI.Build.Script.Code.Field.Focus();
            yield return Settle();
            yield return Settle();
            Assert.That(scroll.scrollOffset.y, Is.GreaterThan(1f), "with the keyboard up the sheet scrolled to the editor");

            UI.KeyboardCoverProvider = () => 0f;
            yield return Settle();
            yield return Settle();
            Assert.That(scroll.scrollOffset.y, Is.EqualTo(0f).Within(0.5f), "the sheet is back where it was");
            Assert.That(heading.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.contentViewport.worldBound.yMin - 0.5f),
                "the SCRIPT heading is in view again");
        }

        [UnityTest]
        public IEnumerator WithoutAKeyboardNothingMoves()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.OpenChat();
            yield return Frames(4);
            Assert.That(UI.Chat.Root.resolvedStyle.translate.y, Is.EqualTo(0f));
        }
    }
}
