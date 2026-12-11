using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// Third-person camera around a target. Hold the right mouse button and drag to orbit (the cursor is free
    /// otherwise, so UI works); scroll to zoom from first person out to <see cref="MaxDistance"/>. Pulls in when
    /// geometry is between the camera and the target, and follows smoothly.
    /// The keys of SPEC 20.3 do the same without a mouse: Q and E turn, Page Up and Page Down tilt, plus and minus
    /// zoom (one step per press, on while held), Home resets the view. The view cube drives it through
    /// <see cref="LookFrom"/>, <see cref="ResetView"/>, <see cref="BeginZoom"/> and <see cref="OrbitByPointer"/>.
    /// </summary>
    [DefaultExecutionOrder(100)]
    [DisallowMultipleComponent]
    public sealed class OrbitCamera : MonoBehaviour
    {
        /// <summary>What the camera orbits; its position is the feet of an avatar.</summary>
        public Transform Target { get; set; }

        /// <summary>Height of the orbit pivot above the target, metres (about the eyes).</summary>
        public float PivotHeight { get; set; } = 1.6f;

        /// <summary>How much lower the pivot is while the followed avatar sits, metres (about the seated eyes).</summary>
        public float SeatedPivotDrop { get; set; } = 0.5f;

        /// <summary>
        /// While the followed avatar sits, obstacles this close behind the pivot do not pull the camera in, metres: the
        /// back of the chair it sits on would otherwise put the view in first person.
        /// </summary>
        public float SeatedIgnoreNear { get; set; } = 0.6f;

        /// <summary>The pivot height in use now: <see cref="PivotHeight"/>, lowered while the followed avatar sits.</summary>
        public float CurrentPivotHeight => PivotHeight - (followed != null && followed.IsSeated ? SeatedPivotDrop : 0f);

        /// <summary>Heading of the camera, degrees, clockwise seen from above.</summary>
        public float Yaw { get; set; }

        /// <summary>Downward tilt, degrees; positive looks down.</summary>
        public float Pitch { get; set; } = DefaultPitch;

        /// <summary>The tilt a session starts with and <see cref="ResetView"/> returns to, degrees.</summary>
        public const float DefaultPitch = 15f;

        /// <summary>The zoom distance a session starts with and <see cref="ResetView"/> returns to, metres.</summary>
        public const float DefaultDistance = 5f;

        public float MinPitch { get; set; } = -80f;
        public float MaxPitch { get; set; } = 85f;

        /// <summary>Zoom distance the camera aims for, metres; 0 is first person.</summary>
        public float Distance { get; set; } = DefaultDistance;

        public float MaxDistance { get; set; } = 15f;

        /// <summary>Zooming in below this snaps to first person.</summary>
        public float FirstPersonSnap { get; set; } = 0.8f;

        /// <summary>Below this camera distance the target's visual is hidden.</summary>
        public float FirstPersonThreshold { get; set; } = 0.45f;

        /// <summary>Degrees per pixel of mouse drag.</summary>
        public float OrbitSensitivity { get; set; } = 0.2f;

        /// <summary>Moving the mouse up tilts the view down instead of up.</summary>
        public bool InvertY { get; set; }

        /// <summary>Zoom factor per scroll notch.</summary>
        public float ZoomFactor { get; set; } = 1.2f;

        /// <summary>Turning speed of the turn keys, degrees per second.</summary>
        public float TurnRate { get; set; } = 100f;

        /// <summary>Tilting speed of the tilt keys, degrees per second.</summary>
        public float TiltRate { get; set; } = 60f;

        /// <summary>Zoom speed of a held zoom key or button, in scroll notches per second.</summary>
        public float ZoomRate { get; set; } = 5f;

        /// <summary>How long a view-cube swing or a reset takes, seconds.</summary>
        public float EaseDuration { get; set; } = 0.4f;

        /// <summary>Whether the camera eases behind the followed avatar while it walks (SPEC 20.5).</summary>
        public bool FollowBehind { get; set; } = true;

        /// <summary>Seconds after the player last turned the view before the camera follows the avatar again.</summary>
        public float FollowBehindDelay { get; set; } = 1f;

        /// <summary>Time constant of the swing behind the avatar, seconds.</summary>
        public float FollowBehindSmoothTime { get; set; } = 0.5f;

        /// <summary>When the player last turned the view (real time), for <see cref="FollowBehindDelay"/>.</summary>
        private float userTurnedAt = float.NegativeInfinity;

        /// <summary>Time constant of the pivot following the target, seconds.</summary>
        public float FollowSmoothTime { get; set; } = 0.06f;

        /// <summary>Radius of the sphere cast that keeps the camera out of walls.</summary>
        public float CollisionRadius { get; set; } = 0.2f;

        /// <summary>Layers that block the camera. Triggers (remote avatars) never block.</summary>
        public LayerMask CollisionMask { get; set; } = Physics.DefaultRaycastLayers;

        /// <summary>
        /// Whether a trigger collider also keeps the camera out (a non-solid object that is drawn, such as an
        /// awning, which avatars walk through but the camera must not see from inside). Null: triggers never do.
        /// Solid colliders always do.
        /// </summary>
        public Func<Collider, bool> TriggerBlocksView { get; set; }

        /// <summary>When false, mouse orbit and zoom and the camera keys are ignored.</summary>
        public bool InputEnabled { get; set; } = true;

        /// <summary>When set and true, starting an orbit and zooming are suppressed (the pointer is over UI).</summary>
        public Func<bool> IsPointerOverUI { get; set; }

        public Camera Camera { get; private set; }

        /// <summary>Distance from the pivot after zoom smoothing and collision pull-in.</summary>
        public float CurrentDistance { get; private set; }

        public bool IsFirstPerson { get; private set; }
        public bool IsOrbiting => orbiting;

        /// <summary>True while a view-cube swing or a reset is under way.</summary>
        public bool IsEasing => easing;

        /// <summary>Raised when the view enters or leaves first person.</summary>
        public event Action<bool> FirstPersonChanged;

        /// <summary>Raised at the end of every LateUpdate with the heading and tilt the camera now has (for the view cube).</summary>
        public event Action<float, float> ViewApplied;

        private InputAction orbitButton, lookDelta, scroll;
        private InputAction turnLeft, turnRight, tiltUp, tiltDown, zoomIn, zoomOut, reset;
        private readonly HoldRepeat keyZoomIn = new HoldRepeat(), keyZoomOut = new HoldRepeat(), buttonZoom = new HoldRepeat();
        private int buttonZoomSign;
        private bool easing;
        private float easeTime, easeFromYaw, easeToYaw, easeFromPitch, easeToPitch, easeFromDistance, easeToDistance;
        private bool easeDistance;
        private bool orbiting;
        private bool initialised;
        private Vector3 pivot, pivotVelocity;
        private float zoomDistance;
        private LocalAvatar followed;
        private readonly RaycastHit[] hits = new RaycastHit[16];

        /// <summary>
        /// Adds an orbit camera to <paramref name="camera"/>, or to <see cref="Camera.main"/>, or to a new camera
        /// tagged MainCamera when there is none.
        /// </summary>
        public static OrbitCamera Create(Camera camera = null)
        {
            if (camera == null) camera = Camera.main;
            if (camera == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                camera = go.AddComponent<Camera>();
                camera.nearClipPlane = 0.05f;
                if (FindAnyObjectByType<AudioListener>() == null) go.AddComponent<AudioListener>();
            }
            var orbit = camera.GetComponent<OrbitCamera>();
            if (orbit == null) orbit = camera.gameObject.AddComponent<OrbitCamera>();
            return orbit;
        }

        /// <summary>
        /// Follows the local avatar: orbits it, makes its movement relative to this camera's heading, hides its
        /// visual in first person, and starts behind it.
        /// </summary>
        public void Follow(LocalAvatar avatar)
        {
            if (followed != null && followed.Visual != null) followed.Visual.SetVisible(true);
            followed = avatar;
            if (avatar == null)
            {
                Target = null;
                return;
            }
            Target = avatar.transform;
            avatar.ViewYaw = () => Yaw;
            StopEasing();
            Yaw = avatar.CurrentPose.Yaw;
            avatar.Visual.SetVisible(!IsFirstPerson);
            SnapToTarget();
        }

        /// <summary>Jumps to the target without smoothing (after a teleport, for example).</summary>
        public void SnapToTarget()
        {
            if (Target == null) return;
            pivot = Target.position + Vector3.up * CurrentPivotHeight;
            pivotVelocity = Vector3.zero;
            zoomDistance = Distance;
            initialised = true;
            Apply(snap: true);
        }

        /// <summary>Rotates the view: x adds to yaw, y adds to pitch (degrees). Stops a swing under way.</summary>
        public void Orbit(Vector2 degrees)
        {
            if (degrees == Vector2.zero) return;
            userTurnedAt = Time.unscaledTime;
            StopEasing();
            Yaw = AvatarMotion.NormalizeYaw(Yaw + degrees.x);
            Pitch = Mathf.Clamp(Pitch + degrees.y, MinPitch, MaxPitch);
        }

        /// <summary>
        /// Rotates the view as a right-button drag of <paramref name="pixels"/> would (screen pixels, y up): with the
        /// mouse sensitivity and the invert setting. The view cube's drag uses this.
        /// </summary>
        public void OrbitByPointer(Vector2 pixels) =>
            Orbit(new Vector2(pixels.x, InvertY ? pixels.y : -pixels.y) * OrbitSensitivity);

        /// <summary>
        /// A two-finger pinch: <paramref name="ratio"/> is the new distance between the fingers over the old, so above 1
        /// (spreading) zooms in and below 1 zooms out, by the same factor per notch as the scroll wheel.
        /// </summary>
        public void PinchBy(float ratio)
        {
            if (ratio <= 0f || float.IsNaN(ratio) || float.IsInfinity(ratio) || Mathf.Approximately(ratio, 1f)) return;
            ZoomBy(Mathf.Log(ratio) / Mathf.Log(ZoomFactor));
        }

        /// <summary>
        /// Swings the view, eased, to look at the pivot from <paramref name="direction"/> (world space): a view-cube
        /// face, edge or corner. See <see cref="CameraView.LookFrom"/>.
        /// </summary>
        public void LookFrom(Vector3 direction)
        {
            userTurnedAt = Time.unscaledTime;
            var (yaw, pitch) = CameraView.LookFrom(direction, Yaw, Pitch, MinPitch, MaxPitch);
            EaseTo(yaw, pitch, null);
        }

        /// <summary>
        /// The view a session starts with, eased: behind the followed avatar (or the target), at the default tilt and
        /// zoom distance.
        /// </summary>
        public void ResetView()
        {
            userTurnedAt = Time.unscaledTime;
            float yaw = followed != null ? followed.CurrentPose.Yaw : Target != null ? Target.eulerAngles.y : Yaw;
            EaseTo(yaw, DefaultPitch, DefaultDistance);
        }

        /// <summary>Starts an eased swing to the given heading, tilt and (when given) zoom distance, within the limits.</summary>
        public void EaseTo(float yaw, float pitch, float? distance)
        {
            easeFromYaw = Yaw;
            easeToYaw = AvatarMotion.NormalizeYaw(yaw);
            easeFromPitch = Pitch;
            easeToPitch = Mathf.Clamp(pitch, MinPitch, MaxPitch);
            easeDistance = distance.HasValue;
            easeFromDistance = Distance;
            easeToDistance = distance.HasValue ? Mathf.Clamp(distance.Value, 0f, MaxDistance) : Distance;
            easeTime = 0f;
            easing = true;
            if (EaseDuration <= 0f) StepEase(0f);
        }

        /// <summary>Advances a swing by <paramref name="dt"/> seconds (LateUpdate calls this).</summary>
        public void StepEase(float dt)
        {
            if (!easing) return;
            easeTime += Mathf.Max(0f, dt);
            float t = EaseDuration <= 0f ? 1f : easeTime / EaseDuration;
            Yaw = CameraView.EaseYaw(easeFromYaw, easeToYaw, t);
            Pitch = Mathf.Lerp(easeFromPitch, easeToPitch, CameraView.Ease(t));
            if (easeDistance) Distance = Mathf.Lerp(easeFromDistance, easeToDistance, CameraView.Ease(t));
            if (t >= 1f)
            {
                Yaw = easeToYaw;
                Pitch = easeToPitch;
                if (easeDistance) Distance = easeToDistance;
                easing = false;
            }
        }

        private void StopEasing() => easing = false;

        /// <summary>
        /// While the followed avatar walks and the player is not turning the camera, the camera eases behind the
        /// avatar (SPEC 20.5). It waits <see cref="FollowBehindDelay"/> seconds after the player last turned the view,
        /// so a drag is never fought. Keys and movement are unchanged: walking is relative to the camera, so the avatar
        /// turns toward where it walks and the camera settles behind it.
        /// </summary>
        private void StepFollowBehind(float dt)
        {
            if (!FollowBehind || followed == null || easing || followed.IsSeated || !followed.IsMoving) return;
            if (Time.unscaledTime - userTurnedAt < FollowBehindDelay) return;
            Yaw = CameraView.FollowBehind(Yaw, followed.CurrentPose.Yaw, dt, FollowBehindSmoothTime);
        }

        /// <summary>
        /// Turns, tilts and zooms at the held-key rates for <paramref name="dt"/> seconds: <paramref name="turn"/> +1
        /// turns right (the heading grows), <paramref name="tilt"/> +1 tilts the view up, <paramref name="zoom"/> +1
        /// zooms in; each from -1 to +1. Within the same limits as the mouse.
        /// </summary>
        public void Nudge(float turn, float tilt, float zoom, float dt)
        {
            if (dt <= 0f) return;
            if (turn != 0f || tilt != 0f) Orbit(new Vector2(turn * TurnRate * dt, -tilt * TiltRate * dt));
            if (zoom != 0f) ZoomBy(zoom * ZoomRate * dt);
        }

        /// <summary>
        /// The on-screen zoom button <paramref name="sign"/> (+1 in, -1 out) went down: zooms one step now and on
        /// while held, until <see cref="EndZoom"/>.
        /// </summary>
        public void BeginZoom(int sign)
        {
            if (sign == 0) return;
            buttonZoomSign = sign > 0 ? 1 : -1;
            ZoomBy(buttonZoomSign * buttonZoom.Press());
        }

        /// <summary>The on-screen zoom button was released.</summary>
        public void EndZoom()
        {
            buttonZoom.Release();
            buttonZoomSign = 0;
        }

        /// <summary>Advances the held zoom buttons and keys by <paramref name="dt"/> seconds (LateUpdate calls this).</summary>
        public void StepHeldZoom(float dt)
        {
            float notches = buttonZoomSign * buttonZoom.Tick(dt, ZoomRate)
                            + keyZoomIn.Tick(dt, ZoomRate) - keyZoomOut.Tick(dt, ZoomRate);
            if (notches != 0f) ZoomBy(notches);
        }

        private void ZoomBy(float notches)
        {
            if (notches == 0f) return;
            if (easing && easeDistance) StopEasing();
            Zoom(notches);
        }

        /// <summary>Zooms by scroll notches: positive zooms in, toward first person.</summary>
        public void Zoom(float notches)
        {
            if (notches == 0f) return;
            float d = Distance;
            if (notches > 0f)
            {
                d /= Mathf.Pow(ZoomFactor, notches);
                if (d < FirstPersonSnap) d = 0f;
            }
            else
            {
                d = d < FirstPersonSnap ? FirstPersonSnap : d * Mathf.Pow(ZoomFactor, -notches);
            }
            Distance = Mathf.Clamp(d, 0f, MaxDistance);
        }

        private void Awake()
        {
            Camera = GetComponent<Camera>();
            orbitButton = new InputAction("Orbit", InputActionType.Button, "<Mouse>/rightButton");
            lookDelta = new InputAction("Look", InputActionType.Value, "<Mouse>/delta", expectedControlType: "Vector2");
            scroll = new InputAction("Zoom", InputActionType.Value, "<Mouse>/scroll", expectedControlType: "Vector2");
            orbitButton.Enable();
            lookDelta.Enable();
            scroll.Enable();
            turnLeft = Key("CameraTurnLeft", "<Keyboard>/q");
            turnRight = Key("CameraTurnRight", "<Keyboard>/e");
            tiltUp = Key("CameraTiltUp", "<Keyboard>/pageUp");
            tiltDown = Key("CameraTiltDown", "<Keyboard>/pageDown");
            zoomIn = Key("CameraZoomIn", "<Keyboard>/equals", "<Keyboard>/numpadPlus");
            zoomOut = Key("CameraZoomOut", "<Keyboard>/minus", "<Keyboard>/numpadMinus");
            reset = Key("CameraReset", "<Keyboard>/home");
        }

        private static InputAction Key(string name, params string[] bindings)
        {
            var a = new InputAction(name, InputActionType.Button);
            foreach (var b in bindings) a.AddBinding(b);
            a.Enable();
            return a;
        }

        private void OnDestroy()
        {
            if (orbiting) ReleaseCursor();
            orbitButton?.Dispose();
            lookDelta?.Dispose();
            scroll?.Dispose();
            turnLeft?.Dispose();
            turnRight?.Dispose();
            tiltUp?.Dispose();
            tiltDown?.Dispose();
            zoomIn?.Dispose();
            zoomOut?.Dispose();
            reset?.Dispose();
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            ReadInput();
            ReadKeys(dt);
            StepHeldZoom(dt);
            StepEase(dt);
            StepFollowBehind(dt);
            if (Target == null) return;
            if (!initialised) SnapToTarget();
            Apply(snap: false);
            ViewApplied?.Invoke(Yaw, Pitch);
        }

        /// <summary>
        /// The camera keys (SPEC 20.3). Ignored while input is off (typing, menus) and while Ctrl, Alt or the system
        /// key is held (the build tools' chords).
        /// </summary>
        private void ReadKeys(float dt)
        {
            var kb = Keyboard.current;
            bool chord = kb != null && (kb.ctrlKey.isPressed || kb.altKey.isPressed || kb.leftMetaKey.isPressed || kb.rightMetaKey.isPressed);
            if (!InputEnabled || chord)
            {
                keyZoomIn.Release();
                keyZoomOut.Release();
                return;
            }
            float turn = (turnRight.IsPressed() ? 1f : 0f) - (turnLeft.IsPressed() ? 1f : 0f);
            float tilt = (tiltUp.IsPressed() ? 1f : 0f) - (tiltDown.IsPressed() ? 1f : 0f);
            Nudge(turn, tilt, 0f, dt);
            KeyZoom(zoomIn, keyZoomIn, 1f);
            KeyZoom(zoomOut, keyZoomOut, -1f);
            if (reset.WasPressedThisFrame()) ResetView();
        }

        private void KeyZoom(InputAction key, HoldRepeat hold, float sign)
        {
            if (key.WasPressedThisFrame()) ZoomBy(sign * hold.Press());
            else if (!key.IsPressed()) hold.Release();
        }

        private void ReadInput()
        {
            if (!InputEnabled)
            {
                if (orbiting) ReleaseCursor();
                EndZoom();
                return;
            }
            bool overUI = IsPointerOverUI != null && IsPointerOverUI();
            if (!orbiting && orbitButton.WasPressedThisFrame() && !overUI)
            {
                orbiting = true;
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            else if (orbiting && !orbitButton.IsPressed())
            {
                ReleaseCursor();
            }

            if (orbiting)
            {
                var d = lookDelta.ReadValue<Vector2>();
                Orbit(new Vector2(d.x, InvertY ? d.y : -d.y) * OrbitSensitivity);
            }

            if (!overUI)
            {
                float s = scroll.ReadValue<Vector2>().y;
                // Older Input System versions report 120 per notch on some platforms; newer ones about 1.
                if (Mathf.Abs(s) >= 20f) s /= 120f;
                if (Mathf.Abs(s) > 0.01f) ZoomBy(Mathf.Clamp(s, -3f, 3f));
            }
        }

        private void ReleaseCursor()
        {
            orbiting = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void Apply(bool snap)
        {
            float dt = Time.deltaTime;
            var pivotTarget = Target.position + Vector3.up * CurrentPivotHeight;
            if (snap || (pivotTarget - pivot).sqrMagnitude > 100f)
            {
                pivot = pivotTarget;
                pivotVelocity = Vector3.zero;
            }
            else if (dt > 0f)
            {
                pivot = Vector3.SmoothDamp(pivot, pivotTarget, ref pivotVelocity, FollowSmoothTime, Mathf.Infinity, dt);
            }

            float zk = snap ? 1f : 1f - Mathf.Exp(-12f * dt);
            zoomDistance = Mathf.Lerp(zoomDistance, Distance, zk);
            if (Mathf.Abs(zoomDistance - Distance) < 0.005f) zoomDistance = Distance;

            var rotation = Quaternion.Euler(Pitch, Yaw, 0f);
            var back = rotation * Vector3.back;
            float allowed = ObstacleDistance(pivot, back, zoomDistance);
            if (allowed < CurrentDistance || snap) CurrentDistance = allowed; // pull in at once
            else CurrentDistance = Mathf.Lerp(CurrentDistance, allowed, 1f - Mathf.Exp(-6f * dt)); // ease back out
            CurrentDistance = Mathf.Min(CurrentDistance, zoomDistance);

            transform.SetPositionAndRotation(pivot + back * CurrentDistance, rotation);

            bool firstPerson = CurrentDistance < FirstPersonThreshold;
            if (firstPerson != IsFirstPerson)
            {
                IsFirstPerson = firstPerson;
                if (followed != null && followed.Visual != null) followed.Visual.SetVisible(!firstPerson);
                FirstPersonChanged?.Invoke(firstPerson);
            }
        }

        private float ObstacleDistance(Vector3 from, Vector3 direction, float distance)
        {
            if (distance <= 0.01f) return distance;
            var triggers = TriggerBlocksView != null ? QueryTriggerInteraction.Collide : QueryTriggerInteraction.Ignore;
            int n = Physics.SphereCastNonAlloc(from, CollisionRadius, direction, hits, distance, CollisionMask, triggers);
            float best = distance;
            float ignoreNear = followed != null && followed.IsSeated ? SeatedIgnoreNear : 0f;
            for (int i = 0; i < n; i++)
            {
                var h = hits[i];
                if (h.collider == null) continue;
                if (h.collider.isTrigger && (TriggerBlocksView == null || !TriggerBlocksView(h.collider))) continue;
                if (h.distance < ignoreNear) continue;
                if (Target != null && h.collider.transform.IsChildOf(Target)) continue;
                if (h.distance <= 0f && h.point == Vector3.zero) continue; // started inside: ignore
                if (h.distance < best) best = h.distance;
            }
            return Mathf.Max(0f, best);
        }
    }
}
