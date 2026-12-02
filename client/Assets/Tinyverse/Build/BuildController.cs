using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// The in-world build tools: placement preview, selection, move/rotate/scale gizmos, duplicate, delete and
    /// undo. Reads <see cref="ObjectRegistry"/>, never talks to the network: every change is raised as an intent
    /// event for the glue to send, and the server's answer comes back through the registry and the Notify methods.
    /// <para>Keys (build mode on, no text field focused): 1 Place, 2 Select, 3 Move, 4 Rotate, 5 Scale; G toggles
    /// snapping; Delete or Backspace deletes; Ctrl+D duplicates; Ctrl+Z undoes; Ctrl+Y or Ctrl+Shift+Z redoes;
    /// Escape cancels a drag, else deselects. Left mouse button clicks and drags.</para>
    /// </summary>
    public sealed class BuildController : MonoBehaviour
    {
        /// <summary>Most <see cref="UpdateRequested"/> per second while dragging (plus one at the end).</summary>
        public const float UpdateRate = 10f;

        /// <summary>How long after a drag the prim stays under local control waiting for the server's echo.</summary>
        public const float ReleaseTimeout = 0.75f;

        /// <summary>
        /// How long an edit is shown as made (see <see cref="TryGetShownData"/>) while the server's echo has not arrived.
        /// The echo normally comes after one round trip; past this the server's state is shown again.
        /// </summary>
        public const float OptimisticTimeout = 3f;

        /// <summary>Distance in front of the camera the preview floats at when no surface is under the pointer.</summary>
        public const float FloatDistance = 5f;

        /// <summary>Gizmo height as a fraction of the screen height.</summary>
        public const float GizmoScreenFraction = 0.14f;

        /// <summary>Uniform-scale handle: pointer pixels for a factor of e.</summary>
        public const float UniformScalePixels = 200f;

        public const int MaxNameLength = 64;

        /// <summary>The floating-text limit the server announces by default (characters).</summary>
        public const int DefaultMaxTextLength = 100;

        /// <summary>Longest floating text an edit may set; the glue sets it from the server's limits.</summary>
        public int MaxTextLength { get; set; } = DefaultMaxTextLength;

        // ------------------------------------------------------------------ events

        /// <summary>Create a prim (Id = 0). Answer with <see cref="NotifyCreated"/> or <see cref="NotifyCreateFailed"/>.</summary>
        public event Action<PrimData, int> CreateRequested;
        /// <summary>Change a prim to this state (throttled to <see cref="UpdateRate"/> while dragging).</summary>
        public event Action<ulong, PrimData> UpdateRequested;
        /// <summary>
        /// Delete a prim. Raised once per group or loose object: the server deletes the whole group of any member
        /// it is given, so a group is asked for by one of its members only.
        /// </summary>
        public event Action<ulong> DeleteRequested;
        /// <summary>Take this prim, with its whole group, into the inventory (M12.B). The server removes the members.</summary>
        public event Action<ulong> TakeRequested;
        /// <summary>Link these (two or more) prims into one group.</summary>
        public event Action<IReadOnlyList<ulong>> LinkRequested;
        /// <summary>Dissolve the group this prim is in.</summary>
        public event Action<ulong> UnlinkRequested;
        /// <summary>Copy this prim, or its whole group, moved by the offset. The copies arrive from the server.</summary>
        public event Action<ulong, Vector3, int> DuplicateRequested;
        /// <summary>
        /// The selection changed (also when a group's membership did); null when nothing is selected. The argument is
        /// the primary prim: the last one picked.
        /// </summary>
        public event Action<PrimData?> SelectionChanged;
        /// <summary>The selected prim's values changed (live while dragging, or from the server).</summary>
        public event Action<PrimData> SelectedDataChanged;
        public event Action<BuildTool> ToolChanged;
        /// <summary>Snapping was toggled (by the G key or the property).</summary>
        public event Action<bool> SnapChanged;
        public event Action<bool, bool> UndoStateChanged;
        /// <summary>A local check refused an action; the message is for the user.</summary>
        public event Action<string> Refused;

        /// <summary>
        /// An undo or redo recreated a scripted prim: (new id, script source) to set on it. Only the source can come
        /// back; the script's stored data (<c>store.get/set</c>) was deleted with the object.
        /// </summary>
        public event Action<ulong, string> ScriptRestoreRequested
        {
            add => history.ScriptRestoreRequested += value;
            remove => history.ScriptRestoreRequested -= value;
        }

        /// <summary>
        /// The script source of a prim by id as the glue last fetched it (null: none or unknown), for undoing the
        /// deletion of a scripted prim. The glue fetches the source before it sends a delete of a scripted prim.
        /// </summary>
        public Func<ulong, string> ScriptSource
        {
            get => history.ScriptOf;
            set => history.ScriptOf = value;
        }

        // ------------------------------------------------------------------ state set by the glue

        /// <summary>Whether this user's role may create prims.</summary>
        public bool CanBuild { get; set; } = true;
        /// <summary>Whether this user may edit a prim. Null means yes. False keeps it selectable but read-only.</summary>
        public Func<PrimData, bool> CanEdit { get; set; }
        /// <summary>Whether the user may take this prim into the inventory (its creator, or a world owner); null allows all.</summary>
        public Func<PrimData, bool> CanTake { get; set; }
        /// <summary>Whether the inventory has room for another item; null means yes.</summary>
        public Func<bool> InventoryHasRoom { get; set; }

        /// <summary>
        /// The link group of a prim (0: not linked). Prims with the same non-zero value are one group: picking one
        /// selects them all. Null means no prim is linked.
        /// </summary>
        public Func<PrimData, ulong> LinkGroupOf { get; set; }
        public Func<bool> IsPointerOverUI { get; set; }
        public Func<bool> IsTextInputFocused { get; set; }
        public Func<Vector3> AvatarPosition { get; set; }
        public Func<Vector3> AvatarForward { get; set; }

        /// <summary>
        /// Which non-prim colliders placement and selection rays may land on (the ground). Default: any non-trigger
        /// collider that is not a CharacterController or CapsuleCollider (avatars). Set it to e.g.
        /// <c>c => c.gameObject == environment.Ground</c> to be exact. Prims are always surfaces.
        /// </summary>
        public Func<Collider, bool> IsPlacementSurface { get; set; }

        public PrimShape CurrentShape { get; set; } = PrimShape.Box;
        /// <summary>Passed into <see cref="PrimData.Color"/> unchanged.</summary>
        public Color CurrentColor { get; set; } = Color.white;
        public PrimMaterial CurrentMaterial { get; set; } = PrimMaterial.Matte;
        /// <summary>Size of newly placed prims (clamped to the scale limits).</summary>
        public Vector3 PlaceScale { get; set; } = Vector3.one;
        /// <summary>Rotation of newly placed prims.</summary>
        public Quaternion PlaceRotation { get; set; } = Quaternion.identity;
        /// <summary>Tilt placed prims so their +Y follows the surface normal (default off: upright).</summary>
        public bool AlignToSurface { get; set; }

        public float MoveSnap { get; set; } = 0.5f;
        public float RotateSnap { get; set; } = 15f;
        public float ScaleSnap { get; set; } = 0.25f;

        public bool SnapEnabled
        {
            get => snap;
            set
            {
                if (snap == value) return;
                snap = value;
                SnapChanged?.Invoke(value);
            }
        }

        /// <summary>Build mode. Off cancels any drag, deselects, hides gizmo and preview and ignores input.</summary>
        public bool Enabled
        {
            get => enabledFlag;
            set
            {
                if (enabledFlag == value) return;
                if (!value)
                {
                    CancelDrag();
                    Select(null);
                    HideVisuals();
                }
                enabledFlag = value;
            }
        }

        public BuildTool Tool
        {
            get => tool;
            set
            {
                if (tool == value) return;
                CancelDrag();
                tool = value;
                ToolChanged?.Invoke(value);
            }
        }

        /// <summary>The input seam. Defaults to mouse and keyboard; tests assign a <see cref="ScriptedBuildInput"/>.</summary>
        public IBuildInput Input
        {
            get => input;
            set
            {
                if (ownsInput && input is IDisposable d && !ReferenceEquals(value, input)) d.Dispose();
                ownsInput = false;
                input = value;
            }
        }

        public Camera Camera { get; set; }
        public ObjectRegistry Registry => registry;
        public BuildLimits Limits => limits;

        // ------------------------------------------------------------------ read-only state

        /// <summary>The primary selected prim: the last one picked (what the inspector and the gizmo show).</summary>
        public ulong? SelectedId => selected;
        /// <summary>Every selected prim: the picked ones and all members of their groups.</summary>
        public IReadOnlyList<ulong> SelectedIds => members;
        /// <summary>The prims clicked, in order (a group counts by the member that was clicked).</summary>
        public IReadOnlyList<ulong> PickedIds => picks;
        /// <summary>The selection is exactly one linked group.</summary>
        public bool SelectionIsGroup => BuildGroups.IsSingleGroup(members, GroupOfId);
        /// <summary>Two or more prims are selected that are not yet one group, and the user may edit all of them.</summary>
        public bool CanLinkSelection => members.Count >= 2 && !SelectionIsGroup && AllMembersEditable();

        /// <summary>The prims that are selected with this one: its group, or just itself.</summary>
        public List<ulong> MembersOf(ulong id) => BuildGroups.MembersOf(registry.All, GroupOf, id);
        /// <summary>True if something is selected and the user may edit it.</summary>
        public bool SelectionEditable => selected.HasValue && registry.TryGet(selected.Value, out var d) && Editable(d);
        public bool IsDragging => dragging;

        /// <summary>
        /// The state to show for a prim: the latest edit this user requested while the server has not yet echoed it
        /// (so a ticked checkbox stays ticked), else the registry's. False if the prim is unknown.
        /// </summary>
        public bool TryGetShownData(ulong id, out PrimData data)
        {
            if (!registry.TryGet(id, out data)) return false;
            if (optimistic.TryGetValue(id, out var o) && now < o.Deadline)
            {
                var stored = data;
                data = o.Data;
                // The server's own flags are never guessed.
                data.OwnerId = stored.OwnerId;
                data.Scripted = stored.Scripted;
                data.Touchable = stored.Touchable;
            }
            return true;
        }

        /// <summary>The shown state of the selected prim (see <see cref="TryGetShownData"/>), or null.</summary>
        public PrimData? SelectedData => selected.HasValue && TryGetShownData(selected.Value, out var d) ? d : (PrimData?)null;

        /// <summary>True while an edit of this prim waits for the server's echo.</summary>
        public bool HasUnconfirmedEdit(ulong id) => optimistic.TryGetValue(id, out var o) && now < o.Deadline;
        public BuildHandle ActiveHandle => dragging ? dragHandle : BuildHandle.None;
        public BuildHandle HoveredHandle => hovered;
        public bool CanUndo => history.CanUndo;
        public bool CanRedo => history.CanRedo;
        public UndoHistory History => history;
        public bool GizmoVisible => gizmo != null && gizmo.Visible;
        public bool PreviewVisible => preview != null && preview.activeSelf;
        /// <summary>What a click would place now (valid while <see cref="PreviewVisible"/>).</summary>
        public PrimData PreviewData => previewData;
        /// <summary>True when the previewed placement is allowed (in bounds and <see cref="CanBuild"/>).</summary>
        public bool PreviewValid => previewValid;

        /// <summary>
        /// True while build mode is on and Ctrl is held: the build keys own Ctrl+D/Z/Y. The glue can mask the
        /// avatar's Ctrl (descend) and D (strafe) while this is true.
        /// </summary>
        public bool IsChordModifierHeld => enabledFlag && ctrlHeld;

        // ------------------------------------------------------------------ fields

        ObjectRegistry registry;
        IBuildInput input;
        bool ownsInput;
        bool enabledFlag;
        bool snap = true;
        BuildTool tool = BuildTool.Select;
        BuildLimits limits = BuildLimits.Default;
        ulong? selected;
        // The clicked prims, and the prims they select (picks plus group members); selected is the last pick.
        readonly List<ulong> picks = new List<ulong>();
        readonly List<ulong> members = new List<ulong>();
        readonly Dictionary<ulong, ulong> seenGroup = new Dictionary<ulong, ulong>();
        readonly HashSet<ulong> selectedGroups = new HashSet<ulong>();
        // Delete requests in flight: the request's id -> every prim it takes with it.
        readonly Dictionary<ulong, List<ulong>> pendingDeletes = new Dictionary<ulong, List<ulong>>();
        ulong? pendingSelect;
        bool ctrlHeld;
        BuildHandle hovered;

        TransformGizmo gizmo;
        GameObject preview;
        MeshFilter previewFilter;
        MeshRenderer previewRenderer;
        PrimData previewData;
        bool previewValid;
        MaterialPropertyBlock block;

        readonly UndoHistory history = new UndoHistory();
        Target target;
        int nextToken = 1;
        readonly Dictionary<int, PrimData> createTokens = new Dictionary<int, PrimData>();
        readonly Dictionary<ulong, PrimData> lastRequested = new Dictionary<ulong, PrimData>();

        struct PendingRelease
        {
            public ulong Id;
            public PrimData Target;
            public float Deadline;
        }

        readonly List<PendingRelease> pendingReleases = new List<PendingRelease>();
        float now;

        /// <summary>Edits requested and not yet echoed by the server: what the inspector shows meanwhile.</summary>
        struct Optimistic
        {
            public PrimData Data;
            public float Deadline;
        }

        readonly Dictionary<ulong, Optimistic> optimistic = new Dictionary<ulong, Optimistic>();

        // Drag state.
        bool dragging;
        BuildHandle dragHandle;
        ulong dragId;
        PrimData dragStart, dragLive, lastSent;
        // The other selected prims while a group is dragged: where each began and where each is now.
        readonly List<PrimData> dragMemberStart = new List<PrimData>();
        readonly List<PrimData> dragMemberLive = new List<PrimData>();
        float lastSendTime;
        bool sentAny;
        Vector3 dragAxis;
        float dragS0;
        Vector3 dragHit0;
        Vector3 ringPrev;
        float ringAngle;
        bool ringTangentMode;
        Vector2 dragPointer0, tangentScreen;
        float tangentPixelRadius;

        static readonly RaycastHit[] hitBuffer = new RaycastHit[256];
        static readonly IComparer<RaycastHit> byDistance = Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance));

        // ------------------------------------------------------------------ creation

        /// <summary>Creates the controller on its own GameObject, reading mouse and keyboard.</summary>
        public static BuildController Create(ObjectRegistry registry, Camera camera) => Create(registry, camera, null);

        /// <summary>Creates the controller with a given input seam (null: mouse and keyboard).</summary>
        public static BuildController Create(ObjectRegistry registry, Camera camera, IBuildInput input)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            var go = new GameObject("BuildController");
            var c = go.AddComponent<BuildController>();
            c.Init(registry, camera, input);
            return c;
        }

        void Init(ObjectRegistry reg, Camera cam, IBuildInput inp)
        {
            registry = reg;
            Camera = cam;
            target = new Target(this);
            block = new MaterialPropertyBlock();
            if (inp != null)
            {
                input = inp;
                ownsInput = false;
            }
            else
            {
                input = new InputSystemBuildInput();
                ownsInput = true;
            }
            registry.Added += OnAdded;
            registry.Changed += OnChanged;
            registry.Removed += OnRemoved;
            history.Changed += () => UndoStateChanged?.Invoke(history.CanUndo, history.CanRedo);

            gizmo = new TransformGizmo(transform);
            preview = new GameObject("BuildPreview");
            preview.transform.SetParent(transform, false);
            previewFilter = preview.AddComponent<MeshFilter>();
            previewRenderer = preview.AddComponent<MeshRenderer>();
            previewRenderer.sharedMaterial = BuildAssets.PreviewMaterial;
            previewRenderer.shadowCastingMode = ShadowCastingMode.Off;
            previewRenderer.receiveShadows = false;
            previewRenderer.lightProbeUsage = LightProbeUsage.Off;
            previewRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            preview.SetActive(false);
        }

        void OnDestroy()
        {
            if (registry != null)
            {
                registry.Added -= OnAdded;
                registry.Changed -= OnChanged;
                registry.Removed -= OnRemoved;
                if (dragging) registry.SetLocallyControlled(dragId, false);
                foreach (var m in dragMemberStart) registry.SetLocallyControlled(m.Id, false);
                foreach (var p in pendingReleases) registry.SetLocallyControlled(p.Id, false);
                foreach (var id in members) registry.SetHighlighted(id, false);
            }
            pendingReleases.Clear();
            if (ownsInput && input is IDisposable d) d.Dispose();
            input = null;
            gizmo?.Destroy();
        }

        /// <summary>Sets the world bounds (for prim centres) and the per-axis scale limits.</summary>
        public void SetLimits(Vector3 boundsMin, Vector3 boundsMax, float minScale, float maxScale)
        {
            limits = new BuildLimits
            {
                BoundsMin = Vector3.Min(boundsMin, boundsMax),
                BoundsMax = Vector3.Max(boundsMin, boundsMax),
                MinScale = Mathf.Max(ObjectRegistry.MinScale, Mathf.Min(minScale, maxScale)),
                MaxScale = Mathf.Max(minScale, maxScale),
            };
        }

        // ------------------------------------------------------------------ frame

        void Update()
        {
            if (input == null) return;
            Step(input.Poll(), Time.unscaledTime);
        }

        void LateUpdate()
        {
            // After the camera has moved: keep the gizmo at constant screen size.
            if (enabledFlag) LayoutGizmo();
        }

        /// <summary>Runs one frame of the tools with the given input at time <paramref name="time"/> (seconds).</summary>
        public void Step(BuildInputFrame f, float time)
        {
            now = time;
            ProcessPendingTimeouts();
            ctrlHeld = f.Ctrl;
            if (!enabledFlag || registry == null)
            {
                HideVisuals();
                return;
            }

            if (!(IsTextInputFocused?.Invoke() ?? false))
                HandleKeys(f);

            var cam = Camera;
            bool hasRay = f.HasPointer && cam != null && TryRay(cam, f.Pointer, out _);
            Ray ray = hasRay ? cam.ScreenPointToRay(f.Pointer) : default;

            if (dragging)
            {
                if (hasRay) UpdateDrag(ray, f);
                if (dragging && (f.PrimaryReleased || !f.PrimaryHeld)) EndDrag();
                HidePreview();
                LayoutGizmo();
                return;
            }

            bool overUI = IsPointerOverUI?.Invoke() ?? false;
            bool usable = hasRay && !overUI;

            if (tool == BuildTool.Place)
            {
                gizmo.Hide();
                hovered = BuildHandle.None;
                if (usable)
                {
                    UpdatePreview(ray);
                    if (f.PrimaryPressed) TryPlace();
                }
                else
                {
                    HidePreview();
                }
                return;
            }

            HidePreview();
            LayoutGizmo();
            hovered = BuildHandle.None;
            if (usable && gizmo.Visible)
                hovered = GizmoGeometry.Pick(gizmo.Mode, gizmoCenter, gizmoAxes, gizmoSize, ray, gizmoHideY);
            gizmo.SetHover(hovered);

            if (usable && f.PrimaryPressed)
            {
                if (hovered != BuildHandle.None)
                    BeginDrag(hovered, ray, f.Pointer);
                else
                {
                    var picked = PickPrim(ray);
                    // Shift+click adds to or removes from the picked set; Shift+click on nothing keeps it.
                    if (f.Shift) { if (picked.HasValue) TogglePick(picked.Value); }
                    else Select(picked);
                }
            }
        }

        static bool TryRay(Camera cam, Vector2 p, out Ray ray)
        {
            ray = default;
            var r = cam.pixelRect;
            if (r.width < 1f || r.height < 1f) return false;
            ray = cam.ScreenPointToRay(p);
            var d = ray.direction;
            return !(float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z)) && d.sqrMagnitude > 0.5f;
        }

        void HandleKeys(BuildInputFrame f)
        {
            var k = f.KeysPressed;
            if (k == BuildKeys.None) return;

            if ((k & BuildKeys.Escape) != 0)
            {
                if (dragging) CancelDrag();
                else Select(null);
                return;
            }
            if (dragging) return;

            if (f.Ctrl)
            {
                if ((k & BuildKeys.Z) != 0)
                {
                    if (f.Shift) Redo();
                    else Undo();
                }
                if ((k & BuildKeys.Y) != 0) Redo();
                if ((k & BuildKeys.D) != 0) DuplicateSelection();
                return;
            }

            if ((k & BuildKeys.Digit1) != 0) Tool = BuildTool.Place;
            if ((k & BuildKeys.Digit2) != 0) Tool = BuildTool.Select;
            if ((k & BuildKeys.Digit3) != 0) Tool = BuildTool.Move;
            if ((k & BuildKeys.Digit4) != 0) Tool = BuildTool.Rotate;
            if ((k & BuildKeys.Digit5) != 0) Tool = BuildTool.Scale;
            if ((k & BuildKeys.G) != 0) SnapEnabled = !SnapEnabled;
            if ((k & (BuildKeys.Delete | BuildKeys.Backspace)) != 0) DeleteSelection();
        }

        void HideVisuals()
        {
            gizmo?.Hide();
            HidePreview();
            hovered = BuildHandle.None;
        }

        void HidePreview()
        {
            if (preview != null && preview.activeSelf) preview.SetActive(false);
        }

        bool Editable(in PrimData d) => CanEdit == null || CanEdit(d);

        // ------------------------------------------------------------------ gizmo layout

        Vector3 gizmoCenter;
        Quaternion gizmoAxes = Quaternion.identity;
        float gizmoSize = 1f;
        bool gizmoHideY;

        void LayoutGizmo()
        {
            if (gizmo == null) return;
            bool show = enabledFlag && selected.HasValue && Camera != null
                        && (tool == BuildTool.Move || tool == BuildTool.Rotate || tool == BuildTool.Scale);
            GameObject go = null;
            PrimData data = default;
            if (show)
            {
                go = registry.GetGameObject(selected.Value);
                show = go != null && registry.TryGet(selected.Value, out data) && Editable(data);
            }
            if (!show)
            {
                gizmo.Hide();
                return;
            }
            var tf = go.transform;
            gizmoCenter = tf.position;
            gizmoAxes = tool == BuildTool.Scale ? tf.rotation : Quaternion.identity;
            gizmoSize = GizmoSize(gizmoCenter);
            gizmoHideY = data.Shape == PrimShape.Plane;
            gizmo.Show(tool, gizmoCenter, gizmoAxes, gizmoSize, gizmoHideY);
            gizmo.SetHover(dragging ? dragHandle : hovered);
        }

        float GizmoSize(Vector3 p)
        {
            var cam = Camera;
            var ct = cam.transform;
            return BuildMath.ScreenConstantSize(cam.orthographic, cam.fieldOfView, cam.orthographicSize, ct.position,
                ct.forward, p, GizmoScreenFraction);
        }

        // ------------------------------------------------------------------ picking

        int RaycastSorted(Ray ray)
        {
            Physics.SyncTransforms();
            int n = Physics.RaycastNonAlloc(ray, hitBuffer, BuildMath.MaxRayDistance, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hitBuffer, 0, n, byDistance);
            return n;
        }

        bool IsSurface(Collider c)
        {
            if (IsPlacementSurface != null) return IsPlacementSurface(c);
            return !c.isTrigger && !(c is CharacterController) && !(c is CapsuleCollider);
        }

        /// <summary>The prim under the ray, or null. Non-prim surfaces (the ground) block; avatars do not.</summary>
        ulong? PickPrim(Ray ray)
        {
            int n = RaycastSorted(ray);
            for (int i = 0; i < n; i++)
            {
                var c = hitBuffer[i].collider;
                if (registry.TryGetId(c, out var id)) return id;
                if (IsSurface(c)) return null;
            }
            return null;
        }

        bool SurfaceHit(Ray ray, out RaycastHit hit)
        {
            int n = RaycastSorted(ray);
            for (int i = 0; i < n; i++)
            {
                var c = hitBuffer[i].collider;
                if (registry.TryGetId(c, out _) || IsSurface(c))
                {
                    hit = hitBuffer[i];
                    return true;
                }
            }
            hit = default;
            return false;
        }

        // ------------------------------------------------------------------ placement

        PrimData NewPrim()
        {
            return new PrimData
            {
                Id = 0,
                Name = "",
                Text = "",
                Shape = CurrentShape,
                Material = CurrentMaterial,
                Rotation = BuildMath.Normalised(PlaceRotation),
                Scale = BuildMath.ClampScale(PlaceScale, limits.MinScale, limits.MaxScale),
                Color = CurrentColor,
                Solid = true,
                Locked = false,
            };
        }

        /// <summary>
        /// The first surface straight below a point (the ground, or a surface under it), for resting something
        /// there. Returns false, and the point itself, when no surface is below it.
        /// </summary>
        public bool TryGroundBelow(Vector3 point, out Vector3 ground)
        {
            if (SurfaceHit(new Ray(point + Vector3.up * 0.5f, Vector3.down), out var hit))
            {
                ground = hit.point;
                return true;
            }
            ground = point;
            return false;
        }

        /// <summary>Where a click with this ray would place the current shape.</summary>
        public PrimData ComputePlacement(Ray ray, out bool onSurface)
        {
            var d = NewPrim();
            float step = snap ? MoveSnap : 0f;
            onSurface = SurfaceHit(ray, out var hit);
            if (onSurface)
            {
                var n = hit.normal.sqrMagnitude > 1e-6f ? hit.normal.normalized : Vector3.up;
                if (AlignToSurface) d.Rotation = Quaternion.FromToRotation(Vector3.up, n) * d.Rotation;
                d.Position = BuildMath.RestingCentre(d.Shape, d.Scale, d.Rotation, hit.point, n, step);
            }
            else
            {
                d.Position = BuildMath.Snap(ray.GetPoint(FloatDistance), step);
            }
            return d;
        }

        void UpdatePreview(Ray ray)
        {
            previewData = ComputePlacement(ray, out _);
            previewValid = CanBuild && BuildMath.InBounds(previewData.Position, limits.BoundsMin, limits.BoundsMax);
            previewFilter.sharedMesh = PrimMeshes.Get(previewData.Shape);
            var tf = preview.transform;
            tf.SetPositionAndRotation(previewData.Position, previewData.Rotation);
            tf.localScale = BuildMath.VisibleScale(previewData.Shape, previewData.Scale);
            block.Clear();
            if (previewValid)
            {
                // PrimData.Color is sRGB; convert it as the registry does for its shader, so the preview matches the placed prim.
                var c = PrimMaterials.ToShaderColor(previewData.Color);
                block.SetVector(BuildAssets.ColorId, new Vector4(c.x, c.y, c.z, 0.5f));
            }
            else
            {
                block.SetColor(BuildAssets.ColorId, new Color(1f, 0.12f, 0.08f, 0.55f));
            }
            previewRenderer.SetPropertyBlock(block);
            if (!preview.activeSelf) preview.SetActive(true);
        }

        void TryPlace()
        {
            if (!CanBuild)
            {
                Refuse("You don't have permission to build here.");
                return;
            }
            if (!BuildMath.InBounds(previewData.Position, limits.BoundsMin, limits.BoundsMax))
            {
                Refuse("That is outside the world bounds.");
                return;
            }
            RequestCreate(previewData);
        }

        /// <summary>
        /// Places the current shape a little in front of the avatar, resting on whatever is below. Returns the
        /// request token, or 0 if refused.
        /// </summary>
        public int PlaceInFrontOfAvatar()
        {
            if (!CanBuild)
            {
                Refuse("You don't have permission to build here.");
                return 0;
            }
            if (AvatarPosition == null)
            {
                Refuse("No avatar position.");
                return 0;
            }
            var d = NewPrim();
            var pos = AvatarPosition();
            var fwd = AvatarForward != null ? AvatarForward() : Vector3.forward;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
            float reach = 1.5f + BuildMath.Support(d.Shape, d.Scale, d.Rotation, -fwd);
            var at = pos + fwd * reach;
            float step = snap ? MoveSnap : 0f;
            if (SurfaceHit(new Ray(at + Vector3.up * 3f, Vector3.down), out var hit) && hit.point.y <= pos.y + 2f)
                d.Position = BuildMath.RestingCentre(d.Shape, d.Scale, d.Rotation, hit.point, hit.normal, step);
            else
                d.Position = BuildMath.Snap(at + Vector3.up * BuildMath.Support(d.Shape, d.Scale, d.Rotation, Vector3.down), step);
            if (!BuildMath.InBounds(d.Position, limits.BoundsMin, limits.BoundsMax))
            {
                Refuse("That is outside the world bounds.");
                return 0;
            }
            return RequestCreate(d);
        }

        int RequestCreate(PrimData d)
        {
            d.Id = 0;
            int token = nextToken++;
            createTokens[token] = d;
            CreateRequested?.Invoke(d, token);
            return token;
        }

        void Refuse(string message) => Refused?.Invoke(message);

        // ------------------------------------------------------------------ selection

        /// <summary>Selects a prim (highlighting it), or clears the selection with null. Unknown ids clear it.</summary>
        public void Select(ulong? id)
        {
            if (id.HasValue && !registry.Contains(id.Value)) id = null;
            if (id == selected && picks.Count <= 1) return;
            if (dragging) CancelDrag();
            picks.Clear();
            if (id.HasValue) picks.Add(id.Value);
            pendingSelect = null;
            hovered = BuildHandle.None;
            RebuildSelection();
            LayoutGizmo();
            RaiseSelectionChanged();
        }

        /// <summary>Shift+click: adds the prim (and its group) to the selection, or removes it if it is selected already.</summary>
        public void TogglePick(ulong id)
        {
            if (!registry.Contains(id)) return;
            if (dragging) CancelDrag();
            BuildGroups.TogglePick(picks, id, GroupOfId);
            pendingSelect = null;
            hovered = BuildHandle.None;
            RebuildSelection();
            LayoutGizmo();
            RaiseSelectionChanged();
        }

        ulong GroupOf(PrimData d) => LinkGroupOf?.Invoke(d) ?? 0;

        ulong GroupOfId(ulong id) => registry.TryGet(id, out var d) ? GroupOf(d) : 0;

        bool AllMembersEditable()
        {
            foreach (var id in members)
                if (!registry.TryGet(id, out var d) || !Editable(d)) return false;
            return members.Count > 0;
        }

        void RaiseSelectionChanged()
        {
            PrimData? data = null;
            if (selected.HasValue && registry.TryGet(selected.Value, out var d)) data = d;
            SelectionChanged?.Invoke(data);
        }

        /// <summary>Recomputes what the picks select and moves the highlight to match.</summary>
        void RebuildSelection()
        {
            // Picks that are gone drop out; the primary prim is the last one left.
            for (int i = picks.Count - 1; i >= 0; i--)
                if (!registry.Contains(picks[i])) picks.RemoveAt(i);
            var next = BuildGroups.Expand(registry.All, GroupOf, picks);
            var keep = new HashSet<ulong>(next);
            foreach (var old in members)
                if (!keep.Contains(old) && registry.Contains(old)) registry.SetHighlighted(old, false);
            foreach (var id in next) registry.SetHighlighted(id, true);
            members.Clear();
            members.AddRange(next);
            seenGroup.Clear();
            selectedGroups.Clear();
            foreach (var id in members)
            {
                ulong g = GroupOfId(id);
                seenGroup[id] = g;
                if (g != 0) selectedGroups.Add(g);
            }
            selected = picks.Count > 0 ? picks[picks.Count - 1] : (ulong?)null;
        }

        void OnAdded(PrimData d)
        {
            if (pendingSelect == d.Id) Select(d.Id);
            // A new member of a selected group joins the selection.
            else if (GroupOf(d) != 0 && selectedGroups.Contains(GroupOf(d)))
            {
                RebuildSelection();
                RaiseSelectionChanged();
            }
        }

        void OnChanged(PrimData d)
        {
            if (lastRequested.TryGetValue(d.Id, out var lr) && BuildMath.SameState(lr, d))
                lastRequested.Remove(d.Id);
            // The echo of the latest edit: the registry shows it now. An echo of an older edit (two quick ticks)
            // leaves the newer one shown.
            if (optimistic.TryGetValue(d.Id, out var o) && BuildMath.SameState(o.Data, d))
                optimistic.Remove(d.Id);

            for (int i = pendingReleases.Count - 1; i >= 0; i--)
            {
                var p = pendingReleases[i];
                if (p.Id != d.Id || !BuildMath.SameTransform(p.Target, d)) continue;
                pendingReleases.RemoveAt(i);
                registry.SetLocallyControlled(d.Id, false);
            }

            // The server linked or unlinked something that touches the selection: select what its group is now.
            if (!dragging && members.Count > 0)
            {
                ulong g = GroupOf(d);
                bool known = seenGroup.TryGetValue(d.Id, out var before);
                if ((known && before != g) || (!known && g != 0 && selectedGroups.Contains(g)))
                {
                    RebuildSelection();
                    LayoutGizmo();
                    RaiseSelectionChanged();
                }
            }

            if (selected == d.Id && !(dragging && dragId == d.Id) && TryGetShownData(d.Id, out var shown))
                SelectedDataChanged?.Invoke(shown);
        }

        void OnRemoved(ulong id)
        {
            if (dragging && dragId == id) EndDragState();
            else RemoveDragMember(id);
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
                if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
            lastRequested.Remove(id);
            optimistic.Remove(id);
            pendingDeletes.Remove(id);
            if (pendingSelect == id) pendingSelect = null;
            if (members.Contains(id) || picks.Contains(id))
            {
                picks.Remove(id);
                RebuildSelection();
                hovered = BuildHandle.None;
                if (!selected.HasValue) gizmo?.Hide();
                RaiseSelectionChanged();
            }
        }

        /// <summary>The primary dragged prim is gone: the drag ends, and the others stop being held.</summary>
        void EndDragState()
        {
            dragging = false;
            foreach (var m in dragMemberStart) registry.SetLocallyControlled(m.Id, false);
            dragMemberStart.Clear();
            dragMemberLive.Clear();
        }

        void RemoveDragMember(ulong id)
        {
            for (int i = dragMemberStart.Count - 1; i >= 0; i--)
            {
                if (dragMemberStart[i].Id != id) continue;
                dragMemberStart.RemoveAt(i);
                dragMemberLive.RemoveAt(i);
            }
        }

        // ------------------------------------------------------------------ dragging

        void BeginDrag(BuildHandle h, Ray ray, Vector2 pointer)
        {
            if (!selected.HasValue || !registry.TryGet(selected.Value, out var data) || !Editable(data)) return;
            if (members.Count > 1)
            {
                // A group only moves: turning or sizing it would need every member's own transform kept in step.
                if (!GizmoGeometry.IsMoveAxis(h) && !GizmoGeometry.IsMovePlane(h))
                {
                    Refuse(SelectionIsGroup ? "Unlink the group to rotate or scale it." : "Select one object to rotate or scale it.");
                    return;
                }
                if (!AllMembersEditable())
                {
                    Refuse("You can't edit all of these objects.");
                    return;
                }
            }
            var center = data.Position;
            float size = GizmoSize(center);
            int axis = GizmoGeometry.AxisIndex(h);

            if (GizmoGeometry.IsMoveAxis(h))
            {
                dragAxis = BuildMath.Axis(axis);
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out dragS0)) return;
            }
            else if (GizmoGeometry.IsMovePlane(h))
            {
                dragAxis = BuildMath.Axis(axis);
                if (!BuildMath.RayPlane(ray, center, dragAxis, out dragHit0)) return;
            }
            else if (GizmoGeometry.IsRotate(h))
            {
                dragAxis = BuildMath.Axis(axis);
                ringAngle = 0f;
                ringTangentMode = Mathf.Abs(Vector3.Dot(ray.direction.normalized, dragAxis)) < 0.2f;
                if (ringTangentMode)
                {
                    GizmoGeometry.RingDistance(ray, center, dragAxis, GizmoGeometry.RingRadius * size, out _, out var grab);
                    var tangent = Vector3.Cross(dragAxis, grab - center).normalized;
                    var cam = Camera;
                    Vector2 s0 = cam.WorldToScreenPoint(grab);
                    Vector2 s1 = cam.WorldToScreenPoint(grab + tangent * (0.25f * size));
                    Vector2 sc = cam.WorldToScreenPoint(center);
                    tangentScreen = (s1 - s0).sqrMagnitude > 1e-6f ? (s1 - s0).normalized : Vector2.right;
                    tangentPixelRadius = Mathf.Max(30f, (s0 - sc).magnitude);
                    dragPointer0 = pointer;
                }
                else if (!BuildMath.RingVector(ray, center, dragAxis, out ringPrev))
                {
                    return;
                }
            }
            else if (GizmoGeometry.IsScaleAxis(h))
            {
                dragAxis = data.Rotation * BuildMath.Axis(axis);
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out dragS0)) return;
                float minGrab = 0.1f * size;
                if (Mathf.Abs(dragS0) < minGrab) dragS0 = dragS0 < 0f ? -minGrab : minGrab;
            }
            else if (h == BuildHandle.ScaleUniform)
            {
                dragPointer0 = pointer;
            }
            else
            {
                return;
            }

            // Re-taking a prim that still waits for its last echo: keep local control, drop the wait.
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
                if (pendingReleases[i].Id == data.Id) pendingReleases.RemoveAt(i);

            dragging = true;
            dragHandle = h;
            dragId = data.Id;
            dragStart = dragLive = lastSent = data;
            sentAny = false;
            lastSendTime = float.NegativeInfinity;
            registry.SetLocallyControlled(data.Id, true);
            ApplyTransform(data);

            dragMemberStart.Clear();
            dragMemberLive.Clear();
            foreach (var id in members)
            {
                if (id == data.Id || !registry.TryGet(id, out var other)) continue;
                for (int i = pendingReleases.Count - 1; i >= 0; i--)
                    if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
                registry.SetLocallyControlled(id, true);
                dragMemberStart.Add(other);
                dragMemberLive.Add(other);
            }
        }

        void UpdateDrag(Ray ray, BuildInputFrame f)
        {
            var c = dragStart;
            var center = dragStart.Position;
            var h = dragHandle;
            int axis = GizmoGeometry.AxisIndex(h);

            if (GizmoGeometry.IsMoveAxis(h))
            {
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out float s)) return;
                var p = dragStart.Position + dragAxis * (s - dragS0);
                if (snap) p[axis] = BuildMath.Snap(p[axis], MoveSnap);
                c.Position = BuildMath.ClampToBounds(p, limits.BoundsMin, limits.BoundsMax);
            }
            else if (GizmoGeometry.IsMovePlane(h))
            {
                if (!BuildMath.RayPlane(ray, center, dragAxis, out var hit)) return;
                var p = dragStart.Position + (hit - dragHit0);
                p[axis] = dragStart.Position[axis];
                if (snap)
                {
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    p[u] = BuildMath.Snap(p[u], MoveSnap);
                    p[v] = BuildMath.Snap(p[v], MoveSnap);
                }
                c.Position = BuildMath.ClampToBounds(p, limits.BoundsMin, limits.BoundsMax);
            }
            else if (GizmoGeometry.IsRotate(h))
            {
                if (ringTangentMode)
                {
                    if (!f.HasPointer) return;
                    ringAngle = Vector2.Dot(f.Pointer - dragPointer0, tangentScreen) / tangentPixelRadius * Mathf.Rad2Deg;
                }
                else
                {
                    if (!BuildMath.RingVector(ray, center, dragAxis, out var v)) return;
                    ringAngle += BuildMath.SignedAngle(ringPrev, v, dragAxis);
                    ringPrev = v;
                }
                float angle = snap ? BuildMath.SnapAngle(ringAngle, RotateSnap) : ringAngle;
                c.Rotation = BuildMath.Normalised(Quaternion.AngleAxis(angle, dragAxis) * dragStart.Rotation);
            }
            else if (GizmoGeometry.IsScaleAxis(h))
            {
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out float s)) return;
                float factor = Mathf.Max(0f, s / dragS0);
                var sc = dragStart.Scale;
                sc[axis] = BuildMath.ScaleComponent(sc[axis] * factor, snap ? ScaleSnap : 0f, limits.MinScale, limits.MaxScale);
                c.Scale = sc;
            }
            else if (h == BuildHandle.ScaleUniform)
            {
                if (!f.HasPointer) return;
                var dp = f.Pointer - dragPointer0;
                float factor = Mathf.Exp((dp.x + dp.y) / UniformScalePixels);
                c.Scale = BuildMath.ScaleUniform(dragStart.Scale, factor, snap ? ScaleSnap : 0f, limits.MinScale, limits.MaxScale);
            }

            if (BuildMath.SameTransform(c, dragLive) && c.Position == dragLive.Position && c.Scale == dragLive.Scale
                && c.Rotation == dragLive.Rotation)
                return;
            dragLive = c;
            ApplyTransform(c);
            MoveDragMembers(BuildGroups.MoveOffset(dragStart.Position, c.Position));
            SelectedDataChanged?.Invoke(c);
            if (now - lastSendTime >= 1f / UpdateRate - 1e-4f && !BuildMath.SameTransform(dragLive, lastSent))
                SendDrag();
        }

        void SendDrag()
        {
            lastSent = dragLive;
            lastSendTime = now;
            sentAny = true;
            lastRequested[dragId] = dragLive;
            UpdateRequested?.Invoke(dragId, dragLive);
            foreach (var m in dragMemberLive)
            {
                lastRequested[m.Id] = m;
                UpdateRequested?.Invoke(m.Id, m);
            }
        }

        /// <summary>Puts every other prim of a dragged group where the dragged one's offset says.</summary>
        void MoveDragMembers(Vector3 offset)
        {
            for (int i = 0; i < dragMemberStart.Count; i++)
            {
                var m = dragMemberStart[i];
                m.Position = BuildGroups.MovedPosition(m.Position, offset, limits.BoundsMin, limits.BoundsMax);
                dragMemberLive[i] = m;
                ApplyTransform(m);
            }
        }

        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            bool changed = !BuildMath.SameTransform(dragLive, dragStart);
            int batch = changed && dragMemberStart.Count > 0 ? history.NextBatch() : 0;
            if (changed || sentAny)
            {
                pendingReleases.Add(new PendingRelease { Id = dragId, Target = dragLive, Deadline = now + ReleaseTimeout });
                if (changed) history.RecordModify(dragId, dragStart, dragLive, batch);
                lastRequested[dragId] = dragLive;
                Expect(dragId, dragLive);
                UpdateRequested?.Invoke(dragId, dragLive);
                for (int i = 0; i < dragMemberStart.Count; i++)
                {
                    var live = dragMemberLive[i];
                    pendingReleases.Add(new PendingRelease { Id = live.Id, Target = live, Deadline = now + ReleaseTimeout });
                    if (changed) history.RecordModify(live.Id, dragMemberStart[i], live, batch);
                    lastRequested[live.Id] = live;
                    Expect(live.Id, live);
                    UpdateRequested?.Invoke(live.Id, live);
                }
            }
            else
            {
                registry.SetLocallyControlled(dragId, false);
                foreach (var m in dragMemberStart) registry.SetLocallyControlled(m.Id, false);
            }
            dragMemberStart.Clear();
            dragMemberLive.Clear();
        }

        /// <summary>Cancels a drag in progress and puts the prim back where it was (Escape).</summary>
        public void CancelDrag()
        {
            if (!dragging) return;
            dragging = false;
            ApplyTransform(dragStart);
            if (sentAny)
            {
                // The server already has intermediate states: ask it for the original back.
                pendingReleases.Add(new PendingRelease { Id = dragId, Target = dragStart, Deadline = now + ReleaseTimeout });
                lastRequested[dragId] = dragStart;
                Expect(dragId, dragStart);
                UpdateRequested?.Invoke(dragId, dragStart);
            }
            else
            {
                registry.SetLocallyControlled(dragId, false);
            }
            foreach (var m in dragMemberStart)
            {
                ApplyTransform(m);
                if (sentAny)
                {
                    pendingReleases.Add(new PendingRelease { Id = m.Id, Target = m, Deadline = now + ReleaseTimeout });
                    lastRequested[m.Id] = m;
                    Expect(m.Id, m);
                    UpdateRequested?.Invoke(m.Id, m);
                }
                else
                {
                    registry.SetLocallyControlled(m.Id, false);
                }
            }
            dragMemberStart.Clear();
            dragMemberLive.Clear();
            if (selected == dragId) SelectedDataChanged?.Invoke(dragStart);
        }

        void ApplyTransform(in PrimData d)
        {
            var go = registry.GetGameObject(d.Id);
            if (go == null) return;
            var tf = go.transform;
            tf.SetLocalPositionAndRotation(d.Position, d.Rotation);
            tf.localScale = BuildMath.VisibleScale(d.Shape, d.Scale);
        }

        void ProcessPendingTimeouts()
        {
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
            {
                var p = pendingReleases[i];
                if (now < p.Deadline) continue;
                pendingReleases.RemoveAt(i);
                if (!(dragging && dragId == p.Id)) registry.SetLocallyControlled(p.Id, false);
            }
            if (optimistic.Count == 0) return;
            List<ulong> expired = null;
            foreach (var kv in optimistic)
                if (now >= kv.Value.Deadline) (expired ??= new List<ulong>()).Add(kv.Key);
            if (expired == null) return;
            foreach (var id in expired)
            {
                // No echo in time (refused silently, or changed by the server): show the server's state again.
                optimistic.Remove(id);
                if (selected == id && !(dragging && dragId == id) && registry.TryGet(id, out var d)) SelectedDataChanged?.Invoke(d);
            }
        }

        /// <summary>Shows <paramref name="data"/> for the prim until the server echoes it (or the timeout).</summary>
        void Expect(ulong id, PrimData data)
        {
            data.Id = id;
            optimistic[id] = new Optimistic { Data = data, Deadline = now + OptimisticTimeout };
        }

        /// <summary>True while the prim is held locally after an edit, waiting for the server's echo.</summary>
        public bool IsAwaitingEcho(ulong id)
        {
            foreach (var p in pendingReleases)
                if (p.Id == id) return true;
            return false;
        }

        // ------------------------------------------------------------------ edits from the glue

        /// <summary>Requests a change of the selected prim with undo, showing transform changes at once.</summary>
        void RequestEdit(PrimData before, PrimData after, int batch = 0)
        {
            history.RecordModify(before.Id, before, after, batch);
            RequestUpdate(before.Id, after);
        }

        void RequestUpdate(ulong id, PrimData data)
        {
            data.Id = id;
            if (registry.TryGet(id, out var stored) && !BuildMath.SameTransform(stored, data))
            {
                registry.SetLocallyControlled(id, true);
                ApplyTransform(data);
                for (int i = pendingReleases.Count - 1; i >= 0; i--)
                    if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
                pendingReleases.Add(new PendingRelease { Id = id, Target = data, Deadline = now + ReleaseTimeout });
            }
            lastRequested[id] = data;
            Expect(id, data);
            if (selected == id) SelectedDataChanged?.Invoke(data);
            UpdateRequested?.Invoke(id, data);
        }

        bool TryEditableSelection(out PrimData data)
        {
            data = default;
            if (!selected.HasValue || !registry.TryGet(selected.Value, out var stored)) return false;
            if (!Editable(stored))
            {
                Refuse("You can't edit this object.");
                return false;
            }
            // Edits build on the edits still waiting for their echo, so a second quick change keeps the first.
            TryGetShownData(selected.Value, out data);
            return true;
        }

        /// <summary>Applies <see cref="CurrentColor"/> to the selected prim.</summary>
        public void ApplyColorToSelection()
        {
            if (!TryEditableSelection(out var d)) return;
            if (members.Count > 1 && !AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            // A group is coloured as a whole.
            int batch = members.Count > 1 ? history.NextBatch() : 0;
            foreach (var id in members)
            {
                if (!TryGetShownData(id, out var m) || m.Color == CurrentColor) continue;
                var after = m;
                after.Color = CurrentColor;
                RequestEdit(m, after, batch);
            }
        }

        /// <summary>Applies <see cref="CurrentMaterial"/> to the selected prim.</summary>
        public void ApplyMaterialToSelection()
        {
            if (!TryEditableSelection(out var d)) return;
            if (members.Count > 1 && !AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            int batch = members.Count > 1 ? history.NextBatch() : 0;
            foreach (var id in members)
            {
                if (!TryGetShownData(id, out var m) || m.Material == CurrentMaterial) continue;
                var after = m;
                after.Material = CurrentMaterial;
                RequestEdit(m, after, batch);
            }
        }

        /// <summary>
        /// The inspector edited the selected prim (any fields: transform, name, flags, colour, material, shape).
        /// Validated against the limits; refused values raise <see cref="Refused"/> and change nothing.
        /// </summary>
        public void SetSelectedData(PrimData data)
        {
            if (dragging) return;
            if (!TryEditableSelection(out var d)) return;
            data.Id = d.Id;
            data.OwnerId = d.OwnerId;
            data.Rotation = BuildMath.Normalised(data.Rotation);
            data.Name = data.Name ?? "";
            if (data.Name.Length > MaxNameLength)
            {
                Refuse($"Names are at most {MaxNameLength} characters.");
                return;
            }
            data.Text = data.Text ?? "";
            if (data.Text.Length > MaxTextLength)
            {
                Refuse($"Floating text is at most {MaxTextLength} characters.");
                return;
            }
            // Only the server sets these.
            data.Scripted = d.Scripted;
            data.Touchable = d.Touchable;
            if (!IsFinite(data.Position) || !BuildMath.InBounds(data.Position, limits.BoundsMin, limits.BoundsMax))
            {
                Refuse("That position is outside the world bounds.");
                return;
            }
            if (!IsFinite(data.Scale) || !BuildMath.ScaleInLimits(data.Scale, limits.MinScale, limits.MaxScale))
            {
                Refuse($"Sizes must be between {limits.MinScale:0.##} and {limits.MaxScale:0.##} m.");
                return;
            }
            if ((int)data.Shape < 0 || (int)data.Shape > (int)PrimShape.Plane) data.Shape = d.Shape;
            if ((int)data.Material < 0 || (int)data.Material > (int)PrimMaterial.Emissive) data.Material = d.Material;
            if (BuildMath.SameState(d, data)) return;
            if (members.Count > 1)
            {
                // Typed values of a group: a new position moves every member by the same offset; turning and sizing are refused.
                var probe = data;
                probe.Position = d.Position;
                if (!BuildMath.SameTransform(probe, d))
                {
                    Refuse(SelectionIsGroup ? "Unlink the group to rotate or scale it." : "Select one object to rotate or scale it.");
                    return;
                }
                if (!AllMembersEditable())
                {
                    Refuse("You can't edit all of these objects.");
                    return;
                }
                var offset = BuildGroups.MoveOffset(d.Position, data.Position);
                int batch = history.NextBatch();
                RequestEdit(d, data, batch);
                foreach (var id in members)
                {
                    if (id == d.Id || !TryGetShownData(id, out var m)) continue;
                    var after = m;
                    after.Position = BuildGroups.MovedPosition(m.Position, offset, limits.BoundsMin, limits.BoundsMax);
                    if (BuildMath.SameState(m, after)) continue;
                    RequestEdit(m, after, batch);
                }
                return;
            }
            RequestEdit(d, data);
        }

        /// <summary>Sets the selected prim's floating text (undoable, like a name change). Empty removes it.</summary>
        public void SetSelectedText(string text)
        {
            if (!selected.HasValue || !TryGetShownData(selected.Value, out var d)) return;
            d.Text = text ?? "";
            SetSelectedData(d);
        }

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        /// <summary>
        /// Copies the selected prim, offset by one move-snap step along +X; the copy is selected when created. A group
        /// (or several picks) is copied by one request per group: the server makes the copies and announces them.
        /// </summary>
        public void DuplicateSelection()
        {
            if (!selected.HasValue || !TryGetShownData(selected.Value, out var d)) return;
            if (!CanBuild)
            {
                Refuse("You don't have permission to build here.");
                return;
            }
            float step = MoveSnap > 0f ? MoveSnap : 0.5f;
            if (members.Count <= 1 && GroupOf(d) == 0)
            {
                var copy = d;
                copy.Id = 0;
                copy.OwnerId = null;
                var p = d.Position + Vector3.right * step;
                if (!BuildMath.InBounds(p, limits.BoundsMin, limits.BoundsMax)) p = d.Position - Vector3.right * step;
                copy.Position = BuildMath.ClampToBounds(p, limits.BoundsMin, limits.BoundsMax);
                RequestCreate(copy);
                return;
            }

            float sign = 1f;
            foreach (var id in members)
                if (registry.TryGet(id, out var m) && !BuildMath.InBounds(m.Position + Vector3.right * step, limits.BoundsMin, limits.BoundsMax))
                    sign = -1f;
            var offset = Vector3.right * (step * sign);
            int batch = history.NextBatch();
            foreach (var unit in BuildGroups.Units(members, GroupOfId))
                DuplicateRequested?.Invoke(unit, offset, batch);
        }

        /// <summary>
        /// A copy the server made for a duplicate action (batch from <see cref="DuplicateRequested"/>): recorded so
        /// undo removes it with the rest of that action's copies.
        /// </summary>
        public void NotifyDuplicated(int batch, PrimData copy) => history.RecordCreate(copy, batch);

        /// <summary>
        /// Deletes the selected prims (undoable): one request per group or loose prim, and every member is recorded for
        /// undo. The selection clears when the server removes them.
        /// </summary>
        /// <summary>Why the selection can not be taken into the inventory, or <see cref="TakeBlock.None"/>.</summary>
        public TakeBlock SelectionTakeBlock
        {
            get
            {
                if (!selected.HasValue || !registry.TryGet(selected.Value, out _)) return TakeBlock.NothingSelected;
                foreach (var id in members)
                {
                    if (!registry.TryGet(id, out var d)) continue;
                    if (CanTake != null && !CanTake(d)) return TakeBlock.NotYours;
                    if (d.Scripted) return TakeBlock.Scripted;
                }
                if (InventoryHasRoom != null && !InventoryHasRoom()) return TakeBlock.InventoryFull;
                return TakeBlock.None;
            }
        }

        /// <summary>Asks the server to move the selected prim, with its group, into the inventory.</summary>
        public void TakeSelection()
        {
            if (dragging || !selected.HasValue) return;
            var block = SelectionTakeBlock;
            if (block != TakeBlock.None)
            {
                Refuse(BuildTypes.TakeBlockText(block));
                return;
            }
            TakeRequested?.Invoke(selected.Value);
        }

        public void DeleteSelection()
        {
            if (dragging) return;
            if (!TryEditableSelection(out _)) return;
            if (members.Count > 1 && !AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            var all = new List<ulong>(members);
            var units = BuildGroups.Units(all, GroupOfId);
            int batch = all.Count > 1 ? history.NextBatch() : 0;
            foreach (var id in all)
                if (registry.TryGet(id, out var m)) history.RecordDelete(m, batch);
            foreach (var unit in units)
            {
                var taken = new List<ulong>();
                ulong g = GroupOfId(unit);
                foreach (var id in all)
                    if (id == unit || (g != 0 && GroupOfId(id) == g)) taken.Add(id);
                pendingDeletes[unit] = taken;
            }
            foreach (var unit in units) DeleteRequested?.Invoke(unit);
        }

        /// <summary>Links the selected prims (two or more, not already one group) into a group.</summary>
        public void LinkSelection()
        {
            if (dragging) return;
            if (members.Count < 2)
            {
                Refuse("Pick two or more objects to link (Shift+click adds one).");
                return;
            }
            if (SelectionIsGroup) return;
            if (!AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            KeepSelectionAsPicks();
            history.RecordLink(members, true);
            LinkRequested?.Invoke(new List<ulong>(members));
        }

        /// <summary>Dissolves the selected group. Its members stay selected, as separate objects.</summary>
        public void UnlinkSelection()
        {
            if (dragging || !selected.HasValue || !SelectionIsGroup) return;
            if (!AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            KeepSelectionAsPicks();
            history.RecordLink(new List<ulong>(members), false);
            UnlinkRequested?.Invoke(selected.Value);
        }

        /// <summary>Makes every selected prim a pick, so the selection survives a change of grouping.</summary>
        void KeepSelectionAsPicks()
        {
            var primary = selected;
            picks.Clear();
            foreach (var id in members)
                if (id != primary) picks.Add(id);
            if (primary.HasValue) picks.Add(primary.Value);
        }

        public void Undo()
        {
            if (dragging) return;
            Report(history.Undo(target), "undo");
        }

        public void Redo()
        {
            if (dragging) return;
            Report(history.Redo(target), "redo");
        }

        void Report(UndoResult r, string what)
        {
            if (r == UndoResult.Dropped)
                Refuse($"Can't {what}: the object was deleted or changed by someone else.");
            else if (r == UndoResult.Busy)
                Refuse($"Can't {what} yet: waiting for the server.");
        }

        // ------------------------------------------------------------------ replies from the glue

        /// <summary>The server created the prim requested with this token.</summary>
        public void NotifyCreated(int requestToken, ulong id)
        {
            if (createTokens.TryGetValue(requestToken, out var d))
            {
                createTokens.Remove(requestToken);
                d.Id = id;
                if (registry.TryGet(id, out var stored)) d.OwnerId = stored.OwnerId;
                history.RecordCreate(d);
                if (registry.Contains(id)) Select(id);
                else pendingSelect = id;
                return;
            }
            history.NotifyCreated(requestToken, id);
        }

        public void NotifyCreateFailed(int requestToken, string reason)
        {
            if (createTokens.Remove(requestToken)) return;
            history.NotifyCreateFailed(requestToken);
        }

        /// <summary>
        /// The server refused an edit or delete of this prim. Ends any drag on it, eases it back to the server's
        /// state and forgets the newest undo step about it. Does not raise <see cref="Refused"/> (the glue has the
        /// server's message).
        /// </summary>
        public void NotifyRefused(ulong id, string reason)
        {
            if (dragging && dragId == id) dragging = false;
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
                if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
            registry.SetLocallyControlled(id, false);
            lastRequested.Remove(id);
            optimistic.Remove(id);
            history.DropLatest(id);
            // A refused group delete: its other members' steps go too, or undo would recreate objects that still exist.
            if (pendingDeletes.TryGetValue(id, out var taken))
            {
                pendingDeletes.Remove(id);
                foreach (var other in taken)
                    if (other != id) history.DropLatest(other);
            }
            if (selected == id && registry.TryGet(id, out var d)) SelectedDataChanged?.Invoke(d);
        }

        // ------------------------------------------------------------------ undo target

        sealed class Target : IUndoTarget
        {
            readonly BuildController c;

            public Target(BuildController c)
            {
                this.c = c;
            }

            public bool IsInState(ulong id, in PrimData expected)
            {
                if (!c.registry.TryGet(id, out var cur)) return false;
                if (BuildMath.SameState(cur, expected)) return true;
                return c.lastRequested.TryGetValue(id, out var lr) && BuildMath.SameState(lr, expected);
            }

            public void RequestUpdate(ulong id, PrimData data) => c.RequestUpdate(id, data);

            public void RequestDelete(ulong id) => c.DeleteRequested?.Invoke(id);

            public int ReserveToken() => c.nextToken++;

            public void RequestCreate(PrimData data, int token) => c.CreateRequested?.Invoke(data, token);

            public bool IsLinked(IReadOnlyList<ulong> members, bool linked)
            {
                ulong group = 0;
                foreach (var id in members)
                {
                    if (!c.registry.TryGet(id, out var d)) return false;
                    ulong g = c.GroupOf(d);
                    if (!linked)
                    {
                        if (g != 0) return false;
                        continue;
                    }
                    if (g == 0 || (group != 0 && g != group)) return false;
                    group = g;
                }
                return true;
            }

            public void RequestLink(IReadOnlyList<ulong> members) => c.LinkRequested?.Invoke(new List<ulong>(members));

            public void RequestUnlink(ulong member) => c.UnlinkRequested?.Invoke(member);
        }
    }
}
