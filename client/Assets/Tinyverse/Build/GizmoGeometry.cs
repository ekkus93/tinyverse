using System;
using UnityEngine;

namespace Tinyverse.Building
{
    /// <summary>
    /// Shape of the gizmos in units of the gizmo size, and picking against them by pure ray maths (the gizmo has
    /// no colliders, so it never interferes with placement or selection rays).
    /// </summary>
    public static class GizmoGeometry
    {
        public const float ShaftStart = 0.15f;
        public const float ArrowLength = 1f;
        public const float ArrowHeadLength = 0.22f;
        public const float ArrowHeadRadius = 0.07f;
        public const float ShaftRadius = 0.018f;
        public const float AxisPickRadius = 0.09f;

        public const float PlaneHandleMin = 0.25f;
        public const float PlaneHandleMax = 0.5f;

        public const float RingRadius = 1f;
        public const float RingTube = 0.016f;
        public const float RingPickTolerance = 0.08f;
        public const int RingPickSegments = 64;

        public const float ScaleHandleDistance = 0.92f;
        public const float ScaleCubeHalf = 0.07f;
        public const float UniformCubeHalf = 0.1f;
        public const float UniformPickRadius = 0.16f;

        public static int AxisIndex(BuildHandle h)
        {
            switch (h)
            {
                case BuildHandle.MoveX: case BuildHandle.MoveYZ: case BuildHandle.RotateX: case BuildHandle.ScaleX: return 0;
                case BuildHandle.MoveY: case BuildHandle.MoveXZ: case BuildHandle.RotateY: case BuildHandle.ScaleY: return 1;
                case BuildHandle.MoveZ: case BuildHandle.MoveXY: case BuildHandle.RotateZ: case BuildHandle.ScaleZ: return 2;
                default: return -1;
            }
        }

        public static bool IsMoveAxis(BuildHandle h) => h == BuildHandle.MoveX || h == BuildHandle.MoveY || h == BuildHandle.MoveZ;
        public static bool IsMovePlane(BuildHandle h) => h == BuildHandle.MoveXY || h == BuildHandle.MoveYZ || h == BuildHandle.MoveXZ;
        public static bool IsRotate(BuildHandle h) => h == BuildHandle.RotateX || h == BuildHandle.RotateY || h == BuildHandle.RotateZ;
        public static bool IsScaleAxis(BuildHandle h) => h == BuildHandle.ScaleX || h == BuildHandle.ScaleY || h == BuildHandle.ScaleZ;

        static readonly BuildHandle[] moveAxes = { BuildHandle.MoveX, BuildHandle.MoveY, BuildHandle.MoveZ };
        static readonly BuildHandle[] movePlanes = { BuildHandle.MoveYZ, BuildHandle.MoveXZ, BuildHandle.MoveXY };
        static readonly BuildHandle[] rings = { BuildHandle.RotateX, BuildHandle.RotateY, BuildHandle.RotateZ };
        static readonly BuildHandle[] scaleAxes = { BuildHandle.ScaleX, BuildHandle.ScaleY, BuildHandle.ScaleZ };

