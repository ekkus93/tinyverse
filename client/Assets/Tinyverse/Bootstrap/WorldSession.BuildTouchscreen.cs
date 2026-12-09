using System;
using Tinyverse.Avatars;
using Tinyverse.Building;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    // Build mode by finger (SPEC_ANDROID 5): what the build tools need from the UI and the finger controller. The
    // controller itself does the tapping, handle picking and placing (Build/BuildController.cs); the fingers' side of
    // "suspend the camera and joystick while a build gesture is active" is TouchscreenController.Suspended and the
    // claim made in WorldSession.Touchscreen.cs.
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
    //   Escape (cancel a drag, else deselect)           lift the finger to end a drag; tap empty ground to deselect
    //   B (build mode), P (people), Esc (menu)          the HUD shortcut row (A1); the back button
    //   Enter in text fields, arrows and Shift in the vector fields   the soft keyboard and the fields themselves
    public sealed partial class WorldSession
    {
        void WireBuildTouchscreen(BuildPanel panel)
        {
            build.IsPositionOverUI = ui.IsPointerOverUIAt;
            // The Place tool leaves the joystick's zone to the joystick.
            build.IsFingerReserved = p => touchscreen != null && p.x < Screen.width * touchscreen.Gestures.JoystickZone;

            UIOn<Action<bool>>(h => panel.MultiSelectChanged += h, h => panel.MultiSelectChanged -= h, on => build.MultiSelect = on);
            Action<bool> shown = on => panel.SetMultiSelect(on);
            build.MultiSelectChanged += shown;
            unsubscribe.Add(() => build.MultiSelectChanged -= shown);
            panel.SetMultiSelect(build.MultiSelect);
        }

        InputSystemBuildInput tapBuildInput;
        InputSystemTouchInput tapTouchInput;

        /// <summary>
        /// Pixels per dp for every touch size (joystick radius, tap slop, build hit areas): the density scale the UI
        /// itself uses (<c>clamp(dpi/160, 0.75, 4)</c>, with <c>--ui-dpi</c> honoured), so a dp is one physical size
        /// everywhere. Without a UI, or on a desktop with no density mode, the screen's own dpi.
        /// </summary>
        float TouchDpScale() => ui != null && ui.DpScale > 0f ? ui.DpScale : TouchscreenController.ScreenDpScale();

        void BuildTouchscreenTick()
        {
            if (build == null) return;
            float dp = TouchDpScale();
            build.DpScale = dp;
            if (tapBuildInput != null) tapBuildInput.DpScaleOverride = dp;
            if (tapTouchInput != null) tapTouchInput.DpScaleOverride = dp;
        }
    }
}
