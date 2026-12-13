using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// Reads the touchscreen and moves the avatar and the camera with it (SPEC_ANDROID 4.2): the joystick finger
    /// feeds <see cref="Controls"/> (which a <see cref="LayeredAvatarInput"/> adds to the keyboard), a looking finger
    /// orbits the <see cref="Orbit"/> camera as a right-drag does, two looking fingers zoom it. Which finger does what
    /// is <see cref="TouchGestures"/>' business; a finger that starts on UI is left to the UI. The glue sets
    /// <see cref="IsOverUI"/>, <see cref="Orbit"/> and <see cref="Controls"/> and shows the joystick from
    /// <see cref="Changed"/>.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [DisallowMultipleComponent]
    public sealed class TouchscreenController : MonoBehaviour
    {
        public TouchGestures Gestures { get; } = new TouchGestures();

        /// <summary>Where the joystick and its buttons put their values.</summary>
        public ExternalAvatarControls Controls { get; set; } = new ExternalAvatarControls();

        /// <summary>The camera that looks and zooms. Null: the fingers still move the avatar.</summary>
        public OrbitCamera Orbit { get; set; }

        /// <summary>When set and false, fingers are ignored and let go of (typing, menus, controls hidden).</summary>
        public Func<bool> Active { get; set; }

        /// <summary>
        /// When set and true, fingers are ignored and let go of, as with <see cref="Active"/>: a build gesture holds a
        /// handle or a placement (SPEC_ANDROID 5), so a slip must not move the view or the avatar. Fingers that are
        /// down when it ends stay ignored until they lift.
        /// </summary>
        public Func<bool> Suspended { get; set; }

        /// <summary>The touchscreen read; null reads <see cref="Touchscreen.current"/>.</summary>
        public Touchscreen Device { get; set; }

        /// <summary>Raised when the joystick appeared, moved or went away.</summary>
        public event Action Changed;

        /// <summary>The pixel size of the screen; zero (the default) reads <see cref="Screen"/>. For tests.</summary>
        public Vector2 ScreenSizeOverride { get; set; }

        /// <summary>Where the world on screen ends, pixels from the left (an open sheet's left edge); null or 0 or less: the screen's width.</summary>
        public Func<float> WorldRight { get; set; }

        /// <summary>Pixels per dp; zero (the default) derives it from the screen's dpi. For tests.</summary>
        public float DpScaleOverride { get; set; }

        /// <summary>True once any finger has been seen.</summary>
        public bool SeenTouch { get; private set; }

        bool wasActive;
        bool wasJoystick;

        // Touches on the screen while the controls were off, by (id, start time): ignored until they lift, even when
        // first seen moving.
        readonly HashSet<(int, double)> heldWhileOff = new HashSet<(int, double)>();
        readonly List<(int, double)> scratch = new List<(int, double)>();
        Vector2 lastOrigin, lastThumb;

        public Func<Vector2, bool> IsOverUI
        {
            get => Gestures.IsOverUI;
            set => Gestures.IsOverUI = value;
        }

        /// <summary>Pixels per density-independent pixel on this screen (1 or more).</summary>
        public static float ScreenDpScale() => Mathf.Max(1f, Screen.dpi / 160f);

        void Update() => Step();

        /// <summary>Reads the device once and applies it. Update calls this; tests may too.</summary>
        public void Step()
        {
            var ts = Device ?? Touchscreen.current;
            bool active = ts != null && (Active == null || Active()) && !(Suspended?.Invoke() ?? false);
            if (!active)
            {
                if (wasActive) Release();
                wasActive = false;
                if (ts != null) RememberHeldFingers(ts);
                return;
            }
            wasActive = true;
            Gestures.ScreenSize = ScreenSizeOverride != Vector2.zero ? ScreenSizeOverride : new Vector2(Screen.width, Screen.height);
            Gestures.DpScale = DpScaleOverride > 0f ? DpScaleOverride : ScreenDpScale();
            Gestures.WorldRight = WorldRight?.Invoke() ?? 0f;

            var touches = ts.touches;
            if (heldWhileOff.Count > 0) ForgetLiftedHeldFingers(ts);
            for (int i = 0; i < touches.Count; i++)
            {
                var t = touches[i];
                var phase = t.phase.ReadValue();
                if (phase == TouchPhase.None) continue;
                SeenTouch = true;
                int id = t.touchId.ReadValue();
                var pos = t.position.ReadValue();
                switch (phase)
                {
                    case TouchPhase.Began:
                        Gestures.FingerDown(id, pos, Time.unscaledTime);
                        break;
                    case TouchPhase.Moved:
                    case TouchPhase.Stationary:
                        // Landed and moved within one input update: the touch never reads Began (the Input System
                        // overwrites the phase), so it lands here, where it started. A finger that was down while the
                        // controls were off stays unknown, so ignored.
                        if (!Gestures.HasFinger(id) && !heldWhileOff.Contains((id, t.startTime.ReadValue())))
                            Gestures.FingerDown(id, t.startPosition.ReadValue(), Time.unscaledTime);
                        Gestures.FingerMove(id, pos);
                        break;
                    case TouchPhase.Ended:
                    case TouchPhase.Canceled:
                        Gestures.FingerMove(id, pos);
                        Gestures.FingerUp(id);
                        break;
                }
            }

            Controls.Move = Gestures.Move;
            Controls.Run = Gestures.Run;

            if (Orbit != null && Orbit.InputEnabled)
            {
                Orbit.OrbitByPointer(Gestures.TakeLookDelta());
                float ratio = Gestures.TakePinchRatio();
                if (ratio != 1f) Orbit.PinchBy(ratio);
            }
            else
            {
                Gestures.TakeLookDelta();
                Gestures.TakePinchRatio();
            }
            NotifyChanged();
        }

        static bool InProgress(TouchPhase p) => p == TouchPhase.Began || p == TouchPhase.Moved || p == TouchPhase.Stationary;

        void RememberHeldFingers(Touchscreen ts)
        {
            var touches = ts.touches;
            for (int i = 0; i < touches.Count; i++)
                if (InProgress(touches[i].phase.ReadValue()))
                    heldWhileOff.Add((touches[i].touchId.ReadValue(), touches[i].startTime.ReadValue()));
        }

        void ForgetLiftedHeldFingers(Touchscreen ts)
        {
            scratch.Clear();
            foreach (var held in heldWhileOff)
            {
                bool down = false;
                var touches = ts.touches;
                for (int i = 0; i < touches.Count && !down; i++)
                    down = InProgress(touches[i].phase.ReadValue()) && touches[i].touchId.ReadValue() == held.Item1
                           && touches[i].startTime.ReadValue() == held.Item2;
                if (!down) scratch.Add(held);
            }
            foreach (var lifted in scratch) heldWhileOff.Remove(lifted);
        }

        void Release()
        {
            Gestures.Reset();
            Controls.Move = Vector2.zero;
            Controls.Run = false;
            NotifyChanged();
        }

        void NotifyChanged()
        {
            bool joystick = Gestures.JoystickActive;
            if (joystick == wasJoystick && (!joystick || (Gestures.JoystickOrigin == lastOrigin && Gestures.JoystickThumb == lastThumb))) return;
            wasJoystick = joystick;
            lastOrigin = Gestures.JoystickOrigin;
            lastThumb = Gestures.JoystickThumb;
            Changed?.Invoke();
        }

        void OnDisable()
        {
            if (wasActive) Release();
            wasActive = false;
        }
    }
}
