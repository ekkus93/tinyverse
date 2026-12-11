using System.Collections;
using NUnit.Framework;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The glue that sets the UI's input mode from the last device used.</summary>
    public class PhoneUiGlueTests
    {
        UIRoot ui;
        Mouse mouse;
        Touchscreen touch;
        Keyboard keyboard;

        [SetUp]
        public void Setup()
        {
            ui = UIRoot.Create();
            mouse = InputSystem.AddDevice<Mouse>();
            touch = InputSystem.AddDevice<Touchscreen>();
            keyboard = InputSystem.AddDevice<Keyboard>();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var d in new InputDevice[] { mouse, touch, keyboard }) if (d != null) InputSystem.RemoveDevice(d);
            if (ui != null) Object.Destroy(ui.gameObject);
            UIDensity.DpiOverride = 0f;
            UIDensity.SafeAreaOverride = null;
        }

        [Test]
        public void DevicesDecideTheMode()
        {
            Assert.That(PhoneUiGlue.ModeFor(touch), Is.EqualTo(UIInputMode.Touchscreen));
            Assert.That(PhoneUiGlue.ModeFor(mouse), Is.EqualTo(UIInputMode.Desktop));
            Assert.That(PhoneUiGlue.ModeFor(keyboard), Is.EqualTo(UIInputMode.Desktop));
        }

        [Test]
        public void APhoneStartsInTouchscreenModeAndADesktopInDesktopMode()
        {
            Assert.That(PhoneUiGlue.StartMode(true), Is.EqualTo(UIInputMode.Touchscreen));
            Assert.That(PhoneUiGlue.StartMode(false), Is.EqualTo(UIInputMode.Desktop));
        }

        [UnityTest]
        public IEnumerator AFingerSwitchesToTouchscreenAndAKeyOrMouseBack()
        {
            new PhoneUiGlue(ui);
            Assert.That(ui.InputMode, Is.EqualTo(PhoneUiGlue.StartMode(Application.isMobilePlatform)));

            InputSystem.QueueStateEvent(touch, new TouchState { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Began, position = new Vector2(10, 10) });
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen), "a finger");

            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Desktop), "a key press");

            InputSystem.QueueStateEvent(touch, new TouchState { touchId = 2, phase = UnityEngine.InputSystem.TouchPhase.Began, position = new Vector2(20, 20) });
            InputSystem.Update();
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen));
            InputSystem.QueueDeltaStateEvent(mouse.delta, new Vector2(5, 5));
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Desktop), "a mouse move");
        }

        [UnityTest]
        public IEnumerator BackArrivingAsEscapeKeepsTouchscreenMode()
        {
            new PhoneUiGlue(ui);
            InputSystem.QueueStateEvent(touch, new TouchState { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Began, position = new Vector2(10, 10) });
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen));

            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape));
            InputSystem.Update();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen), "Back, pressed and released");

            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape, Key.W));
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Desktop), "any other key still switches");
        }

        [UnityTest]
        public IEnumerator KeysWhileATextFieldHasFocusKeepTouchscreenMode()
        {
            new PhoneUiGlue(ui);
            ui.ShowScreen(UIScreen.Hud);
            InputSystem.QueueStateEvent(touch, new TouchState { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Began, position = new Vector2(10, 10) });
            InputSystem.Update();
            ui.OpenChat();
            yield return null;
            yield return null;
            Assert.That(ui.IsTextInputFocused, Is.True);
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen));

            // The on-screen keyboard's Backspace on an empty field arrives as a key event.
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Backspace));
            InputSystem.Update();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen), "typing is no sign of a desk");

            ui.Chat.CloseInput();
            yield return null;
            yield return null;
            Assert.That(ui.IsTextInputFocused, Is.False);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Desktop), "a key with no field focused still switches");
        }

        [UnityTest]
        public IEnumerator AnOptionFixesTheModeAgainstTheDevices()
        {
            var args = CommandLine.Parse(new[] { "--input-mode", "touch", "--ui-dpi", "400", "--ui-safe-area", "10,0,20,0" });
            new PhoneUiGlue(ui, args);
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen));
            Assert.That(UIDensity.DpiOverride, Is.EqualTo(400f));
            Assert.That(UIDensity.SafeAreaOverride, Is.EqualTo(new Vector4(10, 0, 20, 0)));
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
            InputSystem.Update();
            yield return null;
            Assert.That(ui.InputMode, Is.EqualTo(UIInputMode.Touchscreen), "pinned");
        }
    }
}
