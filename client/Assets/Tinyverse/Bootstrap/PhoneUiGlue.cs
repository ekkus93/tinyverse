using Tinyverse.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Sets <see cref="UIRoot.InputMode"/> from the last input used (SPEC_ANDROID 4.1): a finger on a
    /// touchscreen switches to touchscreen, a key press or mouse move back to desktop. Escape alone does not count:
    /// Android sends its Back button as Escape, and a phone stays in touchscreen mode when Back is used. Nor do keys
    /// while a text field has focus: the on-screen keyboard sends some of its keys (Backspace on an empty field) as
    /// key events, and typing is no sign of a desk either way. A mobile platform
    /// starts in touchscreen mode. The start-up options <c>--input-mode</c>, <c>--ui-dpi</c> and
    /// <c>--ui-safe-area</c> fix the mode, the density and the safe area (for screenshots and tests).
    /// </summary>
    public sealed class PhoneUiGlue
    {
        readonly UIRoot ui;
        readonly bool pinned;

        /// <summary>The mode a device's input asks for; null for devices that do not decide it (gamepads, sensors).</summary>
        public static UIInputMode? ModeFor(InputDevice device)
        {
            if (device is Touchscreen) return UIInputMode.Touchscreen;
            if (device is Keyboard || device is Mouse) return UIInputMode.Desktop;
            return null;
        }

        /// <summary>
        /// True if a keyboard event holds a key down other than Escape. Back on Android arrives as Escape, and a
        /// release holds nothing down, so neither is a sign that a keyboard is in use.
        /// </summary>
        public static bool PressesAKeyOtherThanEscape(InputEventPtr eventPtr, Keyboard keyboard)
        {
            foreach (var key in keyboard.allKeys)
            {
                if (key == null || key == keyboard.escapeKey) continue;
                if (key.ReadValueFromEvent(eventPtr, out var value) && value > 0.5f) return true;
            }
            return false;
        }

        /// <summary>The mode the client starts in.</summary>
        public static UIInputMode StartMode(bool mobilePlatform) => mobilePlatform ? UIInputMode.Touchscreen : UIInputMode.Desktop;

        public PhoneUiGlue(UIRoot ui, CommandLine args = null)
        {
            this.ui = ui;
            if (args != null)
            {
                if (args.UiDpi > 0f) UIDensity.DpiOverride = args.UiDpi;
                if (args.UiSafeArea.HasValue) UIDensity.SafeAreaOverride = args.UiSafeArea;
            }
            ui.InputMode = StartMode(Application.isMobilePlatform);
            if (Application.platform == RuntimePlatform.Android) ui.KeyboardRightInsetProvider = AndroidSystemBars.KeyboardRightInset;
            if (args != null && args.InputMode.HasValue)
            {
                ui.InputMode = args.InputMode.Value;
                pinned = true;
            }
            if (!pinned) InputSystem.onEvent += OnEvent;
        }

        void OnEvent(InputEventPtr eventPtr, InputDevice device)
        {
            if (ui == null)
            {
                InputSystem.onEvent -= OnEvent;
                return;
            }
            if (!eventPtr.IsA<StateEvent>() && !eventPtr.IsA<DeltaStateEvent>()) return;
            var mode = ModeFor(device);
            if (!mode.HasValue) return;
            if (device is Keyboard keyboard && (ui.IsTextInputFocused || !PressesAKeyOtherThanEscape(eventPtr, keyboard))) return;
            ui.InputMode = mode.Value;
        }
    }
}
