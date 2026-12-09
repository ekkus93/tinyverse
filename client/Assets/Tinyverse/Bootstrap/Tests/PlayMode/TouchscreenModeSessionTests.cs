using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Tinyverse.UI;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The on-screen joystick and fly buttons (A2) follow the UI's input mode (A1, SPEC_ANDROID 4.1): shown in
    /// touchscreen mode, hidden in desktop mode, and an explicit override still wins.
    /// </summary>
    public sealed class TouchscreenModeSessionTests
    {
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            yield return h.Join();
            yield return Wait.For(() => h.Session.Touchscreen != null, 5f, "the finger controller exists");
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        [UnityTest]
        public IEnumerator ControlsFollowTheInputMode()
        {
            h.UI.InputMode = UIInputMode.Desktop;
            yield return Wait.For(() => !h.UI.Hud.Touch.IsVisible, 5f, "hidden in desktop mode");

            h.UI.InputMode = UIInputMode.Touchscreen;
            yield return Wait.For(() => h.UI.Hud.Touch.IsVisible, 5f, "shown in touchscreen mode");

            h.UI.InputMode = UIInputMode.Desktop;
            yield return Wait.For(() => !h.UI.Hud.Touch.IsVisible, 5f, "hidden again after switching back");
        }

        [TearDown]
        public void ResetDensity() => UIDensity.DpiOverride = 0f;

        [UnityTest]
        public IEnumerator TheJoystickAndTheTapSlopUseTheUiDpScale()
        {
            h.UI.InputMode = UIInputMode.Touchscreen;
            foreach (float dpi in new[] { 160f, 420f })
            {
                UIDensity.DpiOverride = dpi;
                float dp = dpi / 160f;
                yield return Wait.For(() => Mathf.Approximately(h.Session.Touchscreen.DpScaleOverride, dp), 5f, "the joystick follows the UI dp scale at " + dpi);
                Assert.That(h.UI.DpScale, Is.EqualTo(dp).Within(1e-4f));
                // The controller applies this to the gestures on each finger frame (Step); the radius is dp times it.
                Assert.That(h.Session.Touchscreen.Gestures.JoystickRadiusDp * h.Session.Touchscreen.DpScaleOverride, Is.EqualTo(56f * dp).Within(1e-3f), "56 dp at " + dpi);
            }
        }

        [UnityTest]
        public IEnumerator AnOverrideWinsOverTheInputMode()
        {
            h.UI.InputMode = UIInputMode.Touchscreen;
            h.Session.TouchscreenModeOverride = () => false;
            yield return Wait.For(() => !h.UI.Hud.Touch.IsVisible, 5f, "the override hides them in touchscreen mode");

            h.Session.TouchscreenModeOverride = null;
            yield return Wait.For(() => h.UI.Hud.Touch.IsVisible, 5f, "without the override the mode shows them");
        }
    }
}
