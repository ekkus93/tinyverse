using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>SPEC_ANDROID 4.2: the joystick drawing and the Fly, Up and Down buttons.</summary>
    public class TouchControlsTests : UITestBase
    {
        TouchControls Touch => UI.Hud.Touch;

        [UnitySetUp]
        public IEnumerator ShowHud()
        {
            UI.ShowScreen(UIScreen.Hud);
            yield return null;
            yield return null;
        }

        [Test]
        public void HiddenUntilShown()
        {
            Assert.That(Touch.IsVisible, Is.False);
            Touch.Show();
            Assert.That(Touch.IsVisible, Is.True);
        }

        [Test]
        public void TheStyleSheetLoads()
        {
            Assert.That(Resources.Load<StyleSheet>(TouchControls.StyleSheetPath), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator UpIsThereAlwaysAndDownOnlyWhileFlying()
        {
            Touch.Show();
            yield return null;
            Assert.That(Touch.UpButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Touch.FlyButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Touch.DownButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "walking");
            Touch.SetFlying(true);
            yield return null;
            Assert.That(Touch.DownButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "flying");
            Assert.That(Touch.FlyButton.ClassListContains("tv-touch__button--on"), Is.True);
            Touch.SetFlying(false);
            yield return null;
            Assert.That(Touch.DownButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void FlyReportsEachPress()
        {
            int n = 0;
            Touch.FlyPressed += () => n++;
            Touch.PressFly();
            Touch.PressFly();
            Assert.That(n, Is.EqualTo(2));
        }

        [Test]
        public void UpAndDownAreHeldButtons()
        {
            var log = new System.Collections.Generic.List<string>();
            Touch.UpChanged += h => log.Add("up" + h);
            Touch.DownChanged += h => log.Add("down" + h);
            Touch.PressUp();
            Touch.PressUp();
            Touch.PressDown();
            Touch.ReleaseUp();
            Touch.ReleaseDown();
            Touch.ReleaseDown();
            Assert.That(log, Is.EqualTo(new[] { "upTrue", "downTrue", "upFalse", "downFalse" }));
        }

        [Test]
        public void TheButtonsReactToPointerEvents()
        {
            Touch.Show();
            bool up = false;
            Touch.UpChanged += h => up = h;
            PointerDown(Touch.UpButton, 1);
            Assert.That(up, Is.True);
            Assert.That(Touch.UpHeld, Is.True);
            Touch.ReleaseUp();
            Assert.That(up, Is.False);
        }

        [Test]
        public void HidingLetsGoOfTheButtons()
        {
            Touch.Show();
            Touch.PressUp();
            Touch.SetFlying(true);
            Touch.PressDown();
            Touch.Hide();
            Assert.That(Touch.UpHeld, Is.False);
            Assert.That(Touch.DownHeld, Is.False);
        }

        [Test]
        public void StopFlyingLetsGoOfDown()
        {
            Touch.SetFlying(true);
            Touch.PressDown();
            Touch.SetFlying(false);
            Assert.That(Touch.DownHeld, Is.False);
        }

        [UnityTest]
        public IEnumerator TheJoystickIsDrawnWhereTheThumbIs()
        {
            Touch.Show();
            Assert.That(Touch.JoystickShown, Is.False);
            var origin = new Vector2(300f, 400f);
            Touch.SetJoystick(true, origin, origin + new Vector2(20f, 0f), 56f);
            yield return null;
            Assert.That(Touch.JoystickShown, Is.True);
            var ring = Touch.JoystickElement.Q("touchJoystickRing");
            var knob = Touch.KnobElement;
            Assert.That(ring.resolvedStyle.width, Is.GreaterThan(10f));
            Assert.That(knob.resolvedStyle.left + knob.resolvedStyle.width / 2f - (ring.resolvedStyle.left + ring.resolvedStyle.width / 2f),
                Is.GreaterThan(5f), "the knob is right of the ring's centre");
            Touch.SetJoystick(false, origin, origin, 56f);
            Assert.That(Touch.JoystickShown, Is.False);
        }

        [UnityTest]
        public IEnumerator TheJoystickDrawingNeverBlocksTheWorld()
        {
            Touch.Show();
            Touch.SetJoystick(true, new Vector2(300f, 400f), new Vector2(300f, 400f), 56f);
            yield return null;
            Assert.That(UI.IsPointerOverUIAt(new Vector2(300f, 400f)), Is.False, "the ring is only drawn");
            Assert.That(UI.IsPointerOverUIAt(new Vector2(Screen.width / 2f, Screen.height / 2f)), Is.False, "nor the empty screen");
        }

        [UnityTest]
        public IEnumerator TheButtonsAreUIForPickingWhileShown()
        {
            Touch.Show();
            yield return null;
            yield return null;
            var panel = UI.RootElement.panel;
            var c = Touch.FlyButton.worldBound.center;
            Assert.That(panel.Pick(c), Is.SameAs(Touch.FlyButton).Or.Matches<VisualElement>(e => Touch.FlyButton.Contains(e)),
                "a finger that lands on Fly belongs to the UI");
        }
    }
}
