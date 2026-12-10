using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// The Place tool: the translucent preview, what a click would place and where, and the raycasts that find the
    /// prim or surface under a pointer.
    /// </summary>
    internal sealed class BuildPlacement
    {
        readonly BuildController c;
        internal readonly GameObject Preview;
        readonly MeshFilter filter;
        readonly MeshRenderer renderer;
        readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        internal PrimData Data;
        internal bool Valid;

        static readonly RaycastHit[] hitBuffer = new RaycastHit[256];
        static readonly IComparer<RaycastHit> byDistance = Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance));

        internal BuildPlacement(BuildController c, Transform parent)
        {
            this.c = c;
            Preview = new GameObject("BuildPreview");
            Preview.transform.SetParent(parent, false);
            filter = Preview.AddComponent<MeshFilter>();
            renderer = Preview.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = BuildAssets.PreviewMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            Preview.SetActive(false);
        }

        internal bool Visible => Preview != null && Preview.activeSelf;

        int RaycastSorted(Ray ray)
        {
            Physics.SyncTransforms();
            int n = Physics.RaycastNonAlloc(ray, hitBuffer, BuildMath.MaxRayDistance, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hitBuffer, 0, n, byDistance);
            return n;
        }

        bool IsSurface(Collider col)
        {
            if (c.IsPlacementSurface != null) return c.IsPlacementSurface(col);
            return !col.isTrigger && !(col is CharacterController) && !(col is CapsuleCollider);
        }

        /// <summary>The prim under the ray, or null. Non-prim surfaces (the ground) block; avatars do not.</summary>
        internal ulong? PickPrim(Ray ray)
        {
            int n = RaycastSorted(ray);
            for (int i = 0; i < n; i++)
            {
                var col = hitBuffer[i].collider;
                if (c.registry.TryGetId(col, out var id)) return id;
                if (IsSurface(col)) return null;
            }
            return null;
        }

        internal bool SurfaceHit(Ray ray, out RaycastHit hit)
        {
            int n = RaycastSorted(ray);
            for (int i = 0; i < n; i++)
            {
                var col = hitBuffer[i].collider;
                if (c.registry.TryGetId(col, out _) || IsSurface(col))
                {
                    hit = hitBuffer[i];
                    return true;
                }
            }
            hit = default;
            return false;
        }

        PrimData NewPrim()
        {
            return new PrimData
            {
                Id = 0,
                Name = "",
                Text = "",
                Shape = c.CurrentShape,
                Material = c.CurrentMaterial,
                Rotation = BuildMath.Normalised(c.PlaceRotation),
                Scale = BuildMath.ClampScale(c.PlaceScale, c.limits.MinScale, c.limits.MaxScale),
                Color = c.CurrentColor,
                Solid = true,
                Locked = false,
            };
        }

        /// <summary>
        /// The first surface straight below a point (the ground, or a surface under it), for resting something
        /// there. Returns false, and the point itself, when no surface is below it.
        /// </summary>
        internal bool TryGroundBelow(Vector3 point, out Vector3 ground)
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
        internal PrimData ComputePlacement(Ray ray, out bool onSurface)
        {
            var d = NewPrim();
            float step = c.snap ? c.MoveSnap : 0f;
            onSurface = SurfaceHit(ray, out var hit);
            if (onSurface)
            {
                var n = hit.normal.sqrMagnitude > 1e-6f ? hit.normal.normalized : Vector3.up;
                if (c.AlignToSurface) d.Rotation = Quaternion.FromToRotation(Vector3.up, n) * d.Rotation;
                d.Position = BuildMath.RestingCentre(d.Shape, d.Scale, d.Rotation, hit.point, n, step);
            }
            else
            {
                d.Position = BuildMath.Snap(ray.GetPoint(BuildController.FloatDistance), step);
            }
            return d;
        }

        internal void Update(Ray ray)
        {
            Data = ComputePlacement(ray, out _);
            Valid = c.CanBuild && BuildMath.InBounds(Data.Position, c.limits.BoundsMin, c.limits.BoundsMax);
            filter.sharedMesh = PrimMeshes.Get(Data.Shape);
            var tf = Preview.transform;
            tf.SetPositionAndRotation(Data.Position, Data.Rotation);
            tf.localScale = BuildMath.VisibleScale(Data.Shape, Data.Scale);
            block.Clear();
            if (Valid)
            {
                // PrimData.Color is sRGB; convert it as the registry does for its shader, so the preview matches the placed prim.
                var rgb = PrimMaterials.ToShaderColor(Data.Color);
                block.SetVector(BuildAssets.ColorId, new Vector4(rgb.x, rgb.y, rgb.z, 0.5f));
            }
            else
            {
                block.SetColor(BuildAssets.ColorId, new Color(1f, 0.12f, 0.08f, 0.55f));
            }
            renderer.SetPropertyBlock(block);
            if (!Preview.activeSelf) Preview.SetActive(true);
        }

        internal void TryPlace()
        {
            if (!c.CanBuild)
            {
                c.Refuse("You don't have permission to build here.");
                return;
            }
            if (!BuildMath.InBounds(Data.Position, c.limits.BoundsMin, c.limits.BoundsMax))
            {
                c.Refuse("That is outside the world bounds.");
                return;
            }
            c.Bridge.RequestCreate(Data);
        }

        /// <summary>
        /// Places the current shape a little in front of the avatar, resting on whatever is below. Returns the
        /// request token, or 0 if refused.
        /// </summary>
        internal int PlaceInFrontOfAvatar()
        {
            if (!c.CanBuild)
            {
                c.Refuse("You don't have permission to build here.");
                return 0;
            }
            if (c.AvatarPosition == null)
            {
                c.Refuse("No avatar position.");
                return 0;
            }
            var d = NewPrim();
            var pos = c.AvatarPosition();
            var fwd = c.AvatarForward != null ? c.AvatarForward() : Vector3.forward;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
            float reach = 1.5f + BuildMath.Support(d.Shape, d.Scale, d.Rotation, -fwd);
            var at = pos + fwd * reach;
            float step = c.snap ? c.MoveSnap : 0f;
            if (SurfaceHit(new Ray(at + Vector3.up * 3f, Vector3.down), out var hit) && hit.point.y <= pos.y + 2f)
                d.Position = BuildMath.RestingCentre(d.Shape, d.Scale, d.Rotation, hit.point, hit.normal, step);
            else
                d.Position = BuildMath.Snap(at + Vector3.up * BuildMath.Support(d.Shape, d.Scale, d.Rotation, Vector3.down), step);
            if (!BuildMath.InBounds(d.Position, c.limits.BoundsMin, c.limits.BoundsMax))
            {
                c.Refuse("That is outside the world bounds.");
                return 0;
            }
            return c.Bridge.RequestCreate(d);
        }

        internal void Hide()
        {
            if (Preview != null && Preview.activeSelf) Preview.SetActive(false);
        }
    }
}
