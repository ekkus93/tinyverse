using System;
using System.Collections.Generic;
using Tinyverse.Avatars;
using Tinyverse.Building;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;
using BuildTool = Tinyverse.Building.BuildTool;
using UIBuildTool = Tinyverse.UI.BuildTool;

namespace Tinyverse.Bootstrap
{
    // The build-mode half of the session: BuildController ⇄ build panel ⇄ network.
    public sealed partial class WorldSession
    {
        BuildController build;
        GatedBuildInput buildInput;

        /// <summary>The build tools; null without a camera.</summary>
        public BuildController Build => build;

        public bool BuildMode => build != null && build.Enabled;

        /// <summary>Turns build mode on or off (the B key and the build button call this).</summary>
        public void SetBuildMode(bool on)
        {
            if (build == null) return;
            build.Enabled = on;
            ui?.SetBuildMode(on);
            if (on) RefreshBuildPanel();
        }

        void WireBuild()
        {
            if (camera == null) return;
            buildInput = new GatedBuildInput(options.BuildInput ?? new InputSystemBuildInput(), options.BuildInput == null,
                () => ui != null && (ui.IsModalOpen || ui.IsTextInputFocused));
            build = BuildController.Create(Objects, camera, buildInput);
            build.transform.SetParent(root.transform, false);
            build.Enabled = false;
            build.IsPointerOverUI = () => ui != null && ui.IsPointerOverUI;
            build.IsTextInputFocused = () => ui != null && (ui.IsTextInputFocused || ui.IsModalOpen);
            build.AvatarPosition = () => LocalAvatar != null ? LocalAvatar.transform.position : Vector3.zero;
            build.AvatarForward = () => LocalAvatar != null ? LocalAvatar.transform.forward : Vector3.forward;
            build.IsPlacementSurface = c => Environment.IsGround(c) || Objects.TryGetId(c, out _);
            build.CanEdit = d => Permissions.CanEdit(Role, UserId, d);
            build.CanDuplicate = d => Permissions.CanDuplicate(Role, UserId, d);
            build.CanRestoreOrigin = d => Permissions.CanRestoreOrigin(UserId, d);

            // Controller → network.
            build.CreateRequested += OnBuildCreate;
            build.UpdateRequested += OnBuildUpdate;
            build.DeleteRequested += OnBuildDelete;
            build.GuardedDeleteRequested += OnBuildGuardedDelete;
            build.LinkRequested += OnBuildLink;
            build.UnlinkRequested += OnBuildUnlink;
            build.DuplicateRequested += OnBuildDuplicate;
            build.LinkGroupOf = LinkGroupOf;
            build.Refused += msg => Toast(msg, ToastKind.Warning);
            // Undoing the deletion of a scripted object gives the script back (its stored data is lost).
            build.ScriptSource = KnownScriptSource;
            build.ScriptRestoreRequested += RestoreScript;

            if (ui == null) return;
            var panel = ui.Build;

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
            UIOn<Action>(h => ui.BuildModeToggled += h, h => ui.BuildModeToggled -= h, () => SetBuildMode(!BuildMode));
            UIOn<Action<ShapeKind>>(h => panel.ShapeSelected += h, h => panel.ShapeSelected -= h,
                s => build.CurrentShape = ProtoConvert.ToPrimShape(s));
            UIOn<Action<UIBuildTool>>(h => panel.ToolSelected += h, h => panel.ToolSelected -= h, t => build.Tool = (BuildTool)(int)t);
            UIOn<Action<bool, float>>(h => panel.SnapChanged += h, h => panel.SnapChanged -= h, (on, step) =>
            {
                build.MoveSnap = step;
                build.ScaleSnap = Mathf.Min(step, 1f);
                build.SnapEnabled = on;
            });
            UIOn<Action<Color>>(h => panel.ColorChanged += h, h => panel.ColorChanged -= h, c => build.CurrentColor = c);
            UIOn<Action<Color>>(h => panel.ColorCommitted += h, h => panel.ColorCommitted -= h, c =>
            {
                build.CurrentColor = c;
                if (build.SelectionEditable) build.ApplyColorToSelection();
            });
            UIOn<Action<MaterialKind>>(h => panel.MaterialSelected += h, h => panel.MaterialSelected -= h, m =>
            {
                build.CurrentMaterial = ProtoConvert.ToPrimMaterial(m);
                if (build.SelectionEditable) build.ApplyMaterialToSelection();
            });
            UIOn<Action<string>>(h => panel.NameChanged += h, h => panel.NameChanged -= h, n => EditSelected(d => d.Name = n));
            UIOn<Action<string>>(h => panel.FloatingTextChanged += h, h => panel.FloatingTextChanged -= h, t => build.SetSelectedText(t));
            UIOn<Action<string>>(h => panel.TextureChanged += h, h => panel.TextureChanged -= h, t => EditSelected(d => d.Texture = t));
            UIOn<Action<string, string>>(h => panel.ImageUploadRequested += h, h => panel.ImageUploadRequested -= h, (path, name) => UploadImage(path, name, panel));
            UIOn<Action<Vector3>>(h => panel.PositionChanged += h, h => panel.PositionChanged -= h, v => EditSelected(d => d.Position = v));
            UIOn<Action<Vector3>>(h => panel.RotationChanged += h, h => panel.RotationChanged -= h, v => EditSelected(d => d.Rotation = Quaternion.Euler(v)));
            UIOn<Action<Vector3>>(h => panel.ScaleChanged += h, h => panel.ScaleChanged -= h, v => EditSelected(d => d.Scale = v));
            UIOn<Action<bool>>(h => panel.SolidChanged += h, h => panel.SolidChanged -= h, v => EditSelected(d => d.Solid = v));
            UIOn<Action<bool>>(h => panel.LockedChanged += h, h => panel.LockedChanged -= h, v => EditSelected(d => d.Locked = v));
            UIOn<Action<bool>>(h => panel.SeatChanged += h, h => panel.SeatChanged -= h, v => EditSelected(d => d.Seat = v));
            UIOn<Action<bool>>(h => panel.WaterChanged += h, h => panel.WaterChanged -= h, v => EditSelected(d => d.Water = v));
            UIOn<Action>(h => panel.DuplicateRequested += h, h => panel.DuplicateRequested -= h, () => build.DuplicateSelection());
            UIOn<Action>(h => panel.DeleteRequested += h, h => panel.DeleteRequested -= h, () => build.DeleteSelection());
            UIOn<Action>(h => panel.LinkRequested += h, h => panel.LinkRequested -= h, () => build.LinkSelection());
            UIOn<Action>(h => panel.UnlinkRequested += h, h => panel.UnlinkRequested -= h, () => build.UnlinkSelection());
            UIOn<Action>(h => panel.UndoRequested += h, h => panel.UndoRequested -= h, () => build.Undo());
            UIOn<Action>(h => panel.RedoRequested += h, h => panel.RedoRequested -= h, () => build.Redo());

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
            public Vector3 Position { set => Data.Position = value; }
            public Quaternion Rotation { set => Data.Rotation = value; }
            public Vector3 Scale { set => Data.Scale = value; }
            public bool Solid { set => Data.Solid = value; }
            public bool Locked { set => Data.Locked = value; }
            public bool Seat { set => Data.Seat = value; }
            public bool Water { set => Data.Water = value; }
        }