        /// <summary>
        /// The handle under the ray, nearest the camera first. <paramref name="axes"/> orients the gizmo
        /// (identity for the world-aligned move and rotate gizmos, the prim's rotation for scale).
        /// </summary>
        public static BuildHandle Pick(BuildTool tool, Vector3 center, Quaternion axes, float size, Ray ray,
            bool hideScaleY = false)
        {
            var best = BuildHandle.None;
            float bestT = float.PositiveInfinity;
            void Consider(BuildHandle h, float t)
            {
                if (t < bestT)
                {
                    bestT = t;
                    best = h;
                }
            }

            switch (tool)
            {
                case BuildTool.Move:
                    for (int i = 0; i < 3; i++)
                    {
                        var a = axes * BuildMath.Axis(i);
                        float d = BuildMath.RaySegmentDistance(ray, center + a * (ShaftStart * size), center + a * (ArrowLength * size), out float t);
                        if (d <= AxisPickRadius * size) Consider(moveAxes[i], t);
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        var n = axes * BuildMath.Axis(i);
                        var u = axes * BuildMath.Axis((i + 1) % 3);
                        var v = axes * BuildMath.Axis((i + 2) % 3);
                        if (!BuildMath.RayPlane(ray, center, n, out var hit)) continue;
                        var local = (hit - center) / size;
                        float lu = Vector3.Dot(local, u), lv = Vector3.Dot(local, v);
                        if (lu >= PlaneHandleMin && lu <= PlaneHandleMax && lv >= PlaneHandleMin && lv <= PlaneHandleMax)
                            Consider(movePlanes[i], (hit - ray.origin).magnitude);
                    }
                    break;

                case BuildTool.Rotate:
                    for (int i = 0; i < 3; i++)
                    {
                        if (RingDistance(ray, center, axes * BuildMath.Axis(i), RingRadius * size, out float t, out _) <= RingPickTolerance * size)
                            Consider(rings[i], t);
                    }
                    break;

                case BuildTool.Scale:
                    for (int i = 0; i < 3; i++)
                    {
                        if (i == 1 && hideScaleY) continue;
                        var a = axes * BuildMath.Axis(i);
                        float d = BuildMath.RaySegmentDistance(ray, center + a * (ShaftStart * size), center + a * ((ScaleHandleDistance + ScaleCubeHalf) * size), out float t);
                        if (d <= AxisPickRadius * size) Consider(scaleAxes[i], t);
                    }
                    {
                        float d = BuildMath.RayPointDistance(ray, center, out float t);
                        if (d <= UniformPickRadius * size) Consider(BuildHandle.ScaleUniform, t - UniformPickRadius * size);
                    }
                    break;
            }
            return best;
        }

        /// <summary>
        /// A finger's grab radius in dp (SPEC_ANDROID 5): the handle nearest the finger within this distance on the
        /// screen is picked, not the one a ray hits exactly.
        /// </summary>
        public const float TouchPickRadiusDp = 48f;

        /// <summary>
        /// A plane handle the finger is inside wins over the axes unless an axis is closer than this fraction of the
        /// radius (the plane squares sit between the axes, so an axis is always some way off inside one).
        /// </summary>
        public const float PlaneInsideAxisBias = 0.35f;

        /// <summary>The uniform-scale handle's screen distance is multiplied by this: it wins over axes beside it.</summary>
        public const float UniformDistanceFactor = 0.5f;

        /// <summary>
        /// The handle nearest <paramref name="point"/> (screen pixels) within <paramref name="radiusPx"/>, by distance on the
        /// screen: to the projected shaft of an axis, the projected ring, the projected square of a plane handle (only inside
        /// it) or the projected centre (uniform scale). <paramref name="project"/> maps a world point to screen x, y and the
        /// depth in z (zero or less: behind the camera, so the handle is not pickable). Same layout as <see cref="Pick"/>.
        /// </summary>
        public static BuildHandle PickScreen(BuildTool tool, Vector3 center, Quaternion axes, float size,
            Func<Vector3, Vector3> project, Vector2 point, float radiusPx, bool hideScaleY = false)
        {
            var best = BuildHandle.None;
            float bestD = radiusPx;
            void Consider(BuildHandle h, float d)
            {
                if (d <= bestD)
                {
                    bestD = d;
                    best = h;
                }
            }
            bool Proj(Vector3 w, out Vector2 s)
            {
                var v = project(w);
                s = new Vector2(v.x, v.y);
                return v.z > 0f;
            }
            float Segment(Vector3 a, Vector3 b)
            {
                if (!Proj(a, out var sa) || !Proj(b, out var sb)) return float.PositiveInfinity;
                return PointSegmentDistance(point, sa, sb);
            }

            switch (tool)
            {
                case BuildTool.Move:
                    for (int i = 0; i < 3; i++)
                    {
                        var a = axes * BuildMath.Axis(i);
                        Consider(moveAxes[i], Segment(center + a * (ShaftStart * size), center + a * (ArrowLength * size)));
                    }
                    // A plane square is picked only with the finger inside it, and then unless an axis is right under the
                    // finger. Of squares that overlap on the screen, the one nearer the camera.
                    if (best == BuildHandle.None || bestD > radiusPx * PlaneInsideAxisBias)
                    {
                        BuildHandle inside = BuildHandle.None;
                        float insideDepth = float.PositiveInfinity;
                        for (int i = 0; i < 3; i++)
                        {
                            var u = axes * BuildMath.Axis((i + 1) % 3);
                            var v = axes * BuildMath.Axis((i + 2) % 3);
                            float lo = PlaneHandleMin * size, hi = PlaneHandleMax * size;
                            if (!Proj(center + u * lo + v * lo, out var c0) || !Proj(center + u * hi + v * lo, out var c1)
                                || !Proj(center + u * hi + v * hi, out var c2) || !Proj(center + u * lo + v * hi, out var c3)) continue;
                            if (!InsideQuad(point, c0, c1, c2, c3)) continue;
                            float depth = project(center + (u + v) * ((lo + hi) * 0.5f)).z;
                            if (depth < insideDepth)
                            {
                                insideDepth = depth;
                                inside = movePlanes[i];
                            }
                        }
                        if (inside != BuildHandle.None) best = inside;
                    }
                    break;

                case BuildTool.Rotate:
                    for (int i = 0; i < 3; i++)
                        Consider(rings[i], RingScreenDistance(center, axes * BuildMath.Axis(i), RingRadius * size, project, point));
                    break;

                case BuildTool.Scale:
                    for (int i = 0; i < 3; i++)
                    {
                        if (i == 1 && hideScaleY) continue;
                        var a = axes * BuildMath.Axis(i);
                        Consider(scaleAxes[i], Segment(center + a * (ShaftStart * size), center + a * ((ScaleHandleDistance + ScaleCubeHalf) * size)));
                    }
                    // The centre handle counts as twice as near: the three axes all start beside it and a fingertip covers them.
                    if (Proj(center, out var sc)) Consider(BuildHandle.ScaleUniform, (sc - point).magnitude * UniformDistanceFactor);
                    break;
            }
            return best;
        }

