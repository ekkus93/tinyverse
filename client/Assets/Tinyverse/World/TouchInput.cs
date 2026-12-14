using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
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

        /// <summary>
        /// The finger's greatest distance from where it landed, in pixels, seen by the caller between polls (including
        /// movement that came back before the finger lifted): beyond <see cref="MaxDp"/> it is no longer a tap.
        /// </summary>
        public void FingerExcursion(int id, float pixels)
        {
            if (!down.TryGetValue(id, out var d) || !d.Valid) return;
            if (pixels > MaxDp * DpScale)
            {
                d.Valid = false;
                down[id] = d;
            }
        }

        public void Cancel(int id) => down.Remove(id);

        /// <summary>Makes a finger that is down no longer a tap (another contact overlapped it).</summary>
        public void Invalidate(int id)
        {
            if (!down.TryGetValue(id, out var d)) return;
            d.Valid = false;
            down[id] = d;
        }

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

        // The order the contact starts and ends arrived in since the last poll, found by watching the device change once
        // per input event. A finger that lands and lifts, or lands beside another, within one input update shows in the
        // touchscreen's state only as its final phase; this order is what tells an overlap from two separate contacts.
        struct ContactEvent
        {
            public int Id;
            public bool Began;
            public bool Lifted; // ended, not canceled
            public Vector2 Position;
            public Vector2 StartPosition;
            public double StartTime;
            public float Excursion; // at the end: the greatest distance from the start
        }

        readonly List<ContactEvent> contactLog = new List<ContactEvent>();
        readonly (int Id, double Start, TouchPhase Phase)[] slotSeen = new (int, double, TouchPhase)[64];
        const int MaxContactLog = 256;

        // Each live contact's start and the greatest distance it has been from it, in pixels, by touch id, fed from every
        // state change: a finger that moves out and back between two polls (or within one input update) still shows it.
        // Kept by id alone (a Began starts a fresh record) since a touch's start fields are not stable across events.
        struct Excursion
        {
            public Vector2 Start;
            public float Max;
        }

        readonly Dictionary<int, Excursion> excursions = new Dictionary<int, Excursion>();

        public InputSystemTouchInput()
        {
            InputState.onChange += OnDeviceStateChange;
            point = new InputAction("TouchPoint", InputActionType.Value, "<Pointer>/position", expectedControlType: "Vector2");
            primary = new InputAction("TouchPrimary", InputActionType.Button, "<Mouse>/leftButton");
            point.Enable();
            primary.Enable();
        }

        void OnDeviceStateChange(InputDevice device, InputEventPtr eventPtr)
        {
            if (!(device is Touchscreen ts) || ts != (Device ?? Touchscreen.current)) return;
            var touches = ts.touches;
            int n = Math.Min(touches.Count, slotSeen.Length);
            for (int i = 0; i < n; i++)
            {
                var t = touches[i];
                var seen = (t.touchId.ReadValue(), t.startTime.ReadValue(), t.phase.ReadValue());
                if (seen.Item3 != TouchPhase.None) RecordExcursion(seen.Item1, seen.Item3, t);
                if (seen == slotSeen[i]) continue;
                slotSeen[i] = seen;
                if (seen.Item3 != TouchPhase.Began && seen.Item3 != TouchPhase.Ended && seen.Item3 != TouchPhase.Canceled) continue;
                Log(new ContactEvent
                {
                    Id = seen.Item1,
                    Began = seen.Item3 == TouchPhase.Began,
                    Lifted = seen.Item3 == TouchPhase.Ended,
                    Position = t.position.ReadValue(),
                    StartPosition = t.startPosition.ReadValue(),
                    StartTime = seen.Item2,
                    Excursion = excursions.TryGetValue(seen.Item1, out var x) ? x.Max : 0f,
                });
            }
        }

        void RecordExcursion(int id, TouchPhase phase, UnityEngine.InputSystem.Controls.TouchControl t)
        {
            var pos = t.position.ReadValue();
            if (phase == TouchPhase.Began || !excursions.TryGetValue(id, out var x))
            {
                if (excursions.Count >= MaxContactLog) excursions.Clear(); // nobody is polling
                x = new Excursion { Start = phase == TouchPhase.Began ? pos : t.startPosition.ReadValue() };
            }
            x.Max = Mathf.Max(x.Max, (pos - x.Start).magnitude);
            excursions[id] = x;
        }

        void ApplyExcursion(int id)
        {
            if (excursions.TryGetValue(id, out var x)) taps.FingerExcursion(id, x.Max);
        }

        void Log(ContactEvent e)
        {
            if (contactLog.Count >= MaxContactLog) contactLog.Clear(); // nobody is polling
            contactLog.Add(e);
        }

        // Where the contact began and ended in the log: -1 and the log's length when outside it.
        void ContactSpan(int id, out int began, out int ended)
        {
            began = -1;
            ended = int.MaxValue;
            for (int i = 0; i < contactLog.Count; i++)
            {
                if (contactLog[i].Id != id) continue;
                if (contactLog[i].Began) { began = i; ended = int.MaxValue; }
                else ended = i;
            }
        }

        /// <summary>True when another contact began before this one ended and ended after this one began.</summary>
        bool Overlapped(int id)
        {
            ContactSpan(id, out int b, out int e);
            for (int i = 0; i < contactLog.Count; i++)
            {
                int other = contactLog[i].Id;
                if (other == id) continue;
                ContactSpan(other, out int ob, out int oe);
                if (ob < e && b < oe) return true;
            }
            return false;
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
            // Lifts first, in the order they arrived, from the log: a contact that landed and lifted, and whose slot a
            // later landing reused within one input update, never reads Ended in the state, and judging it after the
            // later landing would count that landing as an overlap.
            for (int i = 0; i < contactLog.Count; i++)
            {
                var e = contactLog[i];
                if (e.Began || !e.Lifted) continue;
                var lift = (e.Id, e.StartTime);
                if (!liftsNow.Add(lift) || liftsSeen.Contains(lift)) continue;
                if (!taps.IsDown(e.Id))
                {
                    if (resumed) continue;
                    taps.FingerDown(e.Id, e.StartPosition, now);
                }
                if (Overlapped(e.Id)) taps.Invalidate(e.Id);
                taps.FingerExcursion(e.Id, e.Excursion);
                if (taps.FingerUp(e.Id, e.Position, now))
                {
                    tapped = true;
                    tapAt = e.Position;
                }
            }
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
                        if (Overlapped(id)) taps.Invalidate(id);
                        break;
                    case TouchPhase.Moved:
                    case TouchPhase.Stationary:
                        // Landed and moved within one input update: the touch never reads Began. It landed where it started.
                        if (!taps.IsDown(id) && !resumed)
                        {
                            taps.FingerDown(id, t.startPosition.ReadValue(), now);
                            if (Overlapped(id)) taps.Invalidate(id);
                        }
                        taps.FingerMove(id, pos);
                        ApplyExcursion(id);
                        break;
                    case TouchPhase.Ended:
                        var lift = (id, t.startTime.ReadValue());
                        if (!liftsNow.Add(lift) || liftsSeen.Contains(lift)) break;
                        if (!taps.IsDown(id))
                        {
                            // Landed and lifted within one input update, as a quick tap can: it is never seen Began.
                            if (resumed) break;
                            taps.FingerDown(id, t.startPosition.ReadValue(), now);
                        }
                        if (Overlapped(id)) taps.Invalidate(id);
                        ApplyExcursion(id);
                        if (taps.FingerUp(id, pos, now))
                        {
                            tapped = true;
                            tapAt = pos;
                        }
                        break;
                    case TouchPhase.Canceled:
                        taps.Cancel(id);
                        excursions.Remove(id);
                        break;
                }
            }
            foreach (var l in liftsNow) excursions.Remove(l.Item1);
            (liftsSeen, liftsNow) = (liftsNow, liftsSeen);
            contactLog.Clear();
            return tapped;
        }

        public void Dispose()
        {
            InputState.onChange -= OnDeviceStateChange;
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
