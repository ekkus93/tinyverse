using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// What a finger does, decided where it lands (SPEC_ANDROID 4.2): a finger on UI belongs to the UI; else one in
    /// the left <see cref="JoystickZone"/> of the screen, while the joystick is free, is the joystick; every other
    /// finger looks. One looking finger orbits, two pinch. Two fingers that land together and close (within
    /// <see cref="PinchPairWindow"/> and <see cref="PinchPairMaxDp"/>, the first still where it landed) pinch even
    /// when one of them landed in the
    /// joystick zone: a pinch across the zone's edge zooms instead of walking. Pure logic: the driver feeds it the fingers and reads the
    /// movement vector, the run flag, the look drag and the pinch back. Positions are screen pixels, origin
    /// bottom-left (as the Input System reports them).
    /// </summary>
    public sealed class TouchGestures
    {
        public enum Role { None, UI, Joystick, Look }

        /// <summary>Joystick radius, density-independent pixels.</summary>
        public const float DefaultJoystickRadiusDp = 56f;

        /// <summary>The joystick finger lands in this fraction of the world's width on screen, from the left.</summary>
        public float JoystickZone { get; set; } = 0.4f;

        /// <summary>
        /// Where the world on screen ends, pixels from the left: a panel covering the right of the screen (a phone's
        /// sheet) ends it early. 0 or less: the whole screen width. The joystick zone is a fraction of this, so with a
        /// sheet open the rest of the world stays free for looking and for placing objects.
        /// </summary>
        public float WorldRight { get; set; }

        /// <summary>The right edge of the joystick zone, pixels from the left.</summary>
        public float JoystickZoneRight =>
            (WorldRight > 0f ? Mathf.Min(WorldRight, ScreenSize.x) : ScreenSize.x) * JoystickZone;

        /// <summary>Whether a finger landing here would be the joystick's (if it is free).</summary>
        public bool InJoystickZone(Vector2 position) => position.x < JoystickZoneRight;

        /// <summary>
        /// Seconds: a second finger landing this soon after the first, with the first still where it landed, makes
        /// the two a pinch whatever zones they landed in. A thumb that rests or walks before the other finger lands
        /// stays the joystick, so walking and looking at once still works.
        /// </summary>
        public float PinchPairWindow { get; set; } = 0.3f;

        /// <summary>How far the first finger may have moved and still pair into a pinch, density-independent pixels.</summary>
        public float PinchPairSlopDp { get; set; } = 12f;

        /// <summary>
        /// Two fingers landing further apart than this (density-independent pixels, about 2 cm) are two thumbs, one
        /// walking and one looking, not a pinch, even when they land at once.
        /// </summary>
        public float PinchPairMaxDp { get; set; } = 300f;

        /// <summary>Beyond this fraction of the radius the avatar runs.</summary>
        public float RunThreshold { get; set; } = 0.85f;

        /// <summary>Fraction of the radius that does nothing, so a resting thumb does not creep.</summary>
        public float DeadZone { get; set; } = 0.1f;

        /// <summary>Pixels per density-independent pixel.</summary>
        public float DpScale { get; set; } = 1f;

        public float JoystickRadiusDp { get; set; } = DefaultJoystickRadiusDp;

        /// <summary>Screen size in pixels; the joystick zone is a fraction of the width.</summary>
        public Vector2 ScreenSize { get; set; } = new Vector2(1920f, 1080f);

        /// <summary>True when a screen position is over interactive UI; a finger that lands there is the UI's. Null: never.</summary>
        public Func<Vector2, bool> IsOverUI { get; set; }

        public float JoystickRadiusPx => JoystickRadiusDp * DpScale;

        // ---- outputs

        public bool JoystickActive => joystickId >= 0;

        /// <summary>Where the joystick is centred (follows the thumb when it is pushed past the radius), pixels.</summary>
        public Vector2 JoystickOrigin { get; private set; }

        /// <summary>Where the thumb is, pixels.</summary>
        public Vector2 JoystickThumb { get; private set; }

        /// <summary>Movement from the joystick: x right, y forward, length at most 1; zero when idle.</summary>
        public Vector2 Move { get; private set; }

        /// <summary>The joystick is pushed past <see cref="RunThreshold"/>.</summary>
        public bool Run { get; private set; }

        public bool IsPinching => LookFingerCount >= 2;

        public int LookFingerCount
        {
            get
            {
                int n = 0;
                foreach (var f in fingers.Values) if (f.Role == Role.Look) n++;
                return n;
            }
        }

        /// <summary>The role of a finger that is down, or <see cref="Role.None"/>.</summary>
        public Role RoleOf(int id) => fingers.TryGetValue(id, out var f) ? f.Role : Role.None;

        // ---- state

        sealed class Finger
        {
            public Role Role;
            public Vector2 Position;
            public Vector2 DownPosition;
            public float DownTime;
        }

        readonly Dictionary<int, Finger> fingers = new Dictionary<int, Finger>();
        int joystickId = -1;
        Vector2 lookDelta;
        float pinchLog;
        float lastPinchDistance;
        readonly List<int> scratch = new List<int>(2);

        /// <summary>
        /// A finger touched down, at <paramref name="time"/> seconds (any clock). Without a time, landings are never
        /// paired into a pinch across the joystick zone.
        /// </summary>
        public void FingerDown(int id, Vector2 position, float time = float.NaN)
        {
            // The device reports Began for a frame or more when it is polled twice in one input update.
            if (fingers.ContainsKey(id))
            {
                FingerMove(id, position);
                return;
            }
            var f = new Finger { Position = position, DownPosition = position, DownTime = time };
            fingers[id] = f;
            if (IsOverUI != null && IsOverUI(position))
            {
                f.Role = Role.UI;
            }
            else if (joystickId < 0 && InJoystickZone(position))
            {
                f.Role = Role.Joystick;
                joystickId = id;
                JoystickOrigin = JoystickThumb = position;
                Move = Vector2.zero;
                Run = false;
            }
            else
            {
                f.Role = Role.Look;
                if (LookFingerCount == 2) lastPinchDistance = PinchDistance();
            }
            if (f.Role != Role.UI) PairIntoPinch(id, f);
        }

        /// <summary>
        /// A finger that lands together with one other world finger, one the joystick's and one looking, makes both
        /// look, so the two pinch: the joystick finger had not moved the avatar yet (it is still where it landed).
        /// </summary>
        void PairIntoPinch(int id, Finger landed)
        {
            if (float.IsNaN(landed.DownTime)) return;
            Finger other = null;
            foreach (var kv in fingers)
            {
                if (kv.Key == id || kv.Value.Role == Role.UI) continue;
                if (other != null) return; // more than two world fingers: leave them as they are
                other = kv.Value;
            }
            if (other == null || other.Role == landed.Role) return;
            if (float.IsNaN(other.DownTime) || landed.DownTime - other.DownTime > PinchPairWindow) return;
            if (Vector2.Distance(other.Position, other.DownPosition) > PinchPairSlopDp * DpScale) return;
            if (Vector2.Distance(other.Position, landed.Position) > PinchPairMaxDp * DpScale) return;
            landed.Role = Role.Look;
            other.Role = Role.Look;
            joystickId = -1;
            Move = Vector2.zero;
            Run = false;
            lookDelta = Vector2.zero; // the first finger's few pixels of drag were the start of the pinch
            lastPinchDistance = PinchDistance();
        }

        /// <summary>True while the finger is down and known (it landed while the controls were on).</summary>
        public bool HasFinger(int id) => fingers.ContainsKey(id);

        /// <summary>A finger moved (also called for a finger that stood still).</summary>
        public void FingerMove(int id, Vector2 position)
        {
            if (!fingers.TryGetValue(id, out var f)) return;
            var previous = f.Position;
            f.Position = position;
            switch (f.Role)
            {
                case Role.Joystick:
                    MoveJoystick(position);
                    break;
                case Role.Look:
                    if (LookFingerCount == 1)
                    {
                        lookDelta += position - previous;
                    }
                    else if (LookFingerCount == 2)
                    {
                        float d = PinchDistance();
                        if (lastPinchDistance > 1f && d > 1f) pinchLog += Mathf.Log(d / lastPinchDistance);
                        lastPinchDistance = d;
                    }
                    break;
            }
        }

        /// <summary>A finger lifted or the system cancelled it.</summary>
        public void FingerUp(int id)
        {
            if (!fingers.TryGetValue(id, out var f)) return;
            fingers.Remove(id);
            if (f.Role == Role.Joystick)
            {
                joystickId = -1;
                Move = Vector2.zero;
                Run = false;
            }
        }

        /// <summary>Forgets every finger (the controls were hidden, or the screen is not ours now).</summary>
        public void Reset()
        {
            fingers.Clear();
            joystickId = -1;
            Move = Vector2.zero;
            Run = false;
            lookDelta = Vector2.zero;
            pinchLog = 0f;
        }

        /// <summary>The drag of the looking finger since the last call, pixels, y up (as a right-drag's delta).</summary>
        public Vector2 TakeLookDelta()
        {
            var d = lookDelta;
            lookDelta = Vector2.zero;
            return d;
        }

        /// <summary>
        /// The pinch since the last call as the ratio of the new finger distance to the old: above 1 the fingers
        /// spread (zoom in), below 1 they close. 1 when there was none.
        /// </summary>
        public float TakePinchRatio()
        {
            float r = Mathf.Exp(pinchLog);
            pinchLog = 0f;
            return r;
        }

        void MoveJoystick(Vector2 thumb)
        {
            float radius = Mathf.Max(1f, JoystickRadiusPx);
            var offset = thumb - JoystickOrigin;
            float length = offset.magnitude;
            // A thumb dragged past the rim takes the joystick with it, so it can turn back at once.
            if (length > radius)
            {
                JoystickOrigin += offset / length * (length - radius);
                offset = thumb - JoystickOrigin;
                length = radius;
            }
            JoystickThumb = thumb;
            float t = length / radius;
            Run = t >= RunThreshold;
            if (t <= DeadZone)
            {
                Move = Vector2.zero;
                return;
            }
            // Rescale so the dead zone does not cost speed: 0 at its edge, 1 at the rim.
            float scaled = Mathf.Clamp01((t - DeadZone) / (1f - DeadZone));
            Move = offset / length * scaled;
        }

        float PinchDistance()
        {
            scratch.Clear();
            foreach (var kv in fingers) if (kv.Value.Role == Role.Look) scratch.Add(kv.Key);
            return scratch.Count < 2 ? 0f : Vector2.Distance(fingers[scratch[0]].Position, fingers[scratch[1]].Position);
        }
    }
}
