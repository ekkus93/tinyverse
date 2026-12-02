using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Clicking objects outside build mode: touching scripted objects and sitting on seats. Each frame it casts a
    /// ray from the camera through the pointer; when the nearest thing hit is a <see cref="PrimData.Touchable"/>
    /// or <see cref="PrimData.Seat"/> prim within <see cref="TouchDistance"/> of <see cref="ReferencePosition"/>,
    /// that prim gets the hover outline and the cursor becomes a hand. A left click raises <see cref="SitRequested"/>
    /// for a seat (also when it is touchable too) and <see cref="Touched"/> otherwise. The seat the own avatar sits
    /// on (<see cref="CurrentSeat"/>) is not offered, unless it is touchable, when a click touches it. Never talks to
    /// the network: the glue sends the touch or sit. Disable the component (build mode) to switch it all off; the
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
        ulong? hoveredWorn;
        bool handShown;
        bool ignoreNextClick;

        // ------------------------------------------------------------------ events

        /// <summary>A left click on the highlighted touchable prim (not a seat): its id. Raised once per click.</summary>
        public event Action<ulong> Touched;

        /// <summary>A left click on the highlighted seat (touchable or not): its id. Raised once per click.</summary>
        public event Action<ulong> SitRequested;

        /// <summary>
        /// A left click on a worn item (see <see cref="WornResolver"/>): the item's id, and the member clicked (SPEC
        /// 19.6.1). Raised once per click.
        /// </summary>
        public event Action<ulong, uint> WornTouched;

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

        /// <summary>
        /// The seat the own avatar sits on, 0 when standing. That seat gets no highlight and a click on it does
        /// nothing (it touches if the seat is touchable too). Null means never seated.
        /// </summary>
        public Func<ulong> CurrentSeat { get; set; }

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

        /// <summary>
        /// Says whether a collider belongs to a touchable worn item: its item id and the position of the wearer, which
        /// is what the server measures a touch from. Null means no worn items can be picked.
        /// </summary>
        public delegate bool WornResolverFunc(Collider collider, out ulong itemId, out Vector3 wearerPosition, out uint member);

        /// <summary>See <see cref="WornResolverFunc"/>.</summary>
        public WornResolverFunc WornResolver { get; set; }

        /// <summary>The member of the worn item the last pick found (see <see cref="WornTouched"/>).</summary>
        uint wornMember;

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

        /// <summary>The worn item under the pointer (hand cursor, no outline), if any.</summary>
        public ulong? HoveredWorn => hoveredWorn;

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
        public bool CanTouch(in PrimData prim) => prim.Touchable && InReach(prim);

        /// <summary>
        /// Whether a prim is a seat the own avatar could sit on from here: a seat within <see cref="TouchDistance"/>,
        /// not the one it sits on now. Whether someone else sits there is the server's to say.
        /// </summary>
        public bool CanSit(in PrimData prim) => prim.Seat && prim.Id != SeatNow && InReach(prim);

        /// <summary>Whether a click on the prim does something: <see cref="CanSit"/> or <see cref="CanTouch"/>.</summary>
        public bool CanClick(in PrimData prim) => CanSit(prim) || CanTouch(prim);

        /// <summary>
        /// Whether a worn item can be touched from <paramref name="from"/>: the wearer is within
        /// <paramref name="distance"/> (the server measures to the wearer, not to the item).
        /// </summary>
        public static bool WornInReach(Vector3 from, Vector3 wearer, float distance) => Vector3.Distance(from, wearer) <= distance;

        ulong SeatNow => CurrentSeat != null ? CurrentSeat() : 0;

        bool InReach(in PrimData prim) => TryFrom(out var from) && DistanceTo(from, prim) <= TouchDistance;

        bool WornReach(Vector3 wearer) => TryFrom(out var from) && WornInReach(from, wearer, TouchDistance);

        bool TryFrom(out Vector3 from)
        {
            if (ReferencePosition != null)
            {
                from = ReferencePosition();
                return true;
            }
            var cam = ViewCamera;
            from = cam != null ? cam.transform.position : default;
            return cam != null;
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
            ulong? worn = null;
            bool free = f.HasPointer && !(IsPointerBlocked?.Invoke() ?? false);
            if (free && TryRay(f.Pointer, out var ray))
                target = PickCore(ray, out worn);
            // Floating text: the label under the pointer and the one in front of the viewer are drawn first.
            var text = registry.TextSettings;
            text.Pointer = free ? f.Pointer : (Vector2?)null;
            text.FocusPosition = ReferencePosition != null ? ReferencePosition() : (Vector3?)null;
            hoveredWorn = worn;
            SetHover(target);
            SetHand(target.HasValue || worn.HasValue);
            // The click that switched build mode off (or one queued meanwhile) does not also touch.
            bool click = f.PrimaryPressed && !ignoreNextClick;
            ignoreNextClick = false;
            if (!click) return;
            if (worn.HasValue)
            {
                WornTouched?.Invoke(worn.Value, wornMember);
                return;
            }
            if (!target.HasValue) return;
            if (registry.TryGet(target.Value, out var d) && CanSit(d)) SitRequested?.Invoke(target.Value);
            else Touched?.Invoke(target.Value);
        }

        /// <summary>
        /// The touchable prim or seat the ray would click, or null: the nearest prim or blocking collider along the
        /// ray decides, so a nearer plain prim hides a touchable one behind it.
        /// </summary>
        public ulong? Pick(Ray ray) => PickCore(ray, out _);

        /// <summary>The touchable worn item the ray would click (an object nearer than it hides it), or null.</summary>
        public ulong? PickWorn(Ray ray)
        {
            PickCore(ray, out var worn);
            return worn;
        }

        ulong? PickCore(Ray ray, out ulong? worn)
        {
            worn = null;
            Physics.SyncTransforms();
            int n = Physics.RaycastNonAlloc(ray, hitBuffer, MaxRayDistance, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hitBuffer, 0, n, byDistance);
            for (int i = 0; i < n; i++)
            {
                var c = hitBuffer[i].collider;
                if (registry.TryGetId(c, out var id))
                    return registry.TryGet(id, out var d) && CanClick(d) ? id : (ulong?)null;
                if (WornResolver != null && WornResolver(c, out var itemId, out var wearer, out var member))
                {
                    if (WornReach(wearer))
                    {
                        worn = itemId;
                        wornMember = member;
                    }
                    return null;
                }
                if (IsBlockingCollider(c)) return null;
            }
            return null;
        }

        /// <summary>Removes the highlight and restores the cursor (also done when disabled or destroyed).</summary>
        public void ClearHover()
        {
            hoveredWorn = null;
            SetHover(null);
            SetHand(false);
        }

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
            SetHand(id.HasValue || hoveredWorn.HasValue);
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
            if (hovered == d.Id && !CanClick(d)) ClearHover();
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
            if (registry != null)
            {
                registry.TextSettings.Pointer = null;
                registry.TextSettings.FocusPosition = null;
            }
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
