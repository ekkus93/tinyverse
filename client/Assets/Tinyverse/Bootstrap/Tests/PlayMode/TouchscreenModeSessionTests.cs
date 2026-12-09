using System.Collections;
using NUnit.Framework;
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
