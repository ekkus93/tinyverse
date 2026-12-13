using System;
using Tinyverse.Avatars;
using Tinyverse.Building;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    // Moving and looking by finger (SPEC_ANDROID 4.2): the joystick and the Fly, Up and Down buttons feed the avatar's
    // input, a looking finger and a pinch drive the orbit camera, a tap clicks (World/TouchInput.cs).
    //
    // Build mode by finger (SPEC_ANDROID 5): what the build tools need from the UI and the finger controller. The
    // controller itself does the tapping, handle picking and placing (Build/BuildController.cs); the fingers' side of
    // "suspend the camera and joystick while a build gesture is active" is TouchscreenController.Suspended and the
    // claim made in SetUp below.
    //
    // Every key and modifier build mode uses, and its button or gesture on a touchscreen:
    //   1 2 3 4 5 (Place, Select, Move, Rotate, Scale)  the tool row of the build panel
    //   G (snapping)                                    the Snap to grid toggle
    //   Delete, Backspace                               the Delete button (quick row on a touchscreen, and the inspector's)
    //   Ctrl+D (duplicate)                              the Duplicate button (likewise)
    //   Ctrl+Z, Ctrl+Y, Ctrl+Shift+Z (undo, redo)       the Undo and Redo buttons in the panel header
    //   Shift+click (add to or remove from the picks)   the Multi toggle (also on desktop)
    //   click (select), click on nothing (clear)        tap an object, tap empty ground
    //   left-drag a gizmo handle                        drag the handle with a finger (picked within 48 dp)
    //   click to place                                  put a finger down: the preview follows it, lift to place
    //   Escape (cancel a drag, else deselect)           a second finger cancels a drag or placement; tap empty ground to deselect
    //   B (build mode), P (people), Esc (menu)          the HUD shortcut row (A1); the back button
    //   Enter in text fields, arrows and Shift in the vector fields   the soft keyboard and the fields themselves
    internal sealed class TouchscreenGlue
    {
        readonly UIRoot ui;
        readonly Camera camera;
        readonly Transform root;
        readonly ISessionView view;
        readonly Subscriptions subs;
        readonly Func<BuildController> build;
        ExternalAvatarControls controls;
        TouchscreenController controller;

        public TouchscreenGlue(UIRoot ui, Camera camera, Transform root, ISessionView view, Subscriptions subs, Func<BuildController> build)
        {
            this.ui = ui;
            this.camera = camera;
            this.root = root;
            this.view = view;
            this.subs = subs;
            this.build = build;
        }

        /// <summary>The input the build tools own, when the session made it (null when a test supplies its own); it gets the dp scale.</summary>
        public InputSystemBuildInput TapBuildInput { get; set; }

        /// <summary>The input the touch controller owns, when the session made it; it gets the dp scale.</summary>
        public InputSystemTouchInput TapTouchInput { get; set; }

        /// <summary>The finger controller (joystick, look, pinch), once the local avatar and camera exist.</summary>
        public TouchscreenController Controller => controller;

        /// <summary>What the joystick and buttons set, which the avatar adds to the keyboard.</summary>
        public ExternalAvatarControls Controls => controls ??= new ExternalAvatarControls();

        /// <summary>
        /// Whether the on-screen touchscreen controls are shown, when set; null uses the default rule. The default is the
        /// UI's input mode (SPEC_ANDROID 4.1: a finger switches to touchscreen, a key press or mouse move back to desktop,
        /// set by <c>PhoneUiGlue</c>). Without a UI: on a phone, or after a finger has been used.
        /// </summary>
        public Func<bool> ModeOverride { get; set; }

        bool ControlsShown =>
            ModeOverride != null ? ModeOverride()
            : ui != null ? ui.IsTouchscreen
            : Application.isMobilePlatform || (controller != null && controller.SeenTouch);

        /// <summary>The avatar's input with the joystick and buttons added; idle they change nothing.</summary>
        public ILocalAvatarInput WrapInput(ILocalAvatarInput inner) => new LayeredAvatarInput(inner, Controls);

        /// <summary>Creates the finger controller once the local avatar and the camera exist.</summary>
        public void SetUp()
        {
            if (controller != null || camera == null || root == null || view.Orbit == null) return;
            var go = new GameObject("Touchscreen");
            go.transform.SetParent(root, false);
            controller = go.AddComponent<TouchscreenController>();
            controller.Controls = Controls;
            controller.Orbit = view.Orbit;
            if (ui == null) return;
            // A finger that lands on UI, or on a build handle or the Place tool, is not the camera's or the joystick's.
            controller.IsOverUI = p => ui.IsPointerOverUIAt(p) || (build() != null && build().ClaimsFinger(p));
            controller.Suspended = () => build() != null && build().IsFingerGestureActive;
            controller.Active = () => ui.Screen == UIScreen.Hud && !ui.IsTextInputFocused && !ui.IsModalOpen;
            // With a sheet open, the joystick's zone is a share of the world left of it, not of the whole screen.
            controller.WorldRight = () => ui.OpenSheetLeftPx;
            var touch = ui.Hud.Touch;
            controller.Changed += () =>
                touch.SetJoystick(controller.Gestures.JoystickActive, controller.Gestures.JoystickOrigin,
                    controller.Gestures.JoystickThumb, controller.Gestures.JoystickRadiusPx);
            Action fly = () => { if (ControlsLive) Controls.ToggleFly(); };
            Action<bool> up = held => Controls.Up = held && ControlsLive;
            Action<bool> down = held => Controls.Down = held && ControlsLive;
            touch.FlyPressed += fly;
            touch.UpChanged += up;
            touch.DownChanged += down;
            subs.Add(() =>
            {
                touch.FlyPressed -= fly;
                touch.UpChanged -= up;
                touch.DownChanged -= down;
            });
        }

        bool ControlsLive => view.LocalAvatar != null && view.LocalAvatar.InputEnabled;

        /// <summary>The build tools' side of build by finger: what is UI, what the joystick keeps, the Multi toggle.</summary>
        public void WireBuild(BuildController tools, BuildPanel panel)
        {
            tools.IsPositionOverUI = ui.IsPointerOverUIAt;
            // The Place tool leaves the joystick's zone to the joystick (narrower with a sheet open, see SetUp).
            tools.IsFingerReserved = p => controller != null && controller.Gestures.InJoystickZone(p);
            // A thumb resting on the joystick does not stop the other hand building (AR7, the A54 on December 12).
            if (TapBuildInput != null)
            {
                TapBuildInput.IsRestingZone = p => controller != null && controller.Gestures.InJoystickZone(p);
                TapBuildInput.IsGestureActive = () => tools.IsFingerGestureActive;
            }

            subs.On<Action<bool>>(h => panel.MultiSelectChanged += h, h => panel.MultiSelectChanged -= h, on => tools.MultiSelect = on);
            Action<bool> shown = on => panel.SetMultiSelect(on);
            tools.MultiSelectChanged += shown;
            subs.Add(() => tools.MultiSelectChanged -= shown);
            panel.SetMultiSelect(tools.MultiSelect);
        }

        /// <summary>
        /// Pixels per dp for every touch size (joystick radius, tap slop, build hit areas): the density scale the UI
        /// itself uses (<c>clamp(dpi/160, 0.75, 4)</c>, with <c>--ui-dpi</c> honoured), so a dp is one physical size
        /// everywhere. Without a UI, or on a desktop with no density mode, the screen's own dpi.
        /// </summary>
        float DpScale() => ui != null && ui.DpScale > 0f ? ui.DpScale : TouchscreenController.ScreenDpScale();

        /// <summary>Gives the build tools and the tap inputs the dp scale (every frame, so a UI scale change follows).</summary>
        public void TickBuild()
        {
            var tools = build();
            if (tools == null) return;
            float dp = DpScale();
            tools.DpScale = dp;
            if (TapBuildInput != null) TapBuildInput.DpScaleOverride = dp;
            if (TapTouchInput != null) TapTouchInput.DpScaleOverride = dp;
        }

        public void Tick()
        {
            if (ui == null || controller == null) return;
            var touch = ui.Hud.Touch;
            controller.DpScaleOverride = DpScale();
            touch.SetVisible(ControlsShown);
            touch.SetFlying(view.LocalAvatar != null && view.LocalAvatar.IsFlying);
        }

        public void Dispose()
        {
            controls?.Reset();
            if (ui != null && controller != null)
            {
                ui.Hud.Touch.SetJoystick(false, default, default, 0f);
                ui.Hud.Touch.SetVisible(false);
            }
            if (controller != null) UnityEngine.Object.Destroy(controller.gameObject);
            controller = null;
        }
    }
}
