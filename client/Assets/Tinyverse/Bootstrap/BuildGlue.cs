using System;
using System.Collections.Generic;
using Tinyverse.Avatars;
using Tinyverse.Building;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;
using BuildTool = Tinyverse.Building.BuildTool;
using UIBuildTool = Tinyverse.UI.BuildTool;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Build mode: <see cref="BuildController"/> ⇄ build panel ⇄ network. Creates the controller (none without a
    /// camera), feeds it the world's limits and the role's permissions, and sends what it asks for.
    /// </summary>
    internal sealed class BuildGlue
    {
        readonly UIRoot ui;
        readonly ISessionView view;
        readonly ObjectRegistry objects;
        readonly SessionRequests requests;
        readonly Action<string, ToastKind> toast;
        readonly ScriptGlue scripts;
        readonly GuardedDeleteGlue guarded;
        BuildController build;
        GatedBuildInput buildInput;
        // What was picked when the connection dropped, primary last; reselected once the snapshot is in.
        List<ulong> restoreSelection;

        /// <summary>The build tools; null without a camera.</summary>
        public BuildController Controller => build;

        /// <summary>The guarded deletions of the undo history.</summary>
        public GuardedDeleteGlue Guarded => guarded;

        public bool BuildMode => build != null && build.Enabled;

        /// <summary>Turns build mode on or off (the B key and the build button call this).</summary>
        public void SetBuildMode(bool on)
        {
            if (build == null) return;
            build.Enabled = on;
            ui?.SetBuildMode(on);
            if (on) RefreshBuildPanel();
        }

        public BuildGlue(UIRoot ui, Camera camera, Transform root, TinyverseConnection conn, ISessionView view, ObjectRegistry objects,
            WorldEnvironment environment, SessionRequests requests, Subscriptions subs, Action<string, ToastKind> toast, IBuildInput inputOverride,
            TouchscreenGlue touchscreen, ScriptGlue scripts, UploadGlue upload)
        {
            this.ui = ui;
            this.view = view;
            this.objects = objects;
            this.requests = requests;
            this.toast = toast;
            this.scripts = scripts;
            guarded = new GuardedDeleteGlue(conn, view, objects, requests, () => build, scripts.BeforeObjectDelete);
            if (camera == null) return;
            var ownedBuildInput = inputOverride == null ? new InputSystemBuildInput() : null;
            touchscreen.TapBuildInput = ownedBuildInput;
            buildInput = new GatedBuildInput(inputOverride ?? ownedBuildInput, inputOverride == null,
                () => ui != null && (ui.IsModalOpen || ui.IsTextInputFocused));
            build = BuildController.Create(objects, camera, buildInput);
            build.transform.SetParent(root, false);
            build.Enabled = false;
            build.IsPointerOverUI = () => ui != null && ui.IsPointerOverUI;
            build.IsTextInputFocused = () => ui != null && (ui.IsTextInputFocused || ui.IsModalOpen);
            build.AvatarPosition = () => view.LocalAvatar != null ? view.LocalAvatar.transform.position : Vector3.zero;
            build.AvatarForward = () => view.LocalAvatar != null ? view.LocalAvatar.transform.forward : Vector3.forward;
            build.IsPlacementSurface = c => environment.IsGround(c) || objects.TryGetId(c, out _);
            build.CanEdit = d => Permissions.CanEdit(view.Role, view.UserId, d);
            build.CanDuplicate = d => Permissions.CanDuplicate(view.Role, view.UserId, d);
            build.CanRestoreOrigin = d => Permissions.CanRestoreOrigin(view.UserId, d);

            // Controller → network.
            build.CreateRequested += OnBuildCreate;
            build.UpdateRequested += OnBuildUpdate;
            build.DeleteRequested += OnBuildDelete;
            build.GuardedDeleteRequested += guarded.OnRequested;
            build.LinkRequested += OnBuildLink;
            build.UnlinkRequested += OnBuildUnlink;
            build.DuplicateRequested += OnBuildDuplicate;
            build.LinkGroupOf = LinkGroupOf;
            build.Refused += msg => toast(msg, ToastKind.Warning);
            // Undoing the deletion of a scripted object gives the script back (its stored data is lost).
            build.ScriptSource = scripts.KnownScriptSource;
            build.ScriptRestoreRequested += scripts.RestoreScript;

            if (ui == null) return;
            var panel = ui.Build;
            touchscreen.WireBuild(build, panel);

            // Controller → panel.
            build.ToolChanged += t => panel.SetTool((UIBuildTool)(int)t);
            build.SnapChanged += on => panel.SetSnap(on, build.MoveSnap);
            build.UndoStateChanged += (u, r) => panel.SetUndoRedo(u, r);
            build.SelectionChanged += _ => ShowSelection();
            build.SelectedDataChanged += d =>
            {
                if (build.IsDragging) panel.UpdateSelectionTransform(d.Position, d.Rotation.eulerAngles, d.Scale);
                else ShowSelection();
            };

            // Panel → controller.
            subs.On<Action>(h => ui.BuildModeToggled += h, h => ui.BuildModeToggled -= h, () => SetBuildMode(!BuildMode));
            subs.On<Action<ShapeKind>>(h => panel.ShapeSelected += h, h => panel.ShapeSelected -= h,
                s => build.CurrentShape = ProtoConvert.ToPrimShape(s));
            subs.On<Action<UIBuildTool>>(h => panel.ToolSelected += h, h => panel.ToolSelected -= h, t => build.Tool = (BuildTool)(int)t);
            subs.On<Action<bool, float>>(h => panel.SnapChanged += h, h => panel.SnapChanged -= h, (on, step) =>
            {
                build.MoveSnap = step;
                build.ScaleSnap = Mathf.Min(step, 1f);
                build.SnapEnabled = on;
            });
            subs.On<Action<Color>>(h => panel.ColorChanged += h, h => panel.ColorChanged -= h, c => build.CurrentColor = c);
            subs.On<Action<Color>>(h => panel.ColorCommitted += h, h => panel.ColorCommitted -= h, c =>
            {
                build.CurrentColor = c;
                if (build.SelectionEditable) build.ApplyColorToSelection();
            });
            subs.On<Action<MaterialKind>>(h => panel.MaterialSelected += h, h => panel.MaterialSelected -= h, m =>
            {
                build.CurrentMaterial = ProtoConvert.ToPrimMaterial(m);
                if (build.SelectionEditable) build.ApplyMaterialToSelection();
            });
            subs.On<Action<string>>(h => panel.NameChanged += h, h => panel.NameChanged -= h, n => EditSelected(d => d.Name = n));
            subs.On<Action<string>>(h => panel.FloatingTextChanged += h, h => panel.FloatingTextChanged -= h, t => build.SetSelectedText(t));
            subs.On<Action<string>>(h => panel.TextureChanged += h, h => panel.TextureChanged -= h, t => EditSelected(d => d.Texture = t));
            subs.On<Action<string>>(h => panel.MeshChanged += h, h => panel.MeshChanged -= h, m => EditSelected(d => d.Mesh = m));
            upload.WirePanel(panel);
            subs.On<Action<Vector3>>(h => panel.PositionChanged += h, h => panel.PositionChanged -= h, v => EditSelected(d => d.Position = v));
            subs.On<Action<Vector3>>(h => panel.RotationChanged += h, h => panel.RotationChanged -= h, v => EditSelected(d => d.Rotation = Quaternion.Euler(v)));
            subs.On<Action<Vector3>>(h => panel.ScaleChanged += h, h => panel.ScaleChanged -= h, v => EditSelected(d => d.Scale = v));
            subs.On<Action<bool>>(h => panel.SolidChanged += h, h => panel.SolidChanged -= h, v => EditSelected(d => d.Solid = v));
            subs.On<Action<bool>>(h => panel.LockedChanged += h, h => panel.LockedChanged -= h, v => EditSelected(d => d.Locked = v));
            subs.On<Action<bool>>(h => panel.SeatChanged += h, h => panel.SeatChanged -= h, v => EditSelected(d => d.Seat = v));
            subs.On<Action<bool>>(h => panel.WaterChanged += h, h => panel.WaterChanged -= h, v => EditSelected(d => d.Water = v));
            subs.On<Action>(h => panel.DuplicateRequested += h, h => panel.DuplicateRequested -= h, () => build.DuplicateSelection());
            subs.On<Action>(h => panel.DeleteRequested += h, h => panel.DeleteRequested -= h, () => build.DeleteSelection());
            subs.On<Action>(h => panel.LinkRequested += h, h => panel.LinkRequested -= h, () => build.LinkSelection());
            subs.On<Action>(h => panel.UnlinkRequested += h, h => panel.UnlinkRequested -= h, () => build.UnlinkSelection());
            subs.On<Action>(h => panel.UndoRequested += h, h => panel.UndoRequested -= h, () => build.Undo());
            subs.On<Action>(h => panel.RedoRequested += h, h => panel.RedoRequested -= h, () => build.Redo());

            // Start the controller from what the panel shows.
            build.CurrentShape = ProtoConvert.ToPrimShape(panel.Shape);
            build.CurrentMaterial = ProtoConvert.ToPrimMaterial(panel.Material);
            build.CurrentColor = panel.Color;
            build.MoveSnap = panel.SnapStep;
            build.SnapEnabled = panel.SnapEnabled;
            build.Tool = (BuildTool)(int)panel.Tool;
            panel.SetUndoRedo(build.CanUndo, build.CanRedo);
        }

        void EditSelected(Action<RefBox> change)
        {
            // From the shown state, so a change made while an earlier one awaits its echo keeps the earlier one.
            if (build == null || !build.SelectedId.HasValue || !build.TryGetShownData(build.SelectedId.Value, out var d)) return;
            var box = new RefBox { Data = d };
            change(box);
            build.SetSelectedData(box.Data);
        }

        /// <summary>Lets the inspector lambdas change one field of a struct.</summary>
        sealed class RefBox
        {
            public PrimData Data;
            public string Name { set => Data.Name = value; }
            public string Texture { set => Data.Texture = value; }
            public string Mesh { set => Data.Mesh = value; }
            public Vector3 Position { set => Data.Position = value; }
            public Quaternion Rotation { set => Data.Rotation = value; }
            public Vector3 Scale { set => Data.Scale = value; }
            public bool Solid { set => Data.Solid = value; }
            public bool Locked { set => Data.Locked = value; }
            public bool Seat { set => Data.Seat = value; }
            public bool Water { set => Data.Water = value; }
        }

        public void Welcomed(P.Welcome w)
        {
            sentUnechoed.Clear(); // a new snapshot: nothing sent before is awaited
            var limits = w.Limits;
            int maxText = limits != null && limits.MaxTextChars > 0 ? (int)limits.MaxTextChars : BuildController.DefaultMaxTextLength;
            if (build != null) build.MaxTextLength = maxText;
            if (ui != null) ui.Build.MaxFloatingTextLength = maxText;
            if (build == null) return;
            build.SetLimits(ProtoConvert.ToVector3(w.World?.BoundsMin), ProtoConvert.ToVector3(w.World?.BoundsMax),
                limits != null && limits.MinScale > 0 ? limits.MinScale : 0.01f,
                limits != null && limits.MaxScale > 0 ? limits.MaxScale : 64f);
            build.Select(null);
            RoleChanged();
        }

        /// <summary>
        /// A reconnect is about to rebuild the world: remembers the selection, so the snapshot does not lose it (a
        /// phone drops the connection whenever the file picker is open, and the object should still be selected
        /// when the player comes back to set its picture or mesh).
        /// </summary>
        public void Reconnecting()
        {
            restoreSelection = build != null && build.Enabled && build.Picks.Count > 0 ? new List<ulong>(build.Picks) : null;
        }

        /// <summary>The snapshot is in: reselects what <see cref="Reconnecting"/> remembered, of it what still exists.</summary>
        public void SnapshotComplete()
        {
            var ids = restoreSelection;
            restoreSelection = null;
            if (ids != null && build != null && build.Enabled) build.SelectPicks(ids);
        }

        public void RoleChanged()
        {
            if (build == null) return;
            build.CanBuild = Permissions.CanBuild(view.Role);
            ui?.Build.SetBuildAllowed(build.CanBuild);
            ShowSelection();
        }

        void RefreshBuildPanel()
        {
            if (ui == null || build == null) return;
            ui.Build.SetBuildAllowed(build.CanBuild);
            ui.Build.SetTool((UIBuildTool)(int)build.Tool);
            ui.Build.SetSnap(build.SnapEnabled, build.MoveSnap);
            ui.Build.SetUndoRedo(build.CanUndo, build.CanRedo);
            ShowSelection();
        }

        void ShowSelection()
        {
            if (ui == null || build == null) return;
            // The shown state: an edit waiting for the server's echo stays shown instead of snapping back.
            if (!build.SelectedId.HasValue || !build.TryGetShownData(build.SelectedId.Value, out var d))
            {
                ui.Build.ClearSelection();
                return;
            }
            ui.Build.SetLinkState(build.SelectedIds.Count, build.SelectionIsGroup, build.CanLinkSelection);
            var origin = d.EffectiveOrigin;
            ui.Build.SetSelection(new SelectedObjectInfo
            {
                Id = d.Id,
                Name = d.Name,
                Shape = ProtoConvert.ToUI(d.Shape),
                Position = d.Position,
                Rotation = d.Rotation.eulerAngles,
                Scale = d.Scale,
                Color = d.Color,
                Material = ProtoConvert.ToUI(d.Material),
                Texture = d.Texture,
                Mesh = d.Mesh,
                Solid = d.Solid,
                Locked = d.Locked,
                Seat = d.Seat,
                Water = d.Water,
                OwnerName = OwnerName(d.OwnerId),
                OriginDescription = $"Creator: {OwnerName(origin.CreatorId)}; copy: {origin.Copy}; transfer: {origin.Transfer}; modify: {origin.Modify}",
                Text = d.Text ?? "",
                Scripted = d.Scripted,
            }, build.SelectionEditable, build.SelectionDuplicable);
        }

        /// <summary>A person's name for a user id: you, someone present, or a short id.</summary>
        public string OwnerName(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return "";
            if (userId == view.UserId) return "you";
            foreach (var a in view.People.Values)
                if (a.UserId == userId) return a.Name;
            return userId.Length > 8 ? "user " + userId.Substring(0, 8) : userId;
        }

        // ---------------------------------------------------------------- controller → network

        void OnBuildCreate(PrimData d, int token)
        {
            requests.Request(new P.ClientMessage { ObjectCreate = new P.ObjectCreate { Spec = ProtoConvert.ToSpec(d) } },
                reply =>
                {
                    if (reply.BodyCase == P.ServerMessage.BodyOneofCase.ObjectCreated && reply.ObjectCreated.Object != null)
                        build?.NotifyCreated(token, reply.ObjectCreated.Object.Id);
                    else build?.NotifyCreateFailed(token, "unexpected reply " + reply.BodyCase);
                },
                error =>
                {
                    build?.NotifyCreateFailed(token, error);
                    toast(error, ToastKind.Error);
                });
        }

        // The last update sent for each object whose echo has not reached the world yet (see OnBuildUpdate).
        // The ticket of that update too: a refusal of an older update leaves it alone (AF4).
        readonly Dictionary<ulong, (int ticket, PrimData data)> sentUnechoed = new Dictionary<ulong, (int ticket, PrimData data)>();

        void OnBuildUpdate(ulong id, PrimData d)
        {
            // The controller numbered this request; its reply settles that request and the edit it carried out only.
            int ticket = build.LastUpdateTicket;
            if (!objects.TryGet(id, out var current))
            {
                sentUnechoed.Remove(id);
                build.NotifyUpdateAccepted(id, ticket);
                return;
            }
            // The world's copy shows the last update once its echo arrives; until then the update also carries what
            // differs from that update, so an undo sent before the echo is not lost.
            PrimData? pending = null;
            if (sentUnechoed.TryGetValue(id, out var sent) && !BuildMath.SameState(sent.data, current)) pending = sent.data;
            var update = ProtoConvert.ToUpdate(current, d, pending);
            sentUnechoed[id] = (ticket, d);
            requests.Request(new P.ClientMessage { ObjectUpdate = update }, reply => build?.NotifyUpdateAccepted(id, ticket), error =>
            {
                if (sentUnechoed.TryGetValue(id, out var last) && last.ticket == ticket) sentUnechoed.Remove(id);
                build?.NotifyUpdateRefused(id, ticket, error);
                toast(error, ToastKind.Error);
            });
        }

        /// <summary>
        /// The link group of an object: the server's <c>ObjectSpec.link_group</c>, kept in <see cref="PrimData.LinkGroup"/>
        /// (0 when the object is not linked).
        /// </summary>
        static ulong LinkGroupOf(PrimData d) => d.LinkGroup;

        void OnBuildLink(System.Collections.Generic.IReadOnlyList<ulong> ids)
        {
            var link = new P.ObjectLink();
            link.ObjectIds.AddRange(ids);
            requests.Request(new P.ClientMessage { ObjectLink = link }, null, error =>
            {
                build?.NotifyLinkRefused(ids);
                toast(error, ToastKind.Error);
            });
        }

        void OnBuildUnlink(ulong id)
        {
            requests.Request(new P.ClientMessage { ObjectUnlink = new P.ObjectUnlink { ObjectId = id } }, null,
                error => toast(error, ToastKind.Error));
        }

        // Undo batch of each duplicate request, by its seq: the copies the server makes carry that seq as reply_to.
        readonly Dictionary<uint, int> duplicateBatches = new Dictionary<uint, int>();

        void OnBuildDuplicate(ulong id, Vector3 offset, int batch)
        {
            var message = new P.ClientMessage { ObjectDuplicate = new P.ObjectDuplicate { ObjectId = id, Offset = ProtoConvert.ToProto(offset) } };
            // Request sets the seq before it returns, so it is known here.
            bool failed = false;
            requests.Request(message, null, error =>
            {
                // Refused or unanswered: its copies are not waited for any more.
                failed = true;
                duplicateBatches.Remove(message.Seq);
                build?.NotifyDuplicateFailed(batch, id);
                toast(error, ToastKind.Error);
            });
            if (message.Seq != 0 && !failed) duplicateBatches[message.Seq] = batch;
        }

        void OnBuildDelete(ulong id)
        {
            // The server deletes the whole group of any member it is given: fetch the scripts of all of them first.
            foreach (var member in build.MembersOf(id)) scripts.BeforeObjectDelete(member);
            requests.Request(new P.ClientMessage { ObjectDelete = new P.ObjectDelete { Id = id } }, null, error =>
            {
                build?.NotifyRefused(id, error);
                toast(error, ToastKind.Error);
            });
        }

        public void ObjectCreated(P.ObjectCreated m, uint replyTo)
        {
            if (build != null && replyTo != 0 && duplicateBatches.TryGetValue(replyTo, out int batch))
                build.NotifyDuplicated(batch, ProtoConvert.ToPrim(m.Object));
        }

        public void ObjectChanged(ulong id)
        {
            if (build != null && build.SelectedId == id && !build.IsDragging) ShowSelection();
        }

        public void Tick()
        {
            if (ui != null && !ui.HotkeysEnabled) ui.HotkeysEnabled = true;
            // Escape with a selection in build mode deselects instead of opening the menu.
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (ui != null && build != null && build.Enabled && build.SelectedId.HasValue && kb != null &&
                kb.escapeKey.wasPressedThisFrame && !ui.IsTextInputFocused && !ui.IsModalOpen)
            {
                if (build.IsDragging) build.CancelDrag();
                else build.Select(null);
                ui.HotkeysEnabled = false; // for this frame only: UIRoot updates after the session
            }
        }

        public void Dispose()
        {
            if (build != null)
            {
                build.Enabled = false;
                UnityEngine.Object.Destroy(build.gameObject);
                build = null;
            }
            buildInput?.Dispose();
            buildInput = null;
            ui?.SetBuildMode(false);
        }
    }

    /// <summary>
    /// The avatar's input with the build chords masked: while Ctrl is held in build mode, no movement
    /// and no descending, so Ctrl+D and Ctrl+Z only act on the build tools.
    /// </summary>
    public sealed class ChordMaskedInput : ILocalAvatarInput
    {
        readonly ILocalAvatarInput inner;
        readonly Func<bool> masked;

        public ChordMaskedInput(ILocalAvatarInput inner, Func<bool> masked)
        {
            this.inner = inner;
            this.masked = masked;
        }

        public ILocalAvatarInput Inner => inner;
        bool Masked => masked != null && masked();
        public Vector2 Move => Masked ? Vector2.zero : inner.Move;
        public bool Run => inner.Run;
        public bool Up => inner.Up;
        public bool Down => !Masked && inner.Down;
        public bool ConsumeJump() => inner.ConsumeJump();
        public bool ConsumeToggleFly() => inner.ConsumeToggleFly();
        public bool ConsumeToggleRunLock() => inner.ConsumeToggleRunLock();
    }

    /// <summary>
    /// The build tools' input, minus what the UI owns: digits come through the panel (UIRoot reads them
    /// and raises ToolSelected, so the tool changes exactly once), Escape is handled by the session (deselect, else close build mode, else open the menu; R7.6), and
    /// nothing reaches the tools while a modal or text field is active.
    /// </summary>
    public sealed class GatedBuildInput : IBuildInput, IDisposable
    {
        readonly IBuildInput inner;
        readonly bool owned;
        readonly Func<bool> blocked;

        public GatedBuildInput(IBuildInput inner, bool owned, Func<bool> blocked)
        {
            this.inner = inner;
            this.owned = owned;
            this.blocked = blocked;
        }

        public IBuildInput Inner => inner;

        public BuildInputFrame Poll()
        {
            var f = inner.Poll();
            const BuildKeys digits = BuildKeys.Digit1 | BuildKeys.Digit2 | BuildKeys.Digit3 | BuildKeys.Digit4 | BuildKeys.Digit5;
            f.KeysPressed &= ~digits;
            f.KeysPressed &= ~BuildKeys.Escape;
            if (blocked != null && blocked())
            {
                f.KeysPressed = BuildKeys.None;
                f.PrimaryPressed = false;
                f.Tapped = false;
                f.HasPointer = false;
            }
            return f;
        }

        public void Dispose()
        {
            if (owned && inner is IDisposable d) d.Dispose();
        }
    }
}
