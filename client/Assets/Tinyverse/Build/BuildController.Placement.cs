using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    // Gizmo layout, picking and placement (BuildController is split across BuildController*.cs).
    public sealed partial class BuildController
    {
        // ------------------------------------------------------------------ gizmo layout

        Vector3 gizmoCenter;
        Quaternion gizmoAxes = Quaternion.identity;
        float gizmoSize = 1f;
        bool gizmoHideY;

        void LayoutGizmo()
        {
            if (gizmo == null) return;
            bool show = enabledFlag && selected.HasValue && Camera != null
                        && (tool == BuildTool.Move || tool == BuildTool.Rotate || tool == BuildTool.Scale);
            GameObject go = null;
            PrimData data = default;
            if (show)
            {
                go = registry.GetGameObject(selected.Value);
                show = go != null && registry.TryGet(selected.Value, out data) && Editable(data);
            }
            if (!show)
            {
                gizmo.Hide();
                return;
            }
            var tf = go.transform;
            gizmoCenter = tf.position;
            gizmoAxes = tool == BuildTool.Scale ? tf.rotation : Quaternion.identity;
            gizmoSize = GizmoSize(gizmoCenter);
            gizmoHideY = data.Shape == PrimShape.Plane;
            gizmo.Show(tool, gizmoCenter, gizmoAxes, gizmoSize, gizmoHideY);
            gizmo.SetHover(dragging ? dragHandle : hovered);
        }

        float GizmoSize(Vector3 p)
        {
            var cam = Camera;
            var ct = cam.transform;
            return BuildMath.ScreenConstantSize(cam.orthographic, cam.fieldOfView, cam.orthographicSize, ct.position,
                ct.forward, p, GizmoScreenFraction);
        }

        // ------------------------------------------------------------------ picking

        int RaycastSorted(Ray ray)
        {
            Physics.SyncTransforms();
            int n = Physics.RaycastNonAlloc(ray, hitBuffer, BuildMath.MaxRayDistance, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hitBuffer, 0, n, byDistance);
            return n;
        }

        bool IsSurface(Collider c)
        {
            if (IsPlacementSurface != null) return IsPlacementSurface(c);
            return !c.isTrigger && !(c is CharacterController) && !(c is CapsuleCollider);
        }

        /// <summary>The prim under the ray, or null. Non-prim surfaces (the ground) block; avatars do not.</summary>
        ulong? PickPrim(Ray ray)
        {
            int n = RaycastSorted(ray);
            for (int i = 0; i < n; i++)
            {
                var c = hitBuffer[i].collider;
                if (registry.TryGetId(c, out var id)) return id;
                if (IsSurface(c)) return null;
            }
            return null;
        }

        bool SurfaceHit(Ray ray, out RaycastHit hit)
        {
            int n = RaycastSorted(ray);
            for (int i = 0; i < n; i++)
            {
                var c = hitBuffer[i].collider;
                if (registry.TryGetId(c, out _) || IsSurface(c))
                {
                    hit = hitBuffer[i];
                    return true;
                }
            }
            hit = default;
            return false;
        }

        // ------------------------------------------------------------------ placement

        PrimData NewPrim()
        {
            return new PrimData
            {
                Id = 0,
                Name = "",
                Text = "",
                Shape = CurrentShape,
                Material = CurrentMaterial,
                Rotation = BuildMath.Normalised(PlaceRotation),
                Scale = BuildMath.ClampScale(PlaceScale, limits.MinScale, limits.MaxScale),
                Color = CurrentColor,
                Solid = true,
                Locked = false,
            };
        }

        /// <summary>
        /// The first surface straight below a point (the ground, or a surface under it), for resting something
        /// there. Returns false, and the point itself, when no surface is below it.
        /// </summary>
        public bool TryGroundBelow(Vector3 point, out Vector3 ground)
        {
            if (SurfaceHit(new Ray(point + Vector3.up * 0.5f, Vector3.down), out var hit))
            {
                ground = hit.point;
                return true;
            }
            ground = point;
            return false;
        }

        /// <summary>Where a click with this ray would place the current shape.</summary>
        public PrimData ComputePlacement(Ray ray, out bool onSurface)
        {
            var d = NewPrim();
            float step = snap ? MoveSnap : 0f;
            onSurface = SurfaceHit(ray, out var hit);
            if (onSurface)
            {
                var n = hit.normal.sqrMagnitude > 1e-6f ? hit.normal.normalized : Vector3.up;
                if (AlignToSurface) d.Rotation = Quaternion.FromToRotation(Vector3.up, n) * d.Rotation;
                d.Position = BuildMath.RestingCentre(d.Shape, d.Scale, d.Rotation, hit.point, n, step);
            }
            else
            {
                d.Position = BuildMath.Snap(ray.GetPoint(FloatDistance), step);
            }
            return d;
        }

        void UpdatePreview(Ray ray)
        {
            previewData = ComputePlacement(ray, out _);
            previewValid = CanBuild && BuildMath.InBounds(previewData.Position, limits.BoundsMin, limits.BoundsMax);
            previewFilter.sharedMesh = PrimMeshes.Get(previewData.Shape);
            var tf = preview.transform;
            tf.SetPositionAndRotation(previewData.Position, previewData.Rotation);
            tf.localScale = BuildMath.VisibleScale(previewData.Shape, previewData.Scale);
            block.Clear();
            if (previewValid)
            {
                // PrimData.Color is sRGB; convert it as the registry does for its shader, so the preview matches the placed prim.
                var c = PrimMaterials.ToShaderColor(previewData.Color);
                block.SetVector(BuildAssets.ColorId, new Vector4(c.x, c.y, c.z, 0.5f));
            }
            else
            {
                block.SetColor(BuildAssets.ColorId, new Color(1f, 0.12f, 0.08f, 0.55f));
            }
            previewRenderer.SetPropertyBlock(block);
            if (!preview.activeSelf) preview.SetActive(true);
        }

        void TryPlace()
        {
            if (!CanBuild)
            {
                Refuse("You don't have permission to build here.");
                return;
            }
            if (!BuildMath.InBounds(previewData.Position, limits.BoundsMin, limits.BoundsMax))
            {
                Refuse("That is outside the world bounds.");
                return;
            }
            RequestCreate(previewData);
        }

        /// <summary>
        /// Places the current shape a little in front of the avatar, resting on whatever is below. Returns the
        /// request token, or 0 if refused.
        /// </summary>
        public int PlaceInFrontOfAvatar()
        {
            if (!CanBuild)
            {
                Refuse("You don't have permission to build here.");
                return 0;
            }
            if (AvatarPosition == null)
            {
                Refuse("No avatar position.");
                return 0;
            }
            var d = NewPrim();
            var pos = AvatarPosition();
            var fwd = AvatarForward != null ? AvatarForward() : Vector3.forward;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
            float reach = 1.5f + BuildMath.Support(d.Shape, d.Scale, d.Rotation, -fwd);
            var at = pos + fwd * reach;
            float step = snap ? MoveSnap : 0f;
            if (SurfaceHit(new Ray(at + Vector3.up * 3f, Vector3.down), out var hit) && hit.point.y <= pos.y + 2f)
                d.Position = BuildMath.RestingCentre(d.Shape, d.Scale, d.Rotation, hit.point, hit.normal, step);
            else
                d.Position = BuildMath.Snap(at + Vector3.up * BuildMath.Support(d.Shape, d.Scale, d.Rotation, Vector3.down), step);
            if (!BuildMath.InBounds(d.Position, limits.BoundsMin, limits.BoundsMax))
            {
                Refuse("That is outside the world bounds.");
                return 0;
            }
            return RequestCreate(d);
        }

        int RequestCreate(PrimData d)
        {
            d.Id = 0;
            int token = nextToken++;
            createTokens[token] = d;
            CreateRequested?.Invoke(d, token);
            return token;
        }

        void Refuse(string message) => Refused?.Invoke(message);
    }
}