        void BuildWelcomed(P.Welcome w)
        {
            if (build == null) return;
            var limits = w.Limits;
            build.SetLimits(ProtoConvert.ToVector3(w.World?.BoundsMin), ProtoConvert.ToVector3(w.World?.BoundsMax),
                limits != null && limits.MinScale > 0 ? limits.MinScale : 0.01f,
                limits != null && limits.MaxScale > 0 ? limits.MaxScale : 64f);
            build.Select(null);
            BuildRoleChanged();
        }

        void BuildRoleChanged()
        {
            if (build == null) return;
            build.CanBuild = Permissions.CanBuild(Role);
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
            if (userId == UserId) return "you";
            foreach (var a in people.Values)
                if (a.UserId == userId) return a.Name;
            return userId.Length > 8 ? "user " + userId.Substring(0, 8) : userId;
        }

        // ---------------------------------------------------------------- controller → network

        void OnBuildCreate(PrimData d, int token)
        {
            Request(new P.ClientMessage { ObjectCreate = new P.ObjectCreate { Spec = ProtoConvert.ToSpec(d) } },
                reply =>
                {
                    if (reply.BodyCase == P.ServerMessage.BodyOneofCase.ObjectCreated && reply.ObjectCreated.Object != null)
                        build?.NotifyCreated(token, reply.ObjectCreated.Object.Id);
                    else build?.NotifyCreateFailed(token, "unexpected reply " + reply.BodyCase);
                },
                error =>
                {
                    build?.NotifyCreateFailed(token, error);
                    Toast(error, ToastKind.Error);
                });
        }

