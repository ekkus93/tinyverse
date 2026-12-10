using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>The transform gizmo's placement: where it sits on the selected prim, at constant screen size, and which handle is hovered or picked by a finger.</summary>
    internal sealed class BuildGizmo
    {
        readonly BuildController c;

        internal BuildGizmo(BuildController c, Transform parent)
        {
            this.c = c;
            Handles = new TransformGizmo(parent);
        }

        internal readonly TransformGizmo Handles;
        internal Vector3 Center;
        internal Quaternion Axes = Quaternion.identity;
        internal float Size = 1f;
        internal bool HideY;
        /// <summary>The handle under the pointer (none while a finger is down or in the Place tool).</summary>
        internal BuildHandle Hovered;

        internal void Layout()
        {
            if (Handles == null) return;
            bool show = c.enabledFlag && c.Sel.Selected.HasValue && c.Camera != null
                        && (c.tool == BuildTool.Move || c.tool == BuildTool.Rotate || c.tool == BuildTool.Scale);
            GameObject go = null;
            PrimData data = default;
            if (show)
            {
                go = c.registry.GetGameObject(c.Sel.Selected.Value);
                show = go != null && c.registry.TryGet(c.Sel.Selected.Value, out data) && c.Editable(data);
            }
            if (!show)
            {
                Handles.Hide();
                return;
            }
            var tf = go.transform;
            Center = tf.position;
            Axes = c.tool == BuildTool.Scale ? tf.rotation : Quaternion.identity;
            Size = SizeAt(Center);
            HideY = data.Shape == PrimShape.Plane;
            Handles.Show(c.tool, Center, Axes, Size, HideY);
            Handles.SetHover(c.Drag.Dragging ? c.Drag.Handle : Hovered);
        }

        internal float SizeAt(Vector3 p)
        {
            var cam = c.Camera;
            var ct = cam.transform;
            return BuildMath.ScreenConstantSize(cam.orthographic, cam.fieldOfView, cam.orthographicSize, ct.position,
                ct.forward, p, BuildController.GizmoScreenFraction);
        }

        float TouchRadiusPx()
        {
            float dp = c.DpScale > 0f ? c.DpScale : Mathf.Max(1f, Screen.dpi / 160f);
            return GizmoGeometry.TouchPickRadiusDp * dp;
        }

        /// <summary>The handle nearest a finger within 48 dp (scaled), by distance on the screen.</summary>
        internal BuildHandle PickByScreen(Vector2 position)
        {
            var cam = c.Camera;
            if (cam == null || Handles == null || !Handles.Visible) return BuildHandle.None;
            return GizmoGeometry.PickScreen(Handles.Mode, Center, Axes, Size,
                w => cam.WorldToScreenPoint(w), position, TouchRadiusPx(), HideY);
        }
    }
}
