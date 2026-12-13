using System;
using UnityEngine;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine.InputSystem;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.Building
{
    /// <summary>
    /// Mouse and keyboard through the Input System, with actions created in code. While the cursor is locked
    /// (the orbit camera's right-button mouse-look) the pointer is reported as absent.
    /// <para>A touchscreen (SPEC_ANDROID 5) reports the first finger that lands alone as the pointer, for as long as it is
    /// down, with <see cref="BuildInputFrame.Touch"/> set; its lifting as a tap sets <see cref="BuildInputFrame.Tapped"/>.
    /// Between fingers there is no pointer. A second finger landing while the build finger is down cancels the build
    /// finger's gesture (<see cref="BuildInputFrame.Cancel"/>) and lets go of it. The mouse is unchanged.</para>
    /// <para>A finger resting in <see cref="IsRestingZone"/> (the joystick's zone) does not count as another finger: a
    /// thumb held there does not stop the other hand's finger from driving the tools. Such a finger is still the build
    /// finger when it lands alone, so an object in that part of the screen can be tapped, but when another finger lands
    /// outside the zone while no build gesture is under way (<see cref="IsGestureActive"/>), the new finger takes over.
    /// During a gesture any second finger still cancels it, wherever it lands.</para>
    /// </summary>
    public sealed class InputSystemBuildInput : IBuildInput, IDisposable
    {
        readonly InputAction point;
        readonly InputAction primary;
        readonly InputAction ctrl;
        readonly InputAction shift;
        readonly InputAction[] keys;
        readonly BuildKeys[] keyFlags;

        readonly TapDetector taps = new TapDetector();
        readonly HashSet<int> fingersDown = new HashSet<int>();
        // A lifted finger stays in its Ended or Canceled phase on later frames; each lift counts once. A lift is known by
        // its touch id and start time together: Android gives the first finger on the screen the same id every time, so a
        // new touch that lands and lifts within one frame, in the slot the last lift left, would look like that old lift.
        HashSet<(int, double)> liftsSeen = new HashSet<(int, double)>();
        HashSet<(int, double)> liftsNow = new HashSet<(int, double)>();
        // Fingers in any phase this poll. A finger down when the app lost the screen (Home, a call, the file picker)
        // can be missed lifting: the device cancels it while the app is not polling, and the next touch takes its
        // slot. Left in fingersDown, it would stop any later finger from ever becoming the build finger, so a finger
        // that is gone is dropped before this poll's touches are read.
        readonly HashSet<int> onScreen = new HashSet<int>();
        readonly List<int> gone = new List<int>();
        // A lift is only news if this input was polling when it happened: on the first poll, or after a pause (Build
        // closed, a hitch), a finger already lifted is an old touch (the tap that opened Build, an earlier test's).
        const float PollGap = 0.25f;
        float lastPoll = float.NegativeInfinity;
        int buildFinger = -1;
        Vector2 fingerPosition;
        // Fingers that landed in the resting zone, while they stay down.
        readonly HashSet<int> restingFingers = new HashSet<int>();

        /// <summary>Where a finger may rest without blocking the build finger (the joystick's zone); null: nowhere.</summary>
        public Func<Vector2, bool> IsRestingZone { get; set; }

        /// <summary>Whether a build gesture (a handle drag or a placement) is under way; null: never.</summary>
        public Func<bool> IsGestureActive { get; set; }

        void ForgetRestingTaps()
        {
            foreach (var r in restingFingers) taps.Cancel(r);
        }

        // True when every finger down other than <paramref name="except"/> is resting.
        bool OnlyRestingBesides(int except)
        {
            foreach (var other in fingersDown)
                if (other != except && !restingFingers.Contains(other)) return false;
            return true;
        }

        /// <summary>The touchscreen read; null reads <see cref="Touchscreen.current"/>. For tests.</summary>
        public Touchscreen Device { get; set; }

        /// <summary>The clock the taps are timed with, seconds; default real time. For tests.</summary>
        public Func<float> Clock { get; set; } = () => Time.realtimeSinceStartup;

        /// <summary>Pixels per dp; zero (the default) derives it from the screen's dpi. For tests.</summary>
        public float DpScaleOverride { get; set; }

        public InputSystemBuildInput()
        {
            point = new InputAction("BuildPoint", InputActionType.Value, "<Pointer>/position", expectedControlType: "Vector2");
            primary = new InputAction("BuildPrimary", InputActionType.Button, "<Mouse>/leftButton");
            ctrl = Button("BuildCtrl", "<Keyboard>/ctrl");
            shift = Button("BuildShift", "<Keyboard>/shift");

            keyFlags = new[]
            {
                BuildKeys.Digit1, BuildKeys.Digit2, BuildKeys.Digit3, BuildKeys.Digit4, BuildKeys.Digit5,
                BuildKeys.G, BuildKeys.Delete, BuildKeys.Backspace, BuildKeys.D, BuildKeys.Z, BuildKeys.Y, BuildKeys.Escape,
            };
            keys = new[]
            {
                Button("Build1", "<Keyboard>/1", "<Keyboard>/numpad1"),
                Button("Build2", "<Keyboard>/2", "<Keyboard>/numpad2"),
                Button("Build3", "<Keyboard>/3", "<Keyboard>/numpad3"),
                Button("Build4", "<Keyboard>/4", "<Keyboard>/numpad4"),
                Button("Build5", "<Keyboard>/5", "<Keyboard>/numpad5"),
                Button("BuildSnap", "<Keyboard>/g"),
                Button("BuildDelete", "<Keyboard>/delete"),
                Button("BuildBackspace", "<Keyboard>/backspace"),
                Button("BuildDuplicate", "<Keyboard>/d"),
                Button("BuildUndo", "<Keyboard>/z"),
                Button("BuildRedo", "<Keyboard>/y"),
                Button("BuildEscape", "<Keyboard>/escape"),
            };

            point.Enable();
            primary.Enable();
            ctrl.Enable();
            shift.Enable();
            foreach (var k in keys) k.Enable();
        }

        static InputAction Button(string name, params string[] paths)
        {
            var a = new InputAction(name, InputActionType.Button);
            foreach (var p in paths) a.AddBinding(p);
            return a;
        }

        // One finger drives the build tools: the first to land with no other finger down. A second finger cancels its
        // gesture and lets go of it (the camera and joystick are held still during a build gesture, so a second finger
        // has nothing else to do then); a pinch therefore never selects or places anything.
        bool PollTouchscreen(out BuildInputFrame f)
        {
            f = default;
            var ts = Device ?? Touchscreen.current;
            if (ts == null) return false;
            taps.DpScale = DpScaleOverride > 0f ? DpScaleOverride : Mathf.Max(1f, Screen.dpi / 160f);
            float now = Clock();
            bool resumed = now - lastPoll > PollGap;
            lastPoll = now;
            bool pressed = false, released = false, tapped = false, cancelled = false;
            liftsNow.Clear();
            onScreen.Clear();
            var touches = ts.touches;
            for (int i = 0; i < touches.Count; i++)
                if (touches[i].phase.ReadValue() != TouchPhase.None) onScreen.Add(touches[i].touchId.ReadValue());
            gone.Clear();
            foreach (var id in fingersDown) if (!onScreen.Contains(id)) gone.Add(id);
            foreach (var id in gone)
            {
                fingersDown.Remove(id);
                restingFingers.Remove(id);
                taps.Cancel(id);
                if (id == buildFinger)
                {
                    // Its gesture is cancelled, not committed: nobody saw where the finger lifted.
                    buildFinger = -1;
                    cancelled = true;
                }
            }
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
                        // A touch reads Began until its next event: only its first poll is a landing. A later poll must
                        // not land it again in the tap detector, where a resting finger forgotten above would come back.
                        if (fingersDown.Contains(id)) { taps.FingerMove(id, pos); break; }
                        Land(id, pos, now, ref pressed, ref cancelled);
                        break;
                    case TouchPhase.Moved:
                    case TouchPhase.Stationary:
                        if (!fingersDown.Contains(id) && !resumed)
                        {
                            // Landed and moved within one input update: the touch never reads Began (the Input System
                            // overwrites the phase). It lands where it started, and the press is reported there; the
                            // next poll moves it. After a gap it was down before, and stays ignored.
                            Land(id, t.startPosition.ReadValue(), now, ref pressed, ref cancelled);
                            taps.FingerMove(id, pos);
                            break;
                        }
                        taps.FingerMove(id, pos);
                        if (id == buildFinger) fingerPosition = pos;
                        break;
                    case TouchPhase.Ended:
                    case TouchPhase.Canceled:
                        var lift = (id, t.startTime.ReadValue());
                        liftsNow.Add(lift);
                        if (liftsSeen.Contains(lift)) break;
                        if (resumed && !fingersDown.Contains(id)) break;
                        if (!fingersDown.Contains(id))
                        {
                            // Landed and lifted between two polls, as a quick tap does: it is never seen Began.
                            if (OnlyRestingBesides(id)) ForgetRestingTaps();
                            taps.FingerDown(id, t.startPosition.ReadValue(), now);
                            if (buildFinger < 0 && OnlyRestingBesides(id))
                            {
                                buildFinger = id;
                                pressed = true;
                            }
                        }
                        fingersDown.Remove(id);
                        restingFingers.Remove(id);
                        bool tap = phase == TouchPhase.Ended ? taps.FingerUp(id, pos, now) : false;
                        if (phase == TouchPhase.Canceled) taps.Cancel(id);
                        if (id == buildFinger)
                        {
                            buildFinger = -1;
                            if (phase == TouchPhase.Canceled)
                            {
                                // The system took the touch (Home, a call, an edge gesture): the finger never chose
                                // where to stop, so its gesture is put back, as a second finger does.
                                cancelled = true;
                            }
                            else
                            {
                                fingerPosition = pos;
                                released = true;
                                tapped = tap;
                            }
                        }
                        break;
                }
            }
            (liftsSeen, liftsNow) = (liftsNow, liftsSeen);
            if (buildFinger < 0 && !released && !cancelled) return false;
            f = new BuildInputFrame
            {
                HasPointer = true,
                Pointer = fingerPosition,
                PrimaryHeld = buildFinger >= 0,
                PrimaryPressed = pressed,
                PrimaryReleased = released,
                Touch = true,
                Tapped = tapped,
                Cancel = cancelled,
            };
            return true;
        }

        // A finger landing: the first with only resting fingers besides drives the tools; another cancels its gesture.
        void Land(int id, Vector2 pos, float now, ref bool pressed, ref bool cancelled)
        {
            if (fingersDown.Add(id))
            {
                bool resting = IsRestingZone != null && IsRestingZone(pos);
                if (resting) restingFingers.Add(id);
                // Beside resting fingers only, this finger counts as alone, so its lift can still be a tap.
                else if (OnlyRestingBesides(id)) ForgetRestingTaps();
                if (buildFinger < 0 && OnlyRestingBesides(id))
                {
                    buildFinger = id;
                    fingerPosition = pos;
                    pressed = true;
                }
                else if (buildFinger >= 0 && id != buildFinger && !resting && restingFingers.Contains(buildFinger)
                         && !(IsGestureActive?.Invoke() ?? false))
                {
                    // A thumb resting on the joystick, doing nothing for the tools: the new finger takes over.
                    // The thumb's touch is no tap any more, and its lifting is not reported.
                    taps.Cancel(buildFinger);
                    buildFinger = id;
                    fingerPosition = pos;
                    pressed = true;
                }
                else if (buildFinger >= 0 && id != buildFinger)
                {
                    buildFinger = -1;
                    cancelled = true;
                }
            }
            taps.FingerDown(id, pos, now);
        }

        public BuildInputFrame Poll()
        {
            bool touching = PollTouchscreen(out var finger);
            var f = new BuildInputFrame
            {
                // A finger does not hover: while the touchscreen was the last pointer used there is none between touches.
                HasPointer = Pointer.current != null && !(Pointer.current is Touchscreen) && Cursor.lockState != CursorLockMode.Locked,
                Pointer = point.ReadValue<Vector2>(),
                PrimaryHeld = primary.IsPressed(),
                PrimaryPressed = primary.WasPressedThisFrame(),
                PrimaryReleased = primary.WasReleasedThisFrame(),
                Ctrl = ctrl.IsPressed(),
                Shift = shift.IsPressed(),
            };
            for (int i = 0; i < keys.Length; i++)
                if (keys[i].WasPressedThisFrame()) f.KeysPressed |= keyFlags[i];
            if (touching)
            {
                finger.Ctrl = f.Ctrl;
                finger.Shift = f.Shift;
                finger.KeysPressed = f.KeysPressed;
                return finger;
            }
            return f;
        }

        public void Dispose()
        {
            point.Dispose();
            primary.Dispose();
            ctrl.Dispose();
            shift.Dispose();
            foreach (var k in keys) k.Dispose();
        }
    }

    /// <summary>
    /// Input set from code, for tests and scripted building. Held state persists; presses, releases and key
    /// taps are delivered by the next <see cref="Poll"/> and then cleared.
    /// </summary>
    public sealed class ScriptedBuildInput : IBuildInput
    {
        bool pressQueued, releaseQueued, tapQueued;
        BuildKeys queuedKeys;

        public bool HasPointer { get; set; } = true;
        public Vector2 Pointer { get; set; }
        public bool PrimaryHeld { get; private set; }
        public bool Ctrl { get; set; }
        public bool Shift { get; set; }

        /// <summary>Frames are reported as a finger's (see <see cref="BuildInputFrame.Touch"/>).</summary>
        public bool Touch { get; set; }

        /// <summary>The next release counts as a tap (delivered with it).</summary>
        public bool ReleaseIsTap { get; set; }

        /// <summary>Presses the primary button (delivered next poll); it stays held until <see cref="Release"/>.</summary>
        public void Press()
        {
            PrimaryHeld = true;
            pressQueued = true;
        }

        public void Release()
        {
            PrimaryHeld = false;
            releaseQueued = true;
            tapQueued = Touch && ReleaseIsTap;
        }

        /// <summary>Taps a key: it counts as pressed in the next poll only.</summary>
        public void Tap(BuildKeys key) => queuedKeys |= key;

        public BuildInputFrame Poll()
        {
            var f = new BuildInputFrame
            {
                HasPointer = HasPointer,
                Pointer = Pointer,
                PrimaryHeld = PrimaryHeld,
                PrimaryPressed = pressQueued,
                PrimaryReleased = releaseQueued,
                Ctrl = Ctrl,
                Shift = Shift,
                KeysPressed = queuedKeys,
                Touch = Touch,
                Tapped = tapQueued,
            };
            pressQueued = releaseQueued = tapQueued = false;
            queuedKeys = BuildKeys.None;
            return f;
        }
    }
}