        void OnBuildUpdate(ulong id, PrimData d)
        {
            if (!Objects.TryGet(id, out var current)) return;
            var update = ProtoConvert.ToUpdate(current, d);
            Request(new P.ClientMessage { ObjectUpdate = update }, null, error =>
            {
                build?.NotifyRefused(id, error);
                Toast(error, ToastKind.Error);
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
            Request(new P.ClientMessage { ObjectLink = link }, null, error =>
            {
                build?.NotifyLinkRefused(ids);
                Toast(error, ToastKind.Error);
            });
        }

        void OnBuildUnlink(ulong id)
        {
            Request(new P.ClientMessage { ObjectUnlink = new P.ObjectUnlink { ObjectId = id } }, null,
                error => Toast(error, ToastKind.Error));
        }

        // Undo batch of each duplicate request, by its seq: the copies the server makes carry that seq as reply_to.
        readonly Dictionary<uint, int> duplicateBatches = new Dictionary<uint, int>();

        void OnBuildDuplicate(ulong id, Vector3 offset, int batch)
        {
            var message = new P.ClientMessage { ObjectDuplicate = new P.ObjectDuplicate { ObjectId = id, Offset = ProtoConvert.ToProto(offset) } };
            // Request sets the seq before it returns, so it is known here.
            Request(message, null, error => Toast(error, ToastKind.Error));
            if (message.Seq != 0) duplicateBatches[message.Seq] = batch;
        }

        void OnBuildDelete(ulong id)
        {
            // The server deletes the whole group of any member it is given: fetch the scripts of all of them first.
            foreach (var member in build.MembersOf(id)) BeforeObjectDelete(member);
            Request(new P.ClientMessage { ObjectDelete = new P.ObjectDelete { Id = id } }, null, error =>
            {
                build?.NotifyRefused(id, error);
                Toast(error, ToastKind.Error);
            });
        }

        /// <summary>
        /// Undo of a create or duplicate, redo of a delete: removes exactly the recorded members, or nothing. An
        /// ordinary ObjectDelete is never the fallback: it would delete whatever group the object is in now, and a
        /// server without the guard answers BAD_REQUEST and deletes nothing.
        /// </summary>
        void OnBuildGuardedDelete(ulong anchor, System.Collections.Generic.IReadOnlyList<ulong> expected)
        {
            foreach (var member in expected) BeforeObjectDelete(member);
            var guarded = new P.ObjectDeleteGuarded { Id = anchor };
            guarded.ExpectedIds.AddRange(expected);
            Request(new P.ClientMessage { ObjectDeleteGuarded = guarded }, null,
                error => build?.NotifyGuardedDeleteRefused(anchor, error), GuardedDeleteError);
        }

        static string GuardedDeleteError(P.ErrorCode code, string message)
        {
            if (code == P.ErrorCode.InvalidArgument && message != null && message.Contains("changed"))
                return "Can't undo or redo this: the objects' link group changed since (someone linked or unlinked them). Nothing was deleted.";
            if (code == P.ErrorCode.BadRequest)
                return "This server is too old to undo or redo a creation or deletion safely, so nothing was deleted. Ask its owner to update it.";
            return "Nothing was deleted: " + ErrorText.Describe(code, message);
        }

        void BuildObjectCreated(P.ObjectCreated m, uint replyTo)
        {
            if (build != null && replyTo != 0 && duplicateBatches.TryGetValue(replyTo, out int batch))
                build.NotifyDuplicated(batch, ProtoConvert.ToPrim(m.Object));
        }

        void BuildObjectChanged(ulong id)
        {
            if (build != null && build.SelectedId == id && !build.IsDragging) ShowSelection();
        }

        void BuildObjectRemoved(ulong id) { }

        void BuildTick(float dt)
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
            demoBuild?.Tick(dt);
        }

        void BuildDispose()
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
