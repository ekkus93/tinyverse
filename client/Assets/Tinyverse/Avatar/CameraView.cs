using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// The arithmetic of the camera controls (SPEC 20): where a click on the view cube looks from, the eased swing
    /// there, and a button that steps once on a press and repeats while held. Pure functions, for tests.
    /// </summary>
    public static class CameraView
    {
        /// <summary>
        /// The heading after <paramref name="dt"/> seconds of easing from <paramref name="yaw"/> toward the avatar's
        /// heading <paramref name="target"/>, the short way round, with a time constant of <paramref name="smoothTime"/>
        /// seconds. Used to bring the camera behind an avatar that is walking (SPEC 20.5).
        /// </summary>
        public static float FollowBehind(float yaw, float target, float dt, float smoothTime)
        {
            float delta = Mathf.DeltaAngle(yaw, target);
            if (dt <= 0f || smoothTime <= 0f) return target;
            float k = 1f - Mathf.Exp(-dt / smoothTime);
            return Mathf.Repeat(yaw + delta * k, 360f);
        }

        /// <summary>
        /// The heading and tilt that look at the pivot from <paramref name="direction"/> (world space; the sum of the
        /// clicked cube faces' normals, e.g. (0,0,1) for N, (1,1,0) for the edge between E and Top). A direction with
        /// no horizontal part (Top) keeps the heading; one with no upward part (a side face or an edge between two
        /// sides) keeps the tilt; one with an upward part tilts to its elevation, at most <paramref name="maxPitch"/>.
        /// A downward part is ignored (the camera stays above the ground), and a zero direction changes nothing.
        /// </summary>
        public static (float Yaw, float Pitch) LookFrom(Vector3 direction, float yaw, float pitch, float minPitch, float maxPitch)
        {
            if (float.IsNaN(direction.x) || float.IsNaN(direction.y) || float.IsNaN(direction.z)) return (yaw, pitch);
            float up = Mathf.Max(0f, direction.y);
            var flat = new Vector2(direction.x, direction.z);
            bool hasFlat = flat.sqrMagnitude > 1e-6f;
            if (!hasFlat && up <= 1e-6f) return (yaw, pitch);
            // The camera sits at pivot - forward * distance, so it looks along -direction.
            float newYaw = hasFlat ? AvatarMotion.NormalizeYaw(Mathf.Atan2(-flat.x, -flat.y) * Mathf.Rad2Deg) : yaw;
            float newPitch = up > 1e-6f ? Mathf.Atan2(up, flat.magnitude) * Mathf.Rad2Deg : pitch;
            return (newYaw, Mathf.Clamp(newPitch, minPitch, maxPitch));
        }

        /// <summary>Smoothstep easing of <paramref name="t"/> in [0, 1].</summary>
        public static float Ease(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        /// <summary>The heading part way along the shorter turn from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static float EaseYaw(float from, float to, float t) =>
            AvatarMotion.NormalizeYaw(from + Mathf.DeltaAngle(from, to) * Ease(t));
    }

    /// <summary>
    /// A button that acts once when pressed and then, held longer than <see cref="Delay"/>, continuously: a single
    /// click of a zoom button or key zooms one step, holding it zooms on.
    /// </summary>
    public sealed class HoldRepeat
    {
        /// <summary>Seconds a press must last before the continuous part starts.</summary>
        public float Delay = 0.3f;

        bool held;
        float heldFor;

        public bool IsHeld => held;

        /// <summary>The press: returns the one step it is worth and starts timing the hold.</summary>
        public float Press()
        {
            held = true;
            heldFor = 0f;
            return 1f;
        }

        public void Release()
        {
            held = false;
            heldFor = 0f;
        }

        /// <summary>
        /// Advances one frame while held: returns <paramref name="ratePerSecond"/> × the part of
        /// <paramref name="dt"/> that lies beyond the delay; 0 while released or within the delay.
        /// </summary>
        public float Tick(float dt, float ratePerSecond)
        {
            if (!held) return 0f;
            float before = heldFor;
            heldFor += Mathf.Max(0f, dt);
            float beyond = heldFor - Mathf.Max(before, Delay);
            return beyond > 0f ? beyond * ratePerSecond : 0f;
        }
    }
}
