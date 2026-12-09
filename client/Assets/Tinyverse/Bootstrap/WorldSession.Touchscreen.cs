using System;
using Tinyverse.Avatars;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Tinyverse.Bootstrap
{
    // Moving and looking by finger (SPEC_ANDROID 4.2): the joystick and the Fly, Up and Down buttons feed the avatar's
    // input, a looking finger and a pinch drive the orbit camera, a tap clicks (World/TouchInput.cs).
    public sealed partial class WorldSession
    {
        ExternalAvatarControls touchscreenControls;
        TouchscreenController touchscreen;

        /// <summary>The finger controller (joystick, look, pinch), once the local avatar and camera exist.</summary>
        public TouchscreenController Touchscreen => touchscreen;

        /// <summary>What the joystick and buttons set, which the avatar adds to the keyboard.</summary>
        public ExternalAvatarControls TouchscreenControls => touchscreenControls ??= new ExternalAvatarControls();

        /// <summary>
        /// Whether the on-screen touchscreen controls are shown, when set; null uses the default rule. The default is the
        /// UI's input mode (SPEC_ANDROID 4.1: a finger switches to touchscreen, a key press or mouse move back to desktop,
        /// set by <c>PhoneUiGlue</c>). Without a UI: on a phone, or after a finger has been used.
        /// </summary>
        public Func<bool> TouchscreenModeOverride { get; set; }

        bool TouchscreenControlsShown =>
            TouchscreenModeOverride != null ? TouchscreenModeOverride()
            : ui != null ? ui.IsTouchscreen
            : Application.isMobilePlatform || (touchscreen != null && touchscreen.SeenTouch);

        /// <summary>The avatar's input with the joystick and buttons added; idle they change nothing.</summary>
        ILocalAvatarInput WrapTouchscreenInput(ILocalAvatarInput inner) => new LayeredAvatarInput(inner, TouchscreenControls);

        void TouchscreenSetUp()
        {
            if (touchscreen != null || camera == null || root == null || Orbit == null) return;
            var go = new GameObject("Touchscreen");
            go.transform.SetParent(root.transform, false);
            touchscreen = go.AddComponent<TouchscreenController>();
            touchscreen.Controls = TouchscreenControls;
            touchscreen.Orbit = Orbit;
            if (ui == null) return;
            // A finger that lands on UI, or on a build handle or the Place tool, is not the camera's or the joystick's.
            touchscreen.IsOverUI = p => ui.IsPointerOverUIAt(p) || (build != null && build.ClaimsFinger(p));
            touchscreen.Suspended = () => build != null && build.IsFingerGestureActive;
            touchscreen.Active = () => ui.Screen == UIScreen.Hud && !ui.IsTextInputFocused && !ui.IsModalOpen;
            var controls = ui.Hud.Touch;
            touchscreen.Changed += () =>
                controls.SetJoystick(touchscreen.Gestures.JoystickActive, touchscreen.Gestures.JoystickOrigin,
                    touchscreen.Gestures.JoystickThumb, touchscreen.Gestures.JoystickRadiusPx);
            Action fly = () => { if (ControlsLive) TouchscreenControls.ToggleFly(); };
            Action<bool> up = held => TouchscreenControls.Up = held && ControlsLive;
            Action<bool> down = held => TouchscreenControls.Down = held && ControlsLive;
            controls.FlyPressed += fly;
            controls.UpChanged += up;
            controls.DownChanged += down;
            unsubscribe.Add(() =>
            {
                controls.FlyPressed -= fly;
                controls.UpChanged -= up;
                controls.DownChanged -= down;
            });
        }

        bool ControlsLive => LocalAvatar != null && LocalAvatar.InputEnabled;

        void TouchscreenTick()
        {
            if (ui == null || touchscreen == null) return;
            var controls = ui.Hud.Touch;
            touchscreen.DpScaleOverride = TouchDpScale();
            controls.SetVisible(TouchscreenControlsShown);
            controls.SetFlying(LocalAvatar != null && LocalAvatar.IsFlying);
        }

        void TouchscreenDispose()
        {
            touchscreenControls?.Reset();
            if (ui != null && touchscreen != null)
            {
                ui.Hud.Touch.SetJoystick(false, default, default, 0f);
                ui.Hud.Touch.SetVisible(false);
            }
            if (touchscreen != null) UnityEngine.Object.Destroy(touchscreen.gameObject);
            touchscreen = null;
        }
    }
}
