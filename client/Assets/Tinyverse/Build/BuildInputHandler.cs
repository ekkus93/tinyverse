using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// One frame of the build tools: turns the input frame into hovering, picking, handle grabs, placing and key
    /// commands. Owns the state of a finger placing an object and whether Ctrl is held.
    /// </summary>
    internal sealed class BuildInputHandler
    {
        readonly BuildController c;

        internal BuildInputHandler(BuildController c)
        {
            this.c = c;
        }

        internal bool CtrlHeld;
        internal bool FingerPlacing;
        bool fingerPlaceArmed;

        /// <summary>Runs one frame of the tools with the given input at time <paramref name="time"/> (seconds).</summary>
        internal void Step(BuildInputFrame f, float time)
        {
            c.now = time;
            c.Echoes.ProcessTimeouts();
            CtrlHeld = f.Ctrl;
            if (!c.enabledFlag || c.registry == null)
            {
                HideVisuals();
                return;
            }

            if (!(c.IsTextInputFocused?.Invoke() ?? false))
                HandleKeys(f);

            if (f.Cancel) CancelFingerGesture();

            var cam = c.Camera;
            bool hasRay = f.HasPointer && cam != null && TryRay(cam, f.Pointer, out _);
            Ray ray = hasRay ? cam.ScreenPointToRay(f.Pointer) : default;

            if (c.Drag.Dragging)
            {
                if (hasRay) c.Drag.Update(ray, f);
                if (c.Drag.Dragging && (f.PrimaryReleased || !f.PrimaryHeld)) c.Drag.End();
                c.Place.Hide();
                c.Gz.Layout();
                return;
            }

            bool touch = f.Touch;
            bool overUI = touch && c.IsPositionOverUI != null ? c.IsPositionOverUI(f.Pointer) : c.IsPointerOverUI?.Invoke() ?? false;
            bool usable = hasRay && !overUI;

            if (c.tool == BuildTool.Place)
            {
                c.Gz.Handles.Hide();
                c.Gz.Hovered = BuildHandle.None;
                if (touch)
                {
                    StepFingerPlace(f, ray, usable);
                    return;
                }
                FingerPlacing = false;
                if (usable)
                {
                    c.Place.Update(ray);
                    if (f.PrimaryPressed) c.Place.TryPlace();
                }
                else
                {
                    c.Place.Hide();
                }
                return;
            }

            FingerPlacing = false;
            c.Place.Hide();
            c.Gz.Layout();
            c.Gz.Hovered = BuildHandle.None;

            if (touch)
            {
                // No hover under a finger. It grabs the nearest handle on landing, and selects when it lifts as a tap.
                bool onHandle = false;
                if (usable && f.PrimaryPressed && c.Gz.Handles.Visible)
                {
                    var grabbed = c.PickHandleByScreen(f.Pointer);
                    onHandle = grabbed != BuildHandle.None;
                    // A quick tap lands and lifts in one frame: it grabs nothing, and like any tap on a handle selects nothing.
                    if (onHandle && f.PrimaryHeld)
                    {
                        c.Drag.TouchDrag = true;
                        c.Drag.Begin(grabbed, ray, f.Pointer);
                        if (!c.Drag.Dragging) c.Drag.TouchDrag = false;
                    }
                }
                c.Gz.Handles.SetHover(c.Gz.Hovered);
                if (usable && f.Tapped && !onHandle && !c.Drag.Dragging) ApplyPick(c.Place.PickPrim(ray), f);
                return;
            }

            if (usable && c.Gz.Handles.Visible)
                c.Gz.Hovered = GizmoGeometry.Pick(c.Gz.Handles.Mode, c.Gz.Center, c.Gz.Axes, c.Gz.Size, ray, c.Gz.HideY);
            c.Gz.Handles.SetHover(c.Gz.Hovered);

            if (usable && f.PrimaryPressed)
            {
                c.Drag.TouchDrag = false;
                if (c.Gz.Hovered != BuildHandle.None)
                    c.Drag.Begin(c.Gz.Hovered, ray, f.Pointer);
                else
                    ApplyPick(c.Place.PickPrim(ray), f);
            }
        }

        // Shift+click (or the Multi toggle) adds to or removes from the picked set; on nothing it keeps it.
        void ApplyPick(ulong? picked, BuildInputFrame f)
        {
            if (f.Shift || c.multiSelect) { if (picked.HasValue) c.TogglePick(picked.Value); }
            else c.Select(picked);
        }

        // The Place tool under a finger: the preview follows it while it is down, the object is placed where it lifts.
        // Lifting over the UI, or after the finger left the world, places nothing.
        void StepFingerPlace(BuildInputFrame f, Ray ray, bool usable)
        {
            if (!FingerPlacing)
            {
                c.Place.Hide();
                // A quick tap lands and lifts in one frame: pressed and released together, never held.
                if (usable && f.PrimaryPressed && (f.PrimaryHeld || f.PrimaryReleased) && !(c.IsFingerReserved?.Invoke(f.Pointer) ?? false))
                {
                    FingerPlacing = true;
                    fingerPlaceArmed = true;
                    c.Place.Update(ray);
                    if (f.PrimaryReleased) FinishFingerPlace();
                }
                return;
            }
            fingerPlaceArmed = usable;
            if (usable) c.Place.Update(ray);
            else c.Place.Hide();
            if (f.PrimaryReleased || !f.PrimaryHeld) FinishFingerPlace();
        }

        void FinishFingerPlace()
        {
            FingerPlacing = false;
            if (fingerPlaceArmed) c.Place.TryPlace();
            fingerPlaceArmed = false;
            c.Place.Hide();
        }

        static bool TryRay(Camera cam, Vector2 p, out Ray ray)
        {
            ray = default;
            var r = cam.pixelRect;
            if (r.width < 1f || r.height < 1f) return false;
            ray = cam.ScreenPointToRay(p);
            var d = ray.direction;
            return !(float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z)) && d.sqrMagnitude > 0.5f;
        }

        void HandleKeys(BuildInputFrame f)
        {
            var k = f.KeysPressed;
            if (k == BuildKeys.None) return;

            if ((k & BuildKeys.Escape) != 0)
            {
                if (c.Drag.Dragging || FingerPlacing) CancelFingerGesture();
                else c.Select(null);
                return;
            }
            if (c.Drag.Dragging) return;

            if (f.Ctrl)
            {
                if ((k & BuildKeys.Z) != 0)
                {
                    if (f.Shift) c.Redo();
                    else c.Undo();
                }
                if ((k & BuildKeys.Y) != 0) c.Redo();
                if ((k & BuildKeys.D) != 0) c.DuplicateSelection();
                return;
            }

            if ((k & BuildKeys.Digit1) != 0) c.Tool = BuildTool.Place;
            if ((k & BuildKeys.Digit2) != 0) c.Tool = BuildTool.Select;
            if ((k & BuildKeys.Digit3) != 0) c.Tool = BuildTool.Move;
            if ((k & BuildKeys.Digit4) != 0) c.Tool = BuildTool.Rotate;
            if ((k & BuildKeys.Digit5) != 0) c.Tool = BuildTool.Scale;
            if ((k & BuildKeys.G) != 0) c.SnapEnabled = !c.SnapEnabled;
            if ((k & (BuildKeys.Delete | BuildKeys.Backspace)) != 0) c.DeleteSelection();
        }

        // Escape, or a second finger: a drag puts the object back, a finger placement places nothing.
        void CancelFingerGesture()
        {
            if (c.Drag.Dragging) c.CancelDrag();
            FingerPlacing = false;
            fingerPlaceArmed = false;
            c.Place.Hide();
        }

        internal void HideVisuals()
        {
            FingerPlacing = false;
            c.Gz.Handles?.Hide();
            c.Place.Hide();
            c.Gz.Hovered = BuildHandle.None;
        }
    }
}
