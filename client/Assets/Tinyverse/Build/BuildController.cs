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
    /// <para>By finger (SPEC_ANDROID 5; <see cref="BuildInputFrame.Touch"/>): tap an object to select it, tap empty ground
    /// to clear; the <see cref="MultiSelect"/> toggle makes taps add and remove (as Shift+click); a handle within
    /// <see cref="GizmoGeometry.TouchPickRadiusDp"/> of the finger is grabbed and dragged as with the mouse; with the Place
    /// tool the preview follows the finger and the object is placed when it lifts.</para>
    /// <para>Key and modifier map for touchscreens: 1-5 the tool row; G the Snap toggle; Delete and Backspace the Delete
    /// button; Ctrl+D the Duplicate button; Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z the Undo and Redo buttons; Shift+click the
    /// Multi toggle; Escape tap on empty ground (deselect) or lifting the finger (a drag ends, there is no cancel);
    /// B and P the HUD shortcut row.</para>
    /// <para>The class is split by concern: this file holds its state, creation and per-frame step;
    /// BuildController.Placement, .Selection, .Drag and .Edits the rest.</para>
    /// </summary>
    public sealed partial class BuildController : MonoBehaviour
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
        /// <summary>
        /// Undo of a create or duplicate, or redo of a delete, removes these objects: delete the anchor only if the
        /// server's current group of it is exactly the expected set (which includes it), else refuse. The glue must
        /// never answer with an ordinary delete. Reply with <see cref="NotifyGuardedDeleteRefused"/> if refused.
        /// </summary>
        public event Action<ulong, IReadOnlyList<ulong>> GuardedDeleteRequested;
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
        public Func<PrimData, bool> CanDuplicate { get; set; }
        public Func<PrimData, bool> CanRestoreOrigin
        {
            get => history.CanRestoreOrigin;
            set => history.CanRestoreOrigin = value;
        }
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
                fingerPlacing = false;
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
        public ulong? SelectedId => Sel.Selected;
        /// <summary>Every selected prim: the picked ones and all members of their groups.</summary>
        public IReadOnlyList<ulong> SelectedIds => Sel.Members;
        /// <summary>The prims clicked, in order (a group counts by the member that was clicked).</summary>
        public IReadOnlyList<ulong> PickedIds => Sel.Picks;
        /// <summary>The selection is exactly one linked group.</summary>
        public bool SelectionIsGroup => BuildGroups.IsSingleGroup(Sel.Members, GroupOfId);
        /// <summary>Two or more prims are selected that are not yet one group, and the user may edit all of them.</summary>
        public bool CanLinkSelection => Sel.Members.Count >= 2 && !SelectionIsGroup && Sel.AllMembersEditable();

        /// <summary>The prims that are selected with this one: its group, or just itself.</summary>
        public List<ulong> MembersOf(ulong id) => BuildGroups.MembersOf(registry.All, GroupOf, id);
        /// <summary>True if something is selected and the user may edit it.</summary>
        public bool SelectionEditable => Sel.Selected.HasValue && registry.TryGet(Sel.Selected.Value, out var d) && Editable(d);
        public bool IsDragging => Drag.Dragging;

        /// <summary>The shown state of the selected prim (see <see cref="TryGetShownData"/>), or null.</summary>
        public PrimData? SelectedData => Sel.Selected.HasValue && TryGetShownData(Sel.Selected.Value, out var d) ? d : (PrimData?)null;

        /// <summary>The state to show for a prim: the edit still awaiting its echo, else the registry's (see <see cref="BuildEchoes"/>).</summary>
        public bool TryGetShownData(ulong id, out PrimData data) => Echoes.TryGetShown(id, out data);

        /// <summary>True while an edit of this prim waits for the server's echo.</summary>
        public bool HasUnconfirmedEdit(ulong id) => Echoes.HasUnconfirmed(id);

        /// <summary>True while the prim is held locally after an edit, waiting for the server's echo.</summary>
        public bool IsAwaitingEcho(ulong id) => Echoes.IsAwaiting(id);
        public BuildHandle ActiveHandle => Drag.Dragging ? Drag.Handle : BuildHandle.None;
        public BuildHandle HoveredHandle => Gz.Hovered;
        public bool CanUndo => history.CanUndo;
        public bool CanRedo => history.CanRedo;
        public UndoHistory History => history;
        public bool GizmoVisible => Gz.Handles != null && Gz.Handles.Visible;
        public bool PreviewVisible => Place.Visible;
        /// <summary>What a click would place now (valid while <see cref="PreviewVisible"/>).</summary>
        public PrimData PreviewData => Place.Data;
        /// <summary>True when the previewed placement is allowed (in bounds and <see cref="CanBuild"/>).</summary>
        public bool PreviewValid => Place.Valid;

        /// <summary>
        /// True while build mode is on and Ctrl is held: the build keys own Ctrl+D/Z/Y. The glue can mask the
        /// avatar's Ctrl (descend) and D (strafe) while this is true.
        /// </summary>
        public bool IsChordModifierHeld => enabledFlag && ctrlHeld;

        /// <summary>Selects a prim (highlighting it), or clears the selection with null. Unknown ids clear it.</summary>
        public void Select(ulong? id) => Sel.Select(id);

        /// <summary>Shift+click: adds the prim (and its group) to the selection, or removes it if it is selected already.</summary>
        public void TogglePick(ulong id) => Sel.TogglePick(id);

        /// <summary>Cancels a drag in progress and puts the prim back where it was (Escape).</summary>
        public void CancelDrag() => Drag.Cancel();

        /// <summary>
        /// The first surface straight below a point (the ground, or a surface under it), for resting something
        /// there. Returns false, and the point itself, when no surface is below it.
        /// </summary>
        public bool TryGroundBelow(Vector3 point, out Vector3 ground) => Place.TryGroundBelow(point, out ground);

        /// <summary>Where a click with this ray would place the current shape.</summary>
        public PrimData ComputePlacement(Ray ray, out bool onSurface) => Place.ComputePlacement(ray, out onSurface);

        /// <summary>
        /// Places the current shape a little in front of the avatar, resting on whatever is below. Returns the
        /// request token, or 0 if refused.
        /// </summary>
        public int PlaceInFrontOfAvatar() => Place.PlaceInFrontOfAvatar();

        /// <summary>Applies <see cref="CurrentColor"/> to the selected prim.</summary>
        public void ApplyColorToSelection() => Edits.ApplyColorToSelection();

        /// <summary>Applies <see cref="CurrentMaterial"/> to the selected prim.</summary>
        public void ApplyMaterialToSelection() => Edits.ApplyMaterialToSelection();

        /// <summary>
        /// The inspector edited the selected prim (any fields: transform, name, flags, colour, material, shape).
        /// Validated against the limits; refused values raise <see cref="Refused"/> and change nothing.
        /// </summary>
        public void SetSelectedData(PrimData data) => Edits.SetSelectedData(data);

        /// <summary>Sets the selected prim's floating text (undoable, like a name change). Empty removes it.</summary>
        public void SetSelectedText(string text) => Edits.SetSelectedText(text);

        /// <summary>Why the selection can not be taken into the inventory, or <see cref="TakeBlock.None"/>.</summary>
        public TakeBlock SelectionTakeBlock => Edits.SelectionTakeBlock;

        /// <summary>Asks the server to move the selected prim, with its group, into the inventory.</summary>
        public void TakeSelection() => Edits.TakeSelection();

        /// <summary>
        /// Deletes the selected prims (undoable): one request per group or loose prim, and every member is recorded for
        /// undo. The selection clears when the server removes them.
        /// </summary>
        public void DeleteSelection() => Edits.DeleteSelection();

        /// <summary>Links the selected prims (two or more, not already one group) into a group.</summary>
        public void LinkSelection() => Edits.LinkSelection();

        /// <summary>Dissolves the selected group. Its members stay selected, as separate objects.</summary>
        public void UnlinkSelection() => Edits.UnlinkSelection();

        /// <summary>
        /// Copies the selected prim, offset by one move-snap step along +X; the copy is selected when created. A group
        /// (or several picks) is copied by one request per group: the server makes the copies and announces them.
        /// </summary>
        public void DuplicateSelection() => Dups.DuplicateSelection();

        /// <summary>
        /// The duplicate request for this unit (as given to <see cref="DuplicateRequested"/>) failed or timed out: the
        /// copies it would have made are not waited for any more.
        /// </summary>
        public void NotifyDuplicateFailed(int batch, ulong unit) => Dups.NotifyDuplicateFailed(batch, unit);

        /// <summary>The server made a copy for a duplicate action (batch from <see cref="DuplicateRequested"/>): recorded so undo removes it with the rest of that action's copies.</summary>
        public void NotifyDuplicated(int batch, PrimData copy) => Dups.NotifyDuplicated(batch, copy);

        /// <summary>Whether every selected prim may be copied (and the user may build).</summary>
        public bool SelectionDuplicable => Dups.SelectionDuplicable;

        public void Undo() => Bridge.Undo();

        public void Redo() => Bridge.Redo();

        /// <summary>
        /// The server refused a guarded delete asked for by an undo or redo (its group changed, or it is an older
        /// server without the guard): nothing was deleted. The steps go back, no redo entry claims success, and the
        /// message is shown.
        /// </summary>
        public void NotifyGuardedDeleteRefused(ulong anchor, string message) => Bridge.NotifyGuardedDeleteRefused(anchor, message);

        /// <summary>
        /// The server answered a guarded delete with success. The history unit stays unavailable until the registry
        /// shows all its objects gone; true if that is already so (the request is settled).
        /// </summary>
        public bool NotifyGuardedDeleteAnswered(ulong anchor) => Bridge.NotifyGuardedDeleteAnswered(anchor);

        /// <summary>
        /// A guarded delete asked for by an undo or redo got no answer (timeout or dropped connection). Nothing is
        /// decided yet: the steps stay put and cannot be replayed until <see cref="NotifyGuardedDeleteSettled"/>. False
        /// if the deletion was already seen to succeed (nothing to settle).
        /// </summary>
        public bool NotifyGuardedDeleteUnanswered(ulong anchor) => Bridge.NotifyGuardedDeleteUnanswered(anchor);

        /// <summary>
        /// Decides an unanswered guarded delete once the glue has seen the registry settle, and says what happened. It
        /// never blames another user: the server did not answer. Deleted keeps the history as if the request had
        /// succeeded; anything else puts the steps back (when it is not known, a later undo or redo that finds the
        /// objects gone is dropped).
        /// </summary>
        public void NotifyGuardedDeleteSettled(ulong anchor, GuardedDeleteOutcome outcome, bool answered = false) =>
            Bridge.NotifyGuardedDeleteSettled(anchor, outcome, answered);

        /// <summary>A request to link these objects failed: they are not waiting to be grouped any more.</summary>
        public void NotifyLinkRefused(IReadOnlyList<ulong> ids) => Bridge.NotifyLinkRefused(ids);

        /// <summary>The server created the prim requested with this token.</summary>
        public void NotifyCreated(int requestToken, ulong id) => Bridge.NotifyCreated(requestToken, id);

        public void NotifyCreateFailed(int requestToken, string reason) => Bridge.NotifyCreateFailed(requestToken, reason);

        /// <summary>
        /// The server refused an edit or delete of this prim. Ends any drag on it, eases it back to the server's
        /// state and forgets the newest undo step about it. Does not raise <see cref="Refused"/> (the glue has the
        /// server's message).
        /// </summary>
        public void NotifyRefused(ulong id, string reason) => Bridge.NotifyRefused(id, reason);

        // ------------------------------------------------------------------ fingers

        /// <summary>
        /// The Multi toggle (SPEC_ANDROID 5): while on, a tap adds the object to the selection or removes it, as
        /// Shift+click does, and a tap on nothing keeps the selection.
        /// </summary>
        public bool MultiSelect
        {
            get => multiSelect;
            set
            {
                if (multiSelect == value) return;
                multiSelect = value;
                MultiSelectChanged?.Invoke(value);
            }
        }

        public event Action<bool> MultiSelectChanged;

        /// <summary>Whether a screen position is over UI, for a finger; null falls back to <see cref="IsPointerOverUI"/>.</summary>
        public Func<Vector2, bool> IsPositionOverUI { get; set; }

        /// <summary>Screen positions the Place tool leaves to other fingers (the joystick zone); null: none.</summary>
        public Func<Vector2, bool> IsFingerReserved { get; set; }

        /// <summary>Pixels per dp for the handles' touch radius; zero (the default) derives it from the screen's dpi.</summary>
        public float DpScale { get; set; }

        /// <summary>
        /// True while a finger holds a gizmo handle or a placement: the glue suspends camera look, pinch and the
        /// joystick for it (SPEC_ANDROID 5).
        /// </summary>
        public bool IsFingerGestureActive => (Drag.Dragging && Drag.TouchDrag) || fingerPlacing;

        /// <summary>
        /// Whether a finger landing here belongs to the build tools (a handle within reach, or the Place tool),
        /// so the camera and joystick leave it alone. Valid for the layout of the last frame.
        /// </summary>
        public bool ClaimsFinger(Vector2 position)
        {
            if (!enabledFlag || registry == null || Camera == null || Drag.Dragging || fingerPlacing) return false;
            if (IsTextInputFocused?.Invoke() ?? false) return false;
            if (IsPositionOverUI?.Invoke(position) ?? false) return false;
            if (tool == BuildTool.Place) return CanBuild && !(IsFingerReserved?.Invoke(position) ?? false);
            return Gz.Handles != null && Gz.Handles.Visible && PickHandleByScreen(position) != BuildHandle.None;
        }

        /// <summary>The handle nearest a finger within 48 dp (scaled), by distance on the screen.</summary>
        public BuildHandle PickHandleByScreen(Vector2 position) => Gz.PickByScreen(position);

        // ------------------------------------------------------------------ fields

        internal ObjectRegistry registry;
        internal BuildEchoes Echoes;
        internal BuildSelection Sel;
        internal BuildGizmo Gz;
        internal BuildDrag Drag;
        internal BuildPlacement Place;
        internal BuildEdits Edits;
        internal BuildDuplicates Dups;
        internal BuildHistoryBridge Bridge;
        IBuildInput input;
        bool ownsInput;
        internal bool enabledFlag;
        internal bool snap = true;
        internal BuildTool tool = BuildTool.Select;
        internal BuildLimits limits = BuildLimits.Default;
        bool ctrlHeld;
        bool multiSelect;
        bool fingerPlacing;
        bool fingerPlaceArmed;

        internal readonly UndoHistory history = new UndoHistory();

        internal float now;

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
            Echoes = new BuildEchoes(this);
            Sel = new BuildSelection(this);
            Gz = new BuildGizmo(this, transform);
            Drag = new BuildDrag(this);
            Edits = new BuildEdits(this);
            Dups = new BuildDuplicates(this);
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
            Bridge = new BuildHistoryBridge(this);

                        Place = new BuildPlacement(this, transform);
        }

        void OnDestroy()
        {
            if (registry != null)
            {
                registry.Added -= OnAdded;
                registry.Changed -= OnChanged;
                registry.Removed -= OnRemoved;
                if (Drag.Dragging) registry.SetLocallyControlled(Drag.Id, false);
                foreach (var m in Drag.MemberStart) registry.SetLocallyControlled(m.Id, false);
                Echoes.ReleaseAll();
                foreach (var id in Sel.Members) registry.SetHighlighted(id, false);
            }
            if (ownsInput && input is IDisposable d) d.Dispose();
            input = null;
            Gz.Handles?.Destroy();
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
            if (enabledFlag) Gz.Layout();
        }

        /// <summary>Runs one frame of the tools with the given input at time <paramref name="time"/> (seconds).</summary>
        public void Step(BuildInputFrame f, float time)
        {
            now = time;
            Echoes.ProcessTimeouts();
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

            if (Drag.Dragging)
            {
                if (hasRay) Drag.Update(ray, f);
                if (Drag.Dragging && (f.PrimaryReleased || !f.PrimaryHeld)) Drag.End();
                Place.Hide();
                Gz.Layout();
                return;
            }

            bool touch = f.Touch;
            bool overUI = touch && IsPositionOverUI != null ? IsPositionOverUI(f.Pointer) : IsPointerOverUI?.Invoke() ?? false;
            bool usable = hasRay && !overUI;

            if (tool == BuildTool.Place)
            {
                Gz.Handles.Hide();
                Gz.Hovered = BuildHandle.None;
                if (touch)
                {
                    StepFingerPlace(f, ray, usable);
                    return;
                }
                fingerPlacing = false;
                if (usable)
                {
                    Place.Update(ray);
                    if (f.PrimaryPressed) Place.TryPlace();
                }
                else
                {
                    Place.Hide();
                }
                return;
            }

            fingerPlacing = false;
            Place.Hide();
            Gz.Layout();
            Gz.Hovered = BuildHandle.None;

            if (touch)
            {
                // No hover under a finger. It grabs the nearest handle on landing, and selects when it lifts as a tap.
                if (usable && f.PrimaryPressed && Gz.Handles.Visible)
                {
                    var grabbed = PickHandleByScreen(f.Pointer);
                    if (grabbed != BuildHandle.None)
                    {
                        Drag.TouchDrag = true;
                        Drag.Begin(grabbed, ray, f.Pointer);
                        if (!Drag.Dragging) Drag.TouchDrag = false;
                    }
                }
                Gz.Handles.SetHover(Gz.Hovered);
                if (usable && f.Tapped && !Drag.Dragging) ApplyPick(Place.PickPrim(ray), f);
                return;
            }

            if (usable && Gz.Handles.Visible)
                Gz.Hovered = GizmoGeometry.Pick(Gz.Handles.Mode, Gz.Center, Gz.Axes, Gz.Size, ray, Gz.HideY);
            Gz.Handles.SetHover(Gz.Hovered);

            if (usable && f.PrimaryPressed)
            {
                Drag.TouchDrag = false;
                if (Gz.Hovered != BuildHandle.None)
                    Drag.Begin(Gz.Hovered, ray, f.Pointer);
                else
                    ApplyPick(Place.PickPrim(ray), f);
            }
        }

        // Shift+click (or the Multi toggle) adds to or removes from the picked set; on nothing it keeps it.
        void ApplyPick(ulong? picked, BuildInputFrame f)
        {
            if (f.Shift || multiSelect) { if (picked.HasValue) TogglePick(picked.Value); }
            else Select(picked);
        }

        // The Place tool under a finger: the preview follows it while it is down, the object is placed where it lifts.
        // Lifting over the UI, or after the finger left the world, places nothing.
        void StepFingerPlace(BuildInputFrame f, Ray ray, bool usable)
        {
            if (!fingerPlacing)
            {
                Place.Hide();
                if (usable && f.PrimaryPressed && f.PrimaryHeld && !(IsFingerReserved?.Invoke(f.Pointer) ?? false))
                {
                    fingerPlacing = true;
                    fingerPlaceArmed = true;
                    Place.Update(ray);
                    if (f.PrimaryReleased) FinishFingerPlace();
                }
                return;
            }
            fingerPlaceArmed = usable;
            if (usable) Place.Update(ray);
            else Place.Hide();
            if (f.PrimaryReleased || !f.PrimaryHeld) FinishFingerPlace();
        }

        void FinishFingerPlace()
        {
            fingerPlacing = false;
            if (fingerPlaceArmed) Place.TryPlace();
            fingerPlaceArmed = false;
            Place.Hide();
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
                if (Drag.Dragging) CancelDrag();
                else if (fingerPlacing) { fingerPlacing = false; fingerPlaceArmed = false; Place.Hide(); }
                else Select(null);
                return;
            }
            if (Drag.Dragging) return;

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
            fingerPlacing = false;
            Gz.Handles?.Hide();
            Place.Hide();
            Gz.Hovered = BuildHandle.None;
        }

        // The events can only be raised here; the classes that own the logic call these.
        internal void RaiseCreateRequested(PrimData d, int token) => CreateRequested?.Invoke(d, token);
        internal void RaiseUpdateRequested(ulong id, PrimData d) => UpdateRequested?.Invoke(id, d);
        internal void RaiseDeleteRequested(ulong id) => DeleteRequested?.Invoke(id);
        internal void RaiseGuardedDeleteRequested(ulong id, IReadOnlyList<ulong> expected) => GuardedDeleteRequested?.Invoke(id, expected);
        internal void RaiseTakeRequested(ulong id) => TakeRequested?.Invoke(id);
        internal void RaiseLinkRequested(IReadOnlyList<ulong> ids) => LinkRequested?.Invoke(ids);
        internal void RaiseUnlinkRequested(ulong id) => UnlinkRequested?.Invoke(id);
        internal void RaiseDuplicateRequested(ulong id, Vector3 offset, int batch) => DuplicateRequested?.Invoke(id, offset, batch);
        internal void RaiseSelectionChanged(PrimData? d) => SelectionChanged?.Invoke(d);
        internal void RaiseUndoStateChanged() => UndoStateChanged?.Invoke(history.CanUndo, history.CanRedo);
        internal void RaiseSelectedDataChanged(PrimData d) => SelectedDataChanged?.Invoke(d);
        internal void Refuse(string message) => Refused?.Invoke(message);

        internal bool Editable(in PrimData d) => CanEdit == null || CanEdit(d);
    }
}
