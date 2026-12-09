using Tinyverse.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Sets <see cref="UIRoot.InputMode"/> from the last input used (SPEC_ANDROID 4.1): a finger on a
    /// touchscreen switches to touchscreen, a key press or mouse move back to desktop. A mobile platform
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
            if (mode.HasValue) ui.InputMode = mode.Value;
        }
    }
}