        static float RingScreenDistance(Vector3 center, Vector3 axis, float radius, Func<Vector3, Vector3> project, Vector2 point)
        {
            var a = axis.normalized;
            var u = Vector3.Cross(a, Mathf.Abs(a.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(a, u);
            float best = float.PositiveInfinity;
            var p0 = project(center + u * radius);
            var prev = new Vector2(p0.x, p0.y);
            bool prevOk = p0.z > 0f;
            for (int k = 1; k <= RingPickSegments; k++)
            {
                float ang = k * (Mathf.PI * 2f / RingPickSegments);
                var pk = project(center + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * radius);
                var cur = new Vector2(pk.x, pk.y);
                bool ok = pk.z > 0f;
                if (ok && prevOk) best = Mathf.Min(best, PointSegmentDistance(point, prev, cur));
                prev = cur;
                prevOk = ok;
            }
            return best;
        }

        /// <summary>Distance from a point to a segment in 2D.</summary>
        public static float PointSegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float len2 = ab.sqrMagnitude;
            float t = len2 > 1e-9f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2) : 0f;
            return (p - (a + ab * t)).magnitude;
        }

        static bool InsideQuad(Vector2 p, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            bool pos = false, neg = false;
            void Side(Vector2 s, Vector2 e)
            {
                float cross = (e.x - s.x) * (p.y - s.y) - (e.y - s.y) * (p.x - s.x);
                if (cross > 0f) pos = true;
                else if (cross < 0f) neg = true;
            }
            Side(a, b);
            Side(b, c);
            Side(c, d);
            Side(d, a);
            return !(pos && neg);
        }

        /// <summary>Distance from a ray to a ring (circle around <paramref name="axis"/>), with the ring point nearest the ray.</summary>
        public static float RingDistance(Ray ray, Vector3 center, Vector3 axis, float radius, out float rayT, out Vector3 ringPoint)
        {
            var a = axis.normalized;
            var u = Vector3.Cross(a, Mathf.Abs(a.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(a, u);
            float best = float.PositiveInfinity;
            rayT = 0f;
            ringPoint = center + u * radius;
            var prev = center + u * radius;
            for (int k = 1; k <= RingPickSegments; k++)
            {
                float ang = k * (Mathf.PI * 2f / RingPickSegments);
                var p = center + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * radius;
                float d = BuildMath.RaySegmentDistance(ray, prev, p, out float t, out var onSegment);
                if (d < best)
                {
                    best = d;
                    rayT = t;
                    ringPoint = onSegment;
                }
                prev = p;
            }
            // Push the chord point back onto the circle.
            var off = ringPoint - center;
            off -= a * Vector3.Dot(off, a);
            if (off.sqrMagnitude > 1e-12f) ringPoint = center + off.normalized * radius;
            return best;
        }
    }
}
