using System;
using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// The player's own avatar: a <see cref="CharacterController"/> that walks, runs, jumps, swims (in the sea or a
    /// water object, where it floats up to the surface; see <see cref="AvatarWater"/>) and flies, moving
    /// relative to the view heading, keeping to <see cref="MoveLimits"/> and the world bounds. Knows nothing about
    /// networking; the owner samples <see cref="CurrentPose"/> (or listens to <see cref="PoseChanged"/>) and calls
    /// <see cref="Teleport"/> for spawns and server corrections.
    /// <para>
    /// Sitting: the owner calls <see cref="SitOn"/> when the server seats the avatar (and again when the seat moves).
    /// Seated, nothing is simulated: the collider is off (so it neither fights a solid seat nor is pushed off it), the
    /// pose stays at the seat point with the "sit" hint. Any movement input (a move key, jump, the fly toggle) raises
    /// <see cref="StandRequested"/> (the owner sends Stand) and steps the avatar out in front of the seat, to the
    /// first free standing spot, before it moves on normally; <see cref="LeaveSeat"/> does the same when the server
    /// stands the avatar up.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [DisallowMultipleComponent]
    public sealed class LocalAvatar : MonoBehaviour
    {
        public const float ControllerHeight = 1.8f;
        public const float ControllerRadius = 0.3f;

        /// <summary>Downward acceleration on the ground and in the air, m/s².</summary>
        public float Gravity { get; set; } = 20f;

        /// <summary>Terminal fall speed, m/s; under the server's 60 m/s vertical limit.</summary>
        public const float MaxFallSpeed = 55f;

        /// <summary>Upward speed of a jump, m/s (about 0.9 m high with the default gravity).</summary>
        public float JumpSpeed { get => jumpSpeed; set => jumpSpeed = Mathf.Clamp(value, 0f, MaxRiseSpeed); }

        /// <summary>Highest upward speed on foot, m/s; under the server's 10 m/s vertical limit.</summary>
        public const float MaxRiseSpeed = 9.5f;

        private float jumpSpeed = 6f;

        public float GroundAcceleration { get; set; } = 28f;
        public float GroundDeceleration { get; set; } = 36f;
        public float AirAcceleration { get; set; } = 8f;
        public float FlyAcceleration { get; set; } = 24f;
        public float FlyDeceleration { get; set; } = 30f;

        /// <summary>Fraction of fly speed used while flying without the run key.</summary>
        public float FlySlowFactor { get; set; } = 0.5f;

        /// <summary>How quickly the avatar turns toward its direction of travel; higher is snappier.</summary>
        public float TurnSharpness { get; set; } = 12f;

        /// <summary>Read each frame. Defaults to <see cref="KeyboardAvatarInput"/>; replace for tests or scripted moves.</summary>
        public ILocalAvatarInput InputSource { get; set; }

        /// <summary>
        /// When false (a text field has focus, a menu is open) input is ignored, Caps Lock too (typing does not flip
        /// the run lock); gravity still applies.
        /// </summary>
        public bool InputEnabled { get; set; } = true;

        /// <summary>
        /// The run lock (Caps Lock): while on, the avatar runs as if the run key were held, and the run key changes
        /// nothing. Each press of the key flips it; it starts off. The client keeps it, not the keyboard's lock light.
        /// </summary>
        public bool RunLocked { get; set; }

        /// <summary>
        /// Running is on: the run lock, or the run key held (while input is enabled). Shown in the status bar whether
        /// or not the avatar moves. On the ground it runs; flying, it flies at full speed; swimming, it swims faster.
        /// </summary>
        public bool IsRunning => RunLocked || (InputEnabled && InputSource != null && InputSource.Run);

        /// <summary>
        /// Heading the movement keys are relative to, degrees. <see cref="OrbitCamera.Follow"/> sets it to the
        /// camera's yaw. Null means the main camera's heading, or the avatar's own if there is no camera.
        /// </summary>
        public Func<float> ViewYaw { get; set; }

        public AvatarPose CurrentPose { get; private set; }

        public MoveLimits Limits => limits;
        public bool IsFlying => flying;
        public bool IsGrounded => grounded;

        /// <summary>Standing or moving in open water (see <see cref="AvatarWater"/>), not flying.</summary>
        public bool IsSwimming => swimming;

        /// <summary>
        /// While true the avatar stays where it is, neither falling nor taking input: its ground is not built yet
        /// (the world's terrain is still on its way, SPEC 23), so it would fall through where the ground will be.
        /// </summary>
        public bool WaitingForGround { get; set; }

        /// <summary>True while moving or in the air; a sender can drop to a low report rate when false.</summary>
        public bool IsMoving => velocity.sqrMagnitude > 0.0025f || (!grounded && !flying);

        /// <summary>The avatar's entity id, set by the owner. Stored on its <see cref="AvatarId"/>.</summary>
        public ulong Id
        {
            get => avatarId.Id;
            set => avatarId.Id = value;
        }

        public string DisplayName { get; private set; } = "";

        /// <summary>
        /// Whether the player sees their own name tag in third person. Default false, as in most third-person
        /// games: your own name over your head only covers the view. It is always hidden in first person.
        /// </summary>
        public bool ShowNameTag
        {
            get => showNameTag;
            set
            {
                showNameTag = value;
                if (Visual?.NameTag != null) Visual.NameTag.Suppressed = !value;
            }
        }

        private bool showNameTag;
        public IAvatarVisual Visual { get; private set; }

        /// <summary>Where worn items hang on the body.</summary>
        public AvatarAttachments Attachments { get; private set; }
        public CharacterController Controller => controller;

        /// <summary>
        /// Raised at the end of a frame in which the pose changed (moved more than a millimetre, turned, or changed
        /// mode or animation), and after <see cref="Teleport"/>. Not raised while standing still.
        /// </summary>
        public event Action<AvatarPose> PoseChanged;

        /// <summary>Raised after <see cref="Teleport"/>.</summary>
        public event Action<AvatarPose> Teleported;

        /// <summary>
        /// Movement input while seated: the avatar is standing up (it has already left the seat locally). Raised once
        /// with the seat's id; the owner tells the server (Stand).
        /// </summary>
        public event Action<ulong> StandRequested;

        /// <summary>The seat the avatar sits on, 0 when standing (or stepping out of one).</summary>
        public ulong SeatedOn => seatedOn;

        /// <summary>Sitting on a seat (see <see cref="SitOn"/>).</summary>
        public bool IsSeated => seatedOn != 0;

        /// <summary>Getting up: moving from the seat to the standing spot in front of it, collisions off.</summary>
        public bool IsSteppingOut => steppingOut;

        /// <summary>The seat point the avatar last sat on (where standing up starts).</summary>
        public Vector3 LastSeatPoint => seatPoint;

        /// <summary>Speed of stepping out of a seat, m/s (under the walking limit of 2 m/s).</summary>
        public const float StepOutSpeed = 1.5f;

        /// <summary>How far in front of the seat point the avatar tries to stand, metres, nearest first.</summary>
        public static readonly float[] StepOutDistances = { 0.5f, 0.65f, 0.85f, 1.1f };

        /// <summary>
        /// A standing spot is at most this far above the seat point, metres: the floor in front of a chair, not the
        /// table beyond it.
        /// </summary>
        public const float StepOutClimb = 0.05f;

        private CharacterController controller;
        private AvatarId avatarId;
        private KeyboardAvatarInput ownedInput;
        private MoveLimits limits = MoveLimits.Default;
        private Vector3 velocity;
        private float yaw;
        private bool flying;
        private bool grounded;
        private bool swimming;
        private bool hasRaised;
        private AvatarPose lastRaised;
        private ulong seatedOn;
        private Vector3 seatPoint;
        private bool steppingOut;
        private Vector3 stepFrom, stepTo;
        private float stepTime, stepDuration;
        private bool flyAfterStepOut;
        private static readonly Collider[] overlapBuffer = new Collider[16];
        private static readonly RaycastHit[] downHits = new RaycastHit[16];

        /// <summary>Creates the avatar with keyboard input at <paramref name="spawn"/>.</summary>
        public static LocalAvatar Create(string displayName, AvatarLook look, MoveLimits limits, AvatarPose spawn)
        {
            var go = new GameObject("LocalAvatar");
            var avatar = go.AddComponent<LocalAvatar>();
            avatar.SetLimits(limits);
            avatar.SetLook(look);
            avatar.SetName(displayName);
            avatar.Teleport(spawn);
            return avatar;
        }

        /// <summary>Creates the avatar at the origin with default limits and look.</summary>
        public static LocalAvatar Create(string displayName = "") =>
            Create(displayName, AvatarLook.Default, MoveLimits.Default, new AvatarPose(Vector3.zero, 0f));

        private void Awake()
        {
            controller = GetComponent<CharacterController>();
            controller.height = ControllerHeight;
            controller.radius = ControllerRadius;
            controller.center = new Vector3(0f, ControllerHeight * 0.5f, 0f);
            controller.stepOffset = 0.4f;
            controller.slopeLimit = 50f;
            controller.skinWidth = 0.03f;
            controller.minMoveDistance = 0f;

            avatarId = gameObject.AddComponent<AvatarId>();
            avatarId.IsLocal = true;

            if (InputSource == null)
            {
                ownedInput = new KeyboardAvatarInput();
                InputSource = ownedInput;
            }

            Visual = AvatarVisuals.CreateFor(transform);
            Attachments = AvatarAttachments.Add(gameObject, Visual);
            ShowNameTag = showNameTag;
            yaw = AvatarMotion.NormalizeYaw(transform.eulerAngles.y);
            CurrentPose = MakePose(Vector3.zero, false);
        }

        private void OnDestroy()
        {
            ownedInput?.Dispose();
            ownedInput = null;
        }

        public void SetLimits(MoveLimits newLimits)
        {
            limits = newLimits;
            var p = transform.position;
            var clamped = AvatarMotion.ClampToBounds(p, limits);
            if (clamped != p) PlaceAt(clamped);
        }

        /// <summary>The look last given to <see cref="SetLook"/>.</summary>
        public AvatarLook Look { get; private set; } = AvatarLook.Default;

        public void SetLook(AvatarLook look)
        {
            Look = look;
            Visual.SetLook(look);
            if (Attachments != null) Attachments.SetVisual(Visual);
        }

        public void SetName(string displayName)
        {
            DisplayName = displayName ?? "";
            Visual.SetName(DisplayName);
        }

        /// <summary>Starts or stops flying from code.</summary>
        public void SetFlying(bool fly)
        {
            flying = fly;
            if (fly) velocity.y = Mathf.Max(0f, velocity.y);
        }

        /// <summary>
        /// Puts the avatar exactly at <paramref name="pose"/> (clamped into the bounds), facing its yaw, flying if
        /// its mode is Fly, with zero velocity. Used at spawn and for server corrections.
        /// </summary>
        public void Teleport(AvatarPose pose)
        {
            // The server moved us: off any seat, and the collider back on.
            seatedOn = 0;
            steppingOut = false;
            flyAfterStepOut = false;
            controller.enabled = true;
            velocity = Vector3.zero;
            flying = pose.Mode == MoveKind.Fly;
            grounded = false;
            yaw = AvatarMotion.NormalizeYaw(pose.Yaw);
            PlaceAt(AvatarMotion.ClampToBounds(pose.Position, limits));
            var placed = MakePose(Vector3.zero, false);
            placed.Animation = flying ? AvatarAnimations.Fly : AvatarAnimations.Idle;
            CurrentPose = placed;
            Visual.UpdatePose(CurrentPose, 0f);
            RaisePoseChanged(force: true);
            Teleported?.Invoke(CurrentPose);
        }

        /// <summary>
        /// The server seated the avatar on <paramref name="seatId"/>: snaps to the seat point and yaw of
        /// <paramref name="seat"/> and stops simulating until standing up. Called again as the seat moves.
        /// </summary>
        public void SitOn(ulong seatId, AvatarPose seat)
        {
            if (seatId == 0)
            {
                LeaveSeat();
                return;
            }
            bool changed = seatedOn != seatId;
            seatedOn = seatId;
            steppingOut = false;
            flyAfterStepOut = false;
            velocity = Vector3.zero;
            flying = false;
            swimming = false;
            grounded = true;
            yaw = AvatarMotion.NormalizeYaw(seat.Yaw);
            controller.enabled = false;
            seatPoint = AvatarMotion.ClampToBounds(seat.Position, limits);
            PlaceAt(seatPoint);
            CurrentPose = SeatedPose();
            Visual.UpdatePose(CurrentPose, 0f);
            RaisePoseChanged(force: changed);
        }

        /// <summary>
        /// Stands up without asking the server (it already stood the avatar up: the seat went away, or stopped being a
        /// seat): steps out of the seat as for movement input. Does nothing when not seated.
        /// </summary>
        public void LeaveSeat()
        {
            if (seatedOn == 0) return;
            seatedOn = 0;
            BeginStepOut(Vector3.zero);
        }

        private AvatarPose SeatedPose() => new AvatarPose
        {
            Position = transform.position,
            Yaw = yaw,
            Velocity = Vector3.zero,
            Mode = MoveKind.Walk,
            Animation = AvatarAnimations.Sit,
            SeatedOn = seatedOn,
        };

        /// <summary>
        /// Where to stand on getting up from <paramref name="seat"/> facing <paramref name="seatYaw"/>: the nearest
        /// spot in front of the seat (then toward <paramref name="preferred"/>, then to the sides and behind) where the
        /// avatar's capsule is free, on whatever surface is under it (no higher than <see cref="StepOutClimb"/> above
        /// the seat). Null when there is none within reach.
        /// </summary>
        public static Vector3? FindStandingSpot(Vector3 seat, float seatYaw, Vector3 preferred, Collider ignore = null)
        {
            var forward = Quaternion.Euler(0f, seatYaw, 0f) * Vector3.forward;
            var right = Quaternion.Euler(0f, seatYaw, 0f) * Vector3.right;
            var dirs = new System.Collections.Generic.List<Vector3> { forward };
            preferred.y = 0f;
            if (preferred.sqrMagnitude > 1e-4f) dirs.Add(preferred.normalized);
            dirs.Add((forward + right).normalized);
            dirs.Add((forward - right).normalized);
            dirs.Add(right);
            dirs.Add(-right);
            dirs.Add(-forward);
            foreach (var dir in dirs)
            {
                foreach (float d in StepOutDistances)
                {
                    var p = seat + dir * d;
                    if (!GroundUnder(p, seat.y + StepOutClimb, ignore, out float ground)) continue;
                    var feet = new Vector3(p.x, ground, p.z);
                    if (CapsuleFree(feet, ignore)) return feet;
                }
            }
            return null;
        }

        /// <summary>The highest solid surface under <paramref name="p"/> no higher than <paramref name="top"/>, within 3 m below it.</summary>
        private static bool GroundUnder(Vector3 p, float top, Collider ignore, out float ground)
        {
            ground = 0f;
            Physics.SyncTransforms();
            int n = Physics.RaycastNonAlloc(new Vector3(p.x, top, p.z), Vector3.down, downHits, 3f + top - p.y, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                var c = downHits[i].collider;
                if (c == null || c == ignore || c is CharacterController) continue;
                if (downHits[i].distance <= 0f) continue; // starts inside something
                best = Mathf.Max(best, downHits[i].point.y);
            }
            if (best == float.NegativeInfinity) return false;
            ground = best;
            return true;
        }

        /// <summary>Whether a standing capsule with its feet at <paramref name="feet"/> touches no solid collider.</summary>
        private static bool CapsuleFree(Vector3 feet, Collider ignore)
        {
            const float lift = 0.05f;
            float r = ControllerRadius - 0.02f;
            var bottom = feet + Vector3.up * (r + lift);
            var top = feet + Vector3.up * (ControllerHeight - r);
            int n = Physics.OverlapCapsuleNonAlloc(bottom, top, r, overlapBuffer, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = overlapBuffer[i];
                if (c == null || c == ignore || c is CharacterController) continue;
                return false;
            }
            return true;
        }

        private void BeginStepOut(Vector3 preferred)
        {
            seatPoint = transform.position;
            var spot = FindStandingSpot(seatPoint, yaw, preferred, controller);
            velocity = Vector3.zero;
            if (!spot.HasValue)
            {
                // Nowhere free to stand: stand where we sat and let the controller sort it out.
                EndStepOut();
                return;
            }
            steppingOut = true;
            stepFrom = seatPoint;
            stepTo = spot.Value;
            stepTime = 0f;
            stepDuration = Mathf.Max(0.2f, Vector3.Distance(stepFrom, stepTo) / StepOutSpeed);
        }

        private void EndStepOut()
        {
            steppingOut = false;
            controller.enabled = true;
            grounded = false;
            velocity = Vector3.zero;
            if (flyAfterStepOut) SetFlying(true);
            flyAfterStepOut = false;
            Physics.SyncTransforms();
        }

        private void StepOutFrame(float dt)
        {
            var start = transform.position;
            stepTime += dt;
            float k = Mathf.Clamp01(stepTime / stepDuration);
            var horizontal = Vector3.Lerp(new Vector3(stepFrom.x, 0f, stepFrom.z), new Vector3(stepTo.x, 0f, stepTo.z), k);
            // Down onto (or up to) the standing spot early in the move, like stepping off.
            float vk = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(k * 1.6f));
            var p = new Vector3(horizontal.x, Mathf.Lerp(stepFrom.y, stepTo.y, vk), horizontal.z);
            PlaceAt(AvatarMotion.ClampToBounds(p, limits));
            var flat = stepTo - stepFrom;
            flat.y = 0f;
            if (flat.sqrMagnitude > 1e-4f)
            {
                float k2 = 1f - Mathf.Exp(-TurnSharpness * dt);
                yaw = PoseInterpolation.LerpYaw(yaw, AvatarMotion.YawOf(flat), k2);
                transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            }
            var actual = (transform.position - start) / dt;
            var hv = new Vector3(actual.x, 0f, actual.z);
            CurrentPose = new AvatarPose
            {
                Position = transform.position,
                Yaw = yaw,
                Velocity = hv,
                Mode = MoveKind.Walk,
                Animation = hv.magnitude > 0.2f ? AvatarAnimations.Walk : AvatarAnimations.Idle,
            };
            Visual.UpdatePose(CurrentPose, dt);
            RaisePoseChanged(force: false);
            if (k >= 1f) EndStepOut();
        }

        private void PlaceAt(Vector3 position)
        {
            // A CharacterController keeps its own idea of where it is; disable it while moving the transform.
            bool wasEnabled = controller.enabled;
            controller.enabled = false;
            transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            controller.enabled = wasEnabled;
            Physics.SyncTransforms();
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            if (WaitingForGround)
            {
                velocity = Vector3.zero;
                Visual.UpdatePose(CurrentPose, dt);
                return;
            }
            Step(dt);
        }

        private void Step(float dt)
        {
            var input = InputSource;
            bool jump = input != null && input.ConsumeJump();
            bool toggleFly = input != null && input.ConsumeToggleFly();
            // Caps Lock flips the run lock anywhere, seated too, but not while typing.
            if (input != null && input.ConsumeToggleRunLock() && InputEnabled) RunLocked = !RunLocked;
            if (seatedOn != 0)
            {
                // Seated: nothing moves until the player does, which stands the avatar up.
                bool active = InputEnabled && input != null;
                var wish = active ? Vector2.ClampMagnitude(input.Move, 1f) : Vector2.zero;
                if (active && (wish.sqrMagnitude > 0.01f || jump || toggleFly))
                {
                    ulong seat = seatedOn;
                    seatedOn = 0;
                    flyAfterStepOut = toggleFly;
                    BeginStepOut(AvatarMotion.ViewRelativeDirection(wish, CurrentViewYaw()));
                    StandRequested?.Invoke(seat);
                }
                else
                {
                    CurrentPose = SeatedPose();
                    Visual.UpdatePose(CurrentPose, dt);
                    RaisePoseChanged(force: false);
                    return;
                }
            }
            if (steppingOut)
            {
                StepOutFrame(dt);
                return;
            }
            Vector2 move = Vector2.zero;
            bool run = false, up = false, down = false;
            if (InputEnabled && input != null)
            {
                move = Vector2.ClampMagnitude(input.Move, 1f);
                run = input.Run || RunLocked;
                up = input.Up;
                down = input.Down;
            }
            else
            {
                jump = toggleFly = false;
            }

            if (toggleFly) SetFlying(!flying);
            // In the water: slower, and no jumping (F still takes off). In the sea the ground carries the avatar; in
            // a water object, which never blocks it, it floats up to the surface and is held there.
            float? pool = flying ? null : AvatarWater.SurfaceAt(transform.position);
            swimming = !flying && (pool.HasValue || (grounded && AvatarWater.IsSea(transform.position)));
            if (swimming) jump = false;

            float viewYaw = CurrentViewYaw();
            Vector3 desiredHorizontal;
            if (flying)
            {
                float vertical = (up ? 1f : 0f) - (down ? 1f : 0f);
                var desired = AvatarMotion.FlyVelocity(move, viewYaw, vertical, run, limits, FlySlowFactor);
                desiredHorizontal = new Vector3(desired.x, 0f, desired.z);
                velocity = AvatarMotion.Accelerate(velocity, desired, FlyAcceleration, FlyDeceleration, dt);
                velocity = Vector3.ClampMagnitude(velocity, limits.FlySpeed);
            }
            else
            {
                desiredHorizontal = AvatarMotion.GroundVelocity(move, viewYaw, run, swimming ? SwimLimits(limits) : limits);
                var horizontal = new Vector3(velocity.x, 0f, velocity.z);
                float accel = grounded ? GroundAcceleration : AirAcceleration;
                float decel = grounded ? GroundDeceleration : AirAcceleration;
                horizontal = AvatarMotion.Accelerate(horizontal, desiredHorizontal, accel, decel, dt);
                float vy = velocity.y;
                if (pool.HasValue)
                {
                    // Rise to the surface, or come down to it (falling in from above), never past it.
                    float toSurface = pool.Value - transform.position.y;
                    vy = toSurface >= 0f
                        ? Mathf.Min(AvatarWater.FloatSpeed, toSurface / dt)
                        : Mathf.Max(Mathf.Max(Mathf.Min(vy, 0f) - Gravity * dt, -MaxFallSpeed), toSurface / dt);
                }
                else if (grounded && jump)
                {
                    vy = JumpSpeed;
                    grounded = false;
                }
                else if (grounded)
                {
                    vy = 0f;
                }
                else
                {
                    vy = Mathf.Max(vy - Gravity * dt, -MaxFallSpeed);
                }
                velocity = new Vector3(horizontal.x, vy, horizontal.z);
            }

            // While standing, push down a little so the controller stays on slopes and steps down onto stairs.
            var displacement = velocity * dt;
            if (!flying && grounded && !pool.HasValue) displacement.y -= 2f * dt + 0.02f;

            var start = transform.position;
            var target = AvatarMotion.ClampToBounds(start + displacement, limits);
            var flags = controller.Move(target - start);

            var end = transform.position;
            var clampedEnd = AvatarMotion.ClampToBounds(end, limits);
            if (clampedEnd != end) PlaceAt(end = clampedEnd);

            bool onFloorOfBounds = end.y <= limits.BoundsMin.y + 1e-3f && velocity.y <= 0f;
            bool hitBelow = (flags & CollisionFlags.Below) != 0 || onFloorOfBounds;
            if (flying)
            {
                // Landing while descending ends flight.
                if (hitBelow && down && velocity.y <= 0f)
                {
                    flying = false;
                    velocity.y = 0f;
                }
                grounded = !flying && hitBelow;
            }
            else
            {
                grounded = hitBelow || (controller.isGrounded && velocity.y <= 0f);
                if (grounded && velocity.y < 0f) velocity.y = 0f;
            }
            if ((flags & CollisionFlags.Above) != 0 && velocity.y > 0f) velocity.y = 0f;

            // Turn toward the direction of travel (so moving forward faces away from the camera).
            if (desiredHorizontal.sqrMagnitude > 0.01f)
            {
                float targetYaw = AvatarMotion.YawOf(desiredHorizontal);
                float k = 1f - Mathf.Exp(-TurnSharpness * dt);
                yaw = PoseInterpolation.LerpYaw(yaw, targetYaw, k);
                transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            }

            float? poolAtEnd = flying ? null : AvatarWater.SurfaceAt(end);
            if (poolAtEnd.HasValue)
            {
                // Held by the water: as if standing on it, so it moves, turns and is drawn as on the ground.
                grounded = true;
                if (end.y >= poolAtEnd.Value - 1e-3f) velocity.y = 0f;
            }
            swimming = !flying && (poolAtEnd.HasValue || (grounded && AvatarWater.IsSea(end)));
            var actual = (end - start) / dt;
            CurrentPose = MakePose(actual, run);
            Visual.UpdatePose(CurrentPose, dt);
            RaisePoseChanged(force: false);
        }

        /// <summary><paramref name="l"/> with the walking and running speeds cut to the swimming speeds.</summary>
        private static MoveLimits SwimLimits(MoveLimits l)
        {
            l.WalkSpeed = Mathf.Min(l.WalkSpeed, AvatarWater.SwimSpeed);
            l.RunSpeed = Mathf.Min(l.RunSpeed, AvatarWater.SwimRunSpeed);
            return l;
        }

        private float CurrentViewYaw()
        {
            if (ViewYaw != null) return ViewYaw();
            var cam = Camera.main;
            return cam != null ? cam.transform.eulerAngles.y : yaw;
        }

        private AvatarPose MakePose(Vector3 actualVelocity, bool running)
        {
            // Report the real velocity. Standing on the ground has no vertical speed.
            var v = velocity;
            if (grounded && !flying) v.y = 0f;
            // When blocked (walking into a wall) report the horizontal movement that actually happened.
            var actualHorizontal = new Vector2(actualVelocity.x, actualVelocity.z);
            if (actualHorizontal.sqrMagnitude < new Vector2(v.x, v.z).sqrMagnitude)
                v = new Vector3(actualHorizontal.x, v.y, actualHorizontal.y);
            float horizontalSpeed = new Vector2(v.x, v.z).magnitude;
            return new AvatarPose
            {
                Position = transform.position,
                Yaw = yaw,
                Velocity = v,
                Mode = AvatarMotion.ClassifyMode(horizontalSpeed, flying, running, limits),
                Animation = AvatarMotion.AnimationFor(flying, grounded, horizontalSpeed, limits, swimming),
            };
        }

        private void RaisePoseChanged(bool force)
        {
            var p = CurrentPose;
            if (!force && hasRaised &&
                (p.Position - lastRaised.Position).sqrMagnitude < 1e-6f &&
                Mathf.Abs(Mathf.DeltaAngle(p.Yaw, lastRaised.Yaw)) < 0.1f &&
                (p.Velocity - lastRaised.Velocity).sqrMagnitude < 1e-4f &&
                p.Mode == lastRaised.Mode &&
                p.Animation == lastRaised.Animation &&
                p.SeatedOn == lastRaised.SeatedOn)
                return;
            hasRaised = true;
            lastRaised = p;
            PoseChanged?.Invoke(p);
        }
    }
}
