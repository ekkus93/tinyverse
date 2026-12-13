using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.World
{
    /// <summary>One frame of pointer input for <see cref="TouchController"/>.</summary>
    public struct TouchInputFrame
    {
        /// <summary>A pointer exists and is free (not locked by mouse-look).</summary>
        public bool HasPointer;
        /// <summary>Pointer position in screen pixels, origin bottom-left.</summary>
        public Vector2 Pointer;
        /// <summary>The left button went down this frame.</summary>
        public bool PrimaryPressed;
    }

    public interface ITouchInput
    {
        TouchInputFrame Poll();
    }

    /// <summary>
    /// Tells a tap from a drag (SPEC_ANDROID 4.2): a finger that goes down and comes up within
    /// <see cref="MaxSeconds"/> and <see cref="MaxDp"/> of where it landed, with no other finger down meanwhile.
    /// Pure logic; positions in screen pixels.
    /// </summary>
    public sealed class TapDetector
    {
        public const float DefaultMaxSeconds = 0.3f;
        public const float DefaultMaxDp = 10f;

        public float MaxSeconds { get; set; } = DefaultMaxSeconds;
        public float MaxDp { get; set; } = DefaultMaxDp;

        /// <summary>Pixels per density-independent pixel.</summary>
        public float DpScale { get; set; } = 1f;

        struct Down
        {
            public Vector2 Start;
            public float Time;
            public bool Valid;
        }

        readonly Dictionary<int, Down> down = new Dictionary<int, Down>();
        readonly List<int> keys = new List<int>();

        public void FingerDown(int id, Vector2 position, float time)
        {
            if (down.ContainsKey(id))
            {
                FingerMove(id, position);
                return;
            }
            // A second finger makes it a pinch or a two-handed gesture, never a tap.
            bool alone = down.Count == 0;
            if (!alone)
            {
                keys.Clear();
                keys.AddRange(down.Keys);
                foreach (var k in keys)
                {
                    var d = down[k];
                    d.Valid = false;
                    down[k] = d;
                }
            }
            down[id] = new Down { Start = position, Time = time, Valid = alone };
        }

        public void FingerMove(int id, Vector2 position)
        {
            if (!down.TryGetValue(id, out var d) || !d.Valid) return;
            if ((position - d.Start).magnitude > MaxDp * DpScale)
            {
                d.Valid = false;
                down[id] = d;
            }
        }

        /// <summary>The finger came up: true when that was a tap.</summary>
        public bool FingerUp(int id, Vector2 position, float time)
        {
            if (!down.TryGetValue(id, out var d)) return false;
            down.Remove(id);
            return d.Valid && time - d.Time <= MaxSeconds && (position - d.Start).magnitude <= MaxDp * DpScale;
        }

        public void Cancel(int id) => down.Remove(id);

        /// <summary>True while the finger is down as far as the detector knows.</summary>
        public bool IsDown(int id) => down.ContainsKey(id);

        public void Reset() => down.Clear();
    }

    /// <summary>
    /// The mouse and the touchscreen through the Input System, with actions created in code. While the cursor is locked
    /// (the orbit camera's mouse-look) the pointer is reported as absent. On a touchscreen there is no hovering: the
    /// pointer exists only in the frame a tap (<see cref="TapDetector"/>) ends, and that frame counts as a left click
    /// at the tap's position. The mouse is unchanged.
    /// </summary>
    public sealed class InputSystemTouchInput : ITouchInput, IDisposable
    {
        readonly InputAction point;
        readonly InputAction primary;
        readonly TapDetector taps = new TapDetector();

        /// <summary>The touchscreen read; null reads <see cref="Touchscreen.current"/>. For tests.</summary>
        public Touchscreen Device { get; set; }

        /// <summary>The clock the taps are timed with, seconds; default real time. For tests.</summary>
        public Func<float> Clock { get; set; } = () => Time.realtimeSinceStartup;

        /// <summary>Pixels per dp; zero (the default) derives it from the screen's dpi. For tests.</summary>
        public float DpScaleOverride { get; set; }

        public TapDetector Taps => taps;

        // A touch's lifts seen by the previous poll and this one, by (id, start time): a lift counts once.
        HashSet<(int, double)> liftsSeen = new HashSet<(int, double)>();
        HashSet<(int, double)> liftsNow = new HashSet<(int, double)>();

        // After a gap this long between polls, a finger first seen moving or lifted was down before: not a landing.
        const float PollGap = 0.25f;
        float lastPoll = float.NegativeInfinity;

        public InputSystemTouchInput()
        {
            point = new InputAction("TouchPoint", InputActionType.Value, "<Pointer>/position", expectedControlType: "Vector2");
            primary = new InputAction("TouchPrimary", InputActionType.Button, "<Mouse>/leftButton");
            point.Enable();
            primary.Enable();
        }

        public TouchInputFrame Poll()
        {
            if (PollTouchscreen(out var tapAt))
                return new TouchInputFrame { HasPointer = true, Pointer = tapAt, PrimaryPressed = true };
            var current = Pointer.current;
            return new TouchInputFrame
            {
                // A finger does not hover: while the touchscreen was the last pointer used there is none between taps.
                HasPointer = current != null && !(current is Touchscreen) && Cursor.lockState != CursorLockMode.Locked,
                Pointer = point.ReadValue<Vector2>(),
                PrimaryPressed = primary.WasPressedThisFrame(),
            };
        }

        bool PollTouchscreen(out Vector2 tapAt)
        {
            tapAt = default;
            var ts = Device ?? Touchscreen.current;
            if (ts == null) return false;
            taps.DpScale = DpScaleOverride > 0f ? DpScaleOverride : Mathf.Max(1f, Screen.dpi / 160f);
            float now = Clock();
            bool resumed = now - lastPoll > PollGap;
            lastPoll = now;
            bool tapped = false;
            liftsNow.Clear();
            var touches = ts.touches;
            for (int i = 0; i < touches.Count; i++)
            {
                var t = touches[i];
                var phase = t.phase.ReadValue();
                if (phase == TouchPhase.None) continue;
                int id = t.touchId.ReadValue();
                var pos = t.position.ReadValue();
                switch (phase)
                {
                    case TouchPhase.Began:
                        taps.FingerDown(id, pos, now);
                        break;
                    case TouchPhase.Moved:
                    case TouchPhase.Stationary:
                        // Landed and moved within one input update: the touch never reads Began. It landed where it started.
                        if (!taps.IsDown(id) && !resumed) taps.FingerDown(id, t.startPosition.ReadValue(), now);
                        taps.FingerMove(id, pos);
                        break;
                    case TouchPhase.Ended:
                        var lift = (id, t.startTime.ReadValue());
                        liftsNow.Add(lift);
                        if (liftsSeen.Contains(lift)) break;
                        if (!taps.IsDown(id))
                        {
                            // Landed and lifted within one input update, as a quick tap can: it is never seen Began.
                            if (resumed) break;
                            taps.FingerDown(id, t.startPosition.ReadValue(), now);
                        }
                        if (taps.FingerUp(id, pos, now))
                        {
                            tapped = true;
                            tapAt = pos;
                        }
                        break;
                    case TouchPhase.Canceled:
                        taps.Cancel(id);
                        break;
                }
            }
            (liftsSeen, liftsNow) = (liftsNow, liftsSeen);
            return tapped;
        }

        public void Dispose()
        {
            point.Dispose();
            primary.Dispose();
        }
    }

    /// <summary>Input set from code, for tests. A click is delivered by the next <see cref="Poll"/> only.</summary>
    public sealed class ScriptedTouchInput : ITouchInput
    {
        bool clickQueued;

        public bool HasPointer { get; set; } = true;
        public Vector2 Pointer { get; set; }

        /// <summary>Presses the left button; it counts as pressed in the next poll only.</summary>
        public void Click() => clickQueued = true;

        public TouchInputFrame Poll()
        {
            var f = new TouchInputFrame { HasPointer = HasPointer, Pointer = Pointer, PrimaryPressed = clickQueued };
            clickQueued = false;
            return f;
        }
    }
}
