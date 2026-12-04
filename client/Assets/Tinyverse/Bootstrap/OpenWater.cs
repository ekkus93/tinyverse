using System.Collections.Generic;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The water tests for <see cref="AvatarWater"/>.
    /// <para>
    /// The sea (<see cref="For"/>, <see cref="At"/>), in a world whose ground preset is "water": feet at the level of
    /// the ground plane (y = 0) and no solid object under them. Non-solid objects (a painted disc of shallows lying on
    /// the sea) and water objects do not count, so their water is still water.
    /// </para>
    /// <para>
    /// Water objects (<see cref="SurfaceFor"/>, <see cref="SurfaceAt"/>; SPEC 18): the surface is the highest point of
    /// the object's shape straight above or below the feet, found with a ray down onto its collider (a trigger, so
    /// it never blocks anyone). The feet swim when they are inside the object or at most
    /// <see cref="AvatarWater.SurfaceBand"/> above that surface, unless a solid object that is not water lies under
    /// them at the surface (a stepping stone, a pier): that is land. So is the ground of a world whose ground is not
    /// the sea, in a pond too shallow to swim in.
    /// </para>
    /// </summary>
    public static class OpenWater
    {
        public const string WaterGround = "water";

        /// <summary>How far above the ground plane the feet may be and still swim, metres.</summary>
        public const float SurfaceBand = AvatarWater.SurfaceBand;

        /// <summary>
        /// A solid surface at most this far under a water object's surface, at the feet, is land: the avatar wades or
        /// stands there instead of swimming, metres.
        /// </summary>
        public const float LandDepth = 0.2f;

        /// <summary>How far under a water object's bottom the feet may be and still count as inside it, metres.</summary>
        public const float BottomSlack = 0.05f;

        static readonly RaycastHit[] hits = new RaycastHit[16];
        static readonly List<Collider> waterColliders = new List<Collider>();

        /// <summary>The test for a world with <paramref name="groundPreset"/>, or null when its ground is not water.</summary>
        public static System.Func<Vector3, bool> For(string groundPreset, ObjectRegistry objects) =>
            groundPreset == WaterGround && objects != null ? p => At(p, objects) : (System.Func<Vector3, bool>)null;

        public static bool At(Vector3 feet, ObjectRegistry objects)
        {
            if (feet.y > SurfaceBand || feet.y < -0.5f) return false;
            // Straight down from just above the feet to below the plane: a solid object there is land.
            const float above = 0.3f;
            int n = Physics.RaycastNonAlloc(feet + Vector3.up * above, Vector3.down, hits, above + SurfaceBand + 0.1f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (objects.TryGetId(hits[i].collider, out _)) return false;
            return true;
        }

        /// <summary>
        /// The water-object surface test for <see cref="AvatarWater.Surface"/>. <paramref name="landGround"/>: the
        /// world's ground when it is land (null when it is the sea), so a pond only a little deeper than its floor is
        /// waded, not swum.
        /// </summary>
        public static System.Func<Vector3, float?> SurfaceFor(ObjectRegistry objects, GameObject landGround) =>
            SurfaceFor(objects, Ground(landGround));

        /// <summary>As above, with the land ground given as a test of colliders (the flat plane, or terrain chunks).</summary>
        public static System.Func<Vector3, float?> SurfaceFor(ObjectRegistry objects, System.Func<Collider, bool> isLandGround) =>
            objects == null ? (System.Func<Vector3, float?>)null : p => SurfaceAt(p, objects, isLandGround);

        /// <summary>
        /// The water tests of a world with terrain (SPEC 23.2): water objects, as on flat ground, with the terrain as
        /// land; and where the ground preset is the sea (<paramref name="sea"/>), the sea's surface at y = 0 over
        /// terrain deep enough under it (<see cref="SeaAt"/>).
        /// </summary>
        public static System.Func<Vector3, float?> SurfaceOverTerrain(ObjectRegistry objects, TerrainMap terrain, bool sea,
            System.Func<Collider, bool> isLandGround)
        {
            if (objects == null || terrain == null) return null;
            return p => SurfaceAt(p, objects, isLandGround) ?? (sea ? SeaAt(p, terrain, objects) : null);
        }

        /// <summary>
        /// The sea over terrain: its surface (y = 0) where the feet are at it or under it, above the sea bed, the
        /// terrain there lies more than <see cref="LandDepth"/> under the surface, and no solid object stands under
        /// the feet that shallow (a jetty). Else null: on land, wading in the shallows, or in the air.
        /// </summary>
        public static float? SeaAt(Vector3 feet, TerrainMap terrain, ObjectRegistry objects)
        {
            if (terrain == null || feet.y > SurfaceBand) return null;
            float bed = terrain.HeightAt(feet.x, feet.z);
            if (bed > -LandDepth || feet.y < bed - BottomSlack) return null;
            return IsLand(feet, 0f, objects, null) ? (float?)null : 0f;
        }

        static System.Func<Collider, bool> Ground(GameObject landGround) =>
            landGround == null ? (System.Func<Collider, bool>)null : c => c.gameObject == landGround;

        /// <summary>
        /// The surface of the highest water object the feet are in or just above, or null: in none, or on land in it.
        /// </summary>
        public static float? SurfaceAt(Vector3 feet, ObjectRegistry objects, GameObject landGround = null) =>
            SurfaceAt(feet, objects, Ground(landGround));

        /// <summary>As above, with the land ground given as a test of colliders.</summary>
        public static float? SurfaceAt(Vector3 feet, ObjectRegistry objects, System.Func<Collider, bool> isLandGround)
        {
            if (objects == null || objects.WaterCount == 0) return null;
            objects.GetWaterColliders(waterColliders);
            float best = float.NegativeInfinity;
            foreach (var c in waterColliders)
            {
                if (c == null || !c.enabled) continue;
                var b = c.bounds;
                if (feet.x < b.min.x || feet.x > b.max.x || feet.z < b.min.z || feet.z > b.max.z) continue;
                if (feet.y > b.max.y + SurfaceBand || feet.y < b.min.y - BottomSlack) continue;
                float reach = b.size.y + 2f;
                // The top straight above or below the feet, and the bottom: the feet must be between them (or a
                // little above the top).
                if (!c.Raycast(new Ray(new Vector3(feet.x, b.max.y + 1f, feet.z), Vector3.down), out var top, reach)) continue;
                float surface = top.point.y;
                if (feet.y > surface + SurfaceBand || surface <= best) continue;
                float bottom = c.Raycast(new Ray(new Vector3(feet.x, b.min.y - 1f, feet.z), Vector3.up), out var under, reach)
                    ? under.point.y
                    : surface;
                if (feet.y < bottom - BottomSlack) continue;
                best = surface;
            }
            if (float.IsNegativeInfinity(best)) return null;
            return IsLand(feet, best, objects, isLandGround) ? (float?)null : best;
        }

        /// <summary>Whether a solid surface lies under the feet at most <see cref="LandDepth"/> below the water surface.</summary>
        static bool IsLand(Vector3 feet, float surface, ObjectRegistry objects, System.Func<Collider, bool> isLandGround)
        {
            float from = Mathf.Max(feet.y, surface) + 0.3f;
            float to = surface - LandDepth;
            int n = Physics.RaycastNonAlloc(new Vector3(feet.x, from, feet.z), Vector3.down, hits, from - to, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = hits[i].collider;
                if (c == null || hits[i].distance <= 0f) continue;
                // Solid prims are land (water ones are triggers, so the ray passes through them); so is the ground,
                // where it is not the sea. Avatars are not.
                if (objects != null && objects.TryGetId(c, out _)) return true;
                if (isLandGround != null && isLandGround(c)) return true;
            }
            return false;
        }
    }
}
