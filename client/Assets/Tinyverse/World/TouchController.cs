using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Touching scripted objects outside build mode. Each frame it casts a ray from the camera through the
    /// pointer; when the nearest thing hit is a <see cref="PrimData.Touchable"/> prim within
    /// <see cref="TouchDistance"/> of <see cref="ReferencePosition"/>, that prim gets the hover outline and the
    /// cursor becomes a hand, and a left click raises <see cref="Touched"/> with its id. Never talks to the
    /// network: the glue sends the touch. Disable the component (build mode) to switch it all off; the
    /// highlight and cursor are restored at once.
    /// </summary>
    public sealed class TouchController : MonoBehaviour
    {
        /// <summary>The server's default touch radius, metres.</summary>
        public const float DefaultTouchDistance = 10f;

        /// <summary>How far the pointer ray looks for objects, metres.</summary>
        public const float MaxRayDistance = 1000f;

        static readonly RaycastHit[] hitBuffer = new RaycastHit[64];
        static readonly IComparer<RaycastHit> byDistance = Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance));

        ObjectRegistry registry;
        ITouchInput input;
        bool ownsInput;
        ulong? hovered;
        bool handShown;
        bool ignoreNextClick;

        // ------------------------------------------------------------------ events

        /// <summary>A left click on the highlighted touchable prim: its id. Raised once per click.</summary>
        public event Action<ulong> Touched;

        /// <summary>The highlighted prim changed; null when none is.</summary>
        public event Action<ulong?> HoverChanged;

        // ------------------------------------------------------------------ state set by the glue

        /// <summary>Camera the pointer ray starts from. Null means <see cref="Camera.main"/>.</summary>
        public Camera Camera { get; set; }

        /// <summary>
        /// The position touch distance is measured from: the local avatar's. Null measures from the camera.
        /// </summary>
        public Func<Vector3> ReferencePosition { get; set; }

        /// <summary>Most distance (see <see cref="DistanceTo"/>) at which a prim can be touched, metres.</summary>
        public float TouchDistance { get; set; } = DefaultTouchDistance;

        /// <summary>True while the pointer is over UI (or otherwise must not touch the world). Null means never.</summary>
        public Func<bool> IsPointerBlocked { get; set; }

        /// <summary>
        /// Which non-prim colliders stop the ray (the ground, walls of other things). Default: any non-trigger
        /// collider that is not a CharacterController or CapsuleCollider (avatars, which the ray passes).
        /// Prims always stop it.
        /// </summary>
        public Func<Collider, bool> IsBlocker { get; set; }

        /// <summary>
        /// Shows (true) or restores (false) the cursor. Default: <see cref="HandCursor.Texture"/> through
        /// <see cref="Cursor.SetCursor(Texture2D, Vector2, CursorMode)"/>, and the system cursor back.
        /// </summary>
        public Action<bool> ApplyCursor { get; set; } = DefaultApplyCursor;

        /// <summary>
        /// Overrides the pointer ray (screen pixels in, world ray out; null for no ray). Null uses
        /// <see cref="Camera"/>.
        /// </summary>
        public Func<Vector2, Ray?> PointerRay { get; set; }

        /// <summary>The input polled each frame. Setting it does not dispose the previous one.</summary>
        public ITouchInput Input
        {
            get => input;
            set
            {
                if (ownsInput && input is IDisposable d) d.Dispose();
                input = value;
                ownsInput = false;
            }
        }

        public ObjectRegistry Registry => registry;

        /// <summary>The highlighted prim under the pointer, if any.</summary>
        public ulong? Hovered => hovered;

        /// <summary>True while this component shows the hand cursor.</summary>
        public bool ShowsHandCursor => handShown;

        // ------------------------------------------------------------------ creation

        /// <summary>Adds a touch controller on a new GameObject, reading the mouse through the Input System.</summary>
        public static TouchController Create(ObjectRegistry registry, Camera camera) => Create(registry, camera, null);

        /// <summary>Adds a touch controller; a null <paramref name="input"/> reads the mouse through the Input System.</summary>
        public static TouchController Create(ObjectRegistry registry, Camera camera, ITouchInput input)
        {
            var go = new GameObject("TouchController");
            var c = go.AddComponent<TouchController>();
            c.registry = registry ?? throw new ArgumentNullException(nameof(registry));
            c.Camera = camera;
            if (input != null)
            {
                c.input = input;
            }
            else
            {
                c.input = new InputSystemTouchInput();
                c.ownsInput = true;
            }
            registry.Changed += c.OnChanged;
            registry.Removed += c.OnRemoved;
            return c;
        }

        /// <summary>
        /// Distance from <paramref name="from"/> to a prim as the server measures it for a touch: to the prim's
        /// centre, less half its largest scale component, never below zero.
        /// </summary>
        public static float DistanceTo(Vector3 from, in PrimData prim)
        {
            float half = 0.5f * Mathf.Max(prim.Scale.x, Mathf.Max(prim.Scale.y, prim.Scale.z));
            return Mathf.Max(0f, Vector3.Distance(from, prim.Position) - half);
        }

        /// <summary>Whether a prim is touchable and within <see cref="TouchDistance"/> of the reference position.</summary>
        public bool CanTouch(in PrimData prim)
        {
            if (!prim.Touchable) return false;
            Vector3 from;
            if (ReferencePosition != null) from = ReferencePosition();
            else
            {
                var cam = ViewCamera;
                if (cam == null) return false;
                from = cam.transform.position;
            }
            return DistanceTo(from, prim) <= TouchDistance;
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            if (input != null) Step(input.Poll());
        }

        /// <summary>
        /// Processes one frame of input: updates the highlight and cursor, and raises <see cref="Touched"/> on a
        /// click. Update calls it; tests may call it directly. Does nothing while the component is disabled.
        /// </summary>
        public void Step(TouchInputFrame f)
        {
            if (!enabled || registry == null) return;
            ulong? target = null;
            if (f.HasPointer && !(IsPointerBlocked?.Invoke() ?? false) && TryRay(f.Pointer, out var ray))
                target = Pick(ray);
            SetHover(target);
            // The click that switched build mode off (or one queued meanwhile) does not also touch.
            bool click = f.PrimaryPressed && !ignoreNextClick;
            ignoreNextClick = false;
            if (target.HasValue && click) Touched?.Invoke(target.Value);
        }

        /// <summary>
        /// The touchable prim the ray would touch, or null: the nearest prim or blocking collider along the ray
        /// decides, so a nearer non-touchable prim hides a touchable one behind it.
        /// </summary>
        public ulong? Pick(Ray ray)
        {
            Physics.SyncTransforms();
            int n = Physics.RaycastNonAlloc(ray, hitBuffer, MaxRayDistance, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hitBuffer, 0, n, byDistance);
            for (int i = 0; i < n; i++)
            {
                var c = hitBuffer[i].collider;
                if (registry.TryGetId(c, out var id))
                    return registry.TryGet(id, out var d) && CanTouch(d) ? id : (ulong?)null;
                if (IsBlockingCollider(c)) return null;
            }
            return null;
        }

        /// <summary>Removes the highlight and restores the cursor (also done when disabled or destroyed).</summary>
        public void ClearHover() => SetHover(null);

        Camera ViewCamera => Camera != null ? Camera : Camera.main;

        bool TryRay(Vector2 p, out Ray ray)
        {
            if (PointerRay != null)
            {
                var r = PointerRay(p);
                ray = r ?? default;
                return r.HasValue;
            }
            ray = default;
            var cam = ViewCamera;
            if (cam == null) return false;
            var rect = cam.pixelRect;
            if (rect.width < 1f || rect.height < 1f) return false;
            ray = cam.ScreenPointToRay(p);
            var d = ray.direction;
            return !(float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z)) && d.sqrMagnitude > 0.5f;
        }

        bool IsBlockingCollider(Collider c)
        {
            if (IsBlocker != null) return IsBlocker(c);
            return !c.isTrigger && !(c is CharacterController) && !(c is CapsuleCollider);
        }

        void SetHover(ulong? id)
        {
            if (hovered == id) return;
            if (hovered.HasValue && registry != null) registry.SetHovered(hovered.Value, false);
            hovered = id;
            if (id.HasValue) registry.SetHovered(id.Value, true);
            SetHand(id.HasValue);
            HoverChanged?.Invoke(id);
        }

        void SetHand(bool show)
        {
            if (handShown == show) return;
            handShown = show;
            ApplyCursor?.Invoke(show);
        }

        static void DefaultApplyCursor(bool hand)
        {
            if (hand)
                Cursor.SetCursor(HandCursor.Texture, HandCursor.Hotspot, CursorMode.Auto);
            else
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        }

        void OnChanged(PrimData d)
        {
            if (hovered == d.Id && !CanTouch(d)) ClearHover();
        }

        void OnRemoved(ulong id)
        {
            if (hovered != id) return;
            hovered = null; // the prim and its outline are gone already
            SetHand(false);
            HoverChanged?.Invoke(null);
        }

        void OnDisable()
        {
            ClearHover();
            ignoreNextClick = true;
        }

        void OnDestroy()
        {
            ClearHover();
            if (registry != null)
            {
                registry.Changed -= OnChanged;
                registry.Removed -= OnRemoved;
            }
            if (ownsInput && input is IDisposable d) d.Dispose();
            input = null;
        }
    }
}
