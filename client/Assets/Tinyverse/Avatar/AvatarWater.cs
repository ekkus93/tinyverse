using System;
using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// Where avatars swim. This module cannot see the world (its ground preset and objects), so whoever can sets the
    /// two tests:
    /// <list type="bullet">
    /// <item><see cref="Test"/>, the sea: given an avatar's position (its feet), whether it is in open water at the
    /// level of the world's base ground, where that ground is water, and not on a solid object. The ground carries
    /// the avatar there; it swims where it stands.</item>
    /// <item><see cref="Surface"/>, water objects (SPEC 18): given the feet, the height of the water surface the
    /// avatar swims at, or null. Water objects never block avatars, so the avatar floats up to that surface and is
    /// held there.</item>
    /// </list>
    /// Unset, nobody swims. An avatar that is not flying swims in either: slower (<see cref="SwimSpeed"/>,
    /// <see cref="SwimRunSpeed"/>), without jumping, drawn treading water or swimming, with the body in the water.
    /// Every client decides this for every avatar from the position, so bots and agents that report "walk" are drawn
    /// swimming too, at the surface (<see cref="SwimPosition"/>).
    /// </summary>
    public static class AvatarWater
    {
        /// <summary>Swimming speed, and with the run key held, m/s.</summary>
        public const float SwimSpeed = 2f, SwimRunSpeed = 3f;

        /// <summary>How fast an avatar whose feet are under the surface of a water object rises to it, m/s.</summary>
        public const float FloatSpeed = 2.5f;

        /// <summary>
        /// How far above a water object's surface the feet may be and still swim, metres (SPEC 18.2); the sea's test
        /// uses the same band above the ground plane.
        /// </summary>
        public const float SurfaceBand = 0.15f;

        /// <summary>Whether a position is in the sea; null when the world has none.</summary>
        public static Func<Vector3, bool> Test { get; set; }

        /// <summary>
        /// The surface of the water object the feet are in (or just above), metres; null when they are in none, or
        /// stand on land in it. Null when the world has no water objects to look at.
        /// </summary>
        public static Func<Vector3, float?> Surface { get; set; }

        /// <summary>Whether <paramref name="feet"/> is in the sea (false without a <see cref="Test"/>).</summary>
        public static bool IsSea(Vector3 feet)
        {
            var test = Test;
            return test != null && test(feet);
        }

        /// <summary>The water surface for <paramref name="feet"/> from <see cref="Surface"/>, or null.</summary>
        public static float? SurfaceAt(Vector3 feet)
        {
            var surface = Surface;
            return surface?.Invoke(feet);
        }

        /// <summary>Whether <paramref name="feet"/> is in open water: the sea or a water object.</summary>
        public static bool IsOpenWater(Vector3 feet) => IsSea(feet) || SurfaceAt(feet).HasValue;

        /// <summary>
        /// Where an avatar that is not flying, with its feet reported at <paramref name="feet"/>, is drawn: at the
        /// surface of a water object it is in, else where it is. A bot walking along the floor of a pond swims on top.
        /// </summary>
        public static Vector3 SwimPosition(Vector3 feet)
        {
            var s = SurfaceAt(feet);
            if (s.HasValue) feet.y = s.Value;
            return feet;
        }
    }
}
