using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Exact extents of the prim shapes, worked out from the shape's geometry instead of its axis-aligned
    /// bounding box (which overshoots for a rotated sphere, cylinder or cone). Allocation-free and cheap
    /// enough to call every frame for hundreds of prims.
    /// </summary>
    public static class PrimBounds
    {
        /// <summary>
        /// How far the highest point of a prim lies above its centre, metres, for a prim with this shape,
        /// world rotation and visible scale (the transform's scale: a plane's Y is ignored).
        /// </summary>
        public static float TopAboveCentre(PrimShape shape, Quaternion rotation, Vector3 scale) =>
            Extent(shape, rotation, scale, Vector3.up);

        /// <summary>
        /// How far a prim reaches from its centre along the unit direction <paramref name="dir"/> (its support
        /// distance), metres. With <see cref="Vector3.up"/> this is <see cref="TopAboveCentre"/>.
        /// </summary>
        public static float Extent(PrimShape shape, Quaternion rotation, Vector3 scale, Vector3 dir)
        {
            // The direction in the shape's local frame, scaled by the half extents: the local point p (in the
            // unit cube's -1..1 coordinates) then reaches a0 p.x + a1 p.y + a2 p.z along dir.
            var local = Quaternion.Inverse(rotation) * dir;
            float a0 = local.x * 0.5f * scale.x;
            float a1 = local.y * 0.5f * scale.y;
            float a2 = local.z * 0.5f * scale.z;

            switch (shape)
            {
                case PrimShape.Sphere:
                    // An ellipsoid's support.
                    return Mathf.Sqrt(a0 * a0 + a1 * a1 + a2 * a2);
                case PrimShape.Cylinder:
                    // The higher rim: the axis' half length plus the end disc's (ellipse) support.
                    return Mathf.Abs(a1) + Mathf.Sqrt(a0 * a0 + a2 * a2);
                case PrimShape.Cone:
                    // Apex at local +Y, base disc at -Y: whichever is higher.
                    return Mathf.Max(a1, -a1 + Mathf.Sqrt(a0 * a0 + a2 * a2));
                case PrimShape.Wedge:
                    // Corners: four at the bottom, two on top at -Z.
                    return Mathf.Max(-a1 + Mathf.Abs(a0) + Mathf.Abs(a2), a1 + Mathf.Abs(a0) - a2);
                case PrimShape.Plane:
                    // Flat in local XZ.
                    return Mathf.Abs(a0) + Mathf.Abs(a2);
                default:
                    return Mathf.Abs(a0) + Mathf.Abs(a1) + Mathf.Abs(a2);
            }
        }

        /// <summary>The highest point of a transform's prim, world Y.</summary>
        public static float TopOf(PrimShape shape, Transform tf)
        {
            tf.GetPositionAndRotation(out var p, out var q);
            return p.y + TopAboveCentre(shape, q, tf.lossyScale);
        }
    }
}
