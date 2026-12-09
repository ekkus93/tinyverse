using System;
using System.Collections.Generic;
using System.Linq;
using Tinyverse.Building;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The inventory (SPEC 19.3): the panel, the Take action in build mode, and the messages that feed them. Only
    /// exists with a UI. What avatars wear (SPEC 19.5) is the session's, with the avatars.
    /// </summary>
    internal sealed class InventoryGlue
    {
        /// <summary>The key that opens and closes the inventory panel.</summary>
        public const Key InventoryKey = Key.I;

        readonly TinyverseConnection conn;
        readonly UIRoot ui;
        readonly ISessionView view;
        readonly SessionRequests requests;
        readonly Action<string, ToastKind> toast;
        readonly BuildController build;
        InventoryPanel panel;
        TakeAvailability shownTake = (TakeAvailability)(-1);
        /// <summary>The last point build mode would have placed something at, while its preview showed.</summary>
        Vector3? lastPlacePoint;

        /// <summary>The inventory panel.</summary>
        public InventoryPanel Panel => panel;

        /// <summary>InventoryRequests sent so far.</summary>
        public int RequestsSent { get; private set; }

        public InventoryGlue(TinyverseConnection conn, UIRoot ui, ISessionView view, SessionRequests requests, Subscriptions subs,
            Action<string, ToastKind> toast, BuildController build)
        {
            this.conn = conn;
            this.ui = ui;
            this.view = view;
            this.requests = requests;
            this.toast = toast;
            this.build = build;
            panel = InventoryPanel.Create(ui);
            panel.SetRole(ProtoConvert.ToUI(view.Role));

            subs.On<System.Action<P.InventoryList, uint>>(h => conn.InventoryList += h, h => conn.InventoryList -= h, (m, _) => OnInventoryList(m));
            subs.On<System.Action<P.InventoryUpdated, uint>>(h => conn.InventoryUpdated += h, h => conn.InventoryUpdated -= h, (m, _) => OnInventoryUpdated(m));
            subs.On<System.Action<P.InventoryRemoved, uint>>(h => conn.InventoryRemoved += h, h => conn.InventoryRemoved -= h, (m, _) => panel.Remove(m.ItemId));

            panel.RefreshRequested += RequestList;
            panel.PlaceRequested += OnInventoryPlace;
            panel.RenameRequested += (id, name) =>
                requests.Request(new P.ClientMessage { InventoryRename = new P.InventoryRename { ItemId = id, Name = name } }, _ => RequestList());
            panel.DeleteRequested += id =>
                requests.Request(new P.ClientMessage { InventoryDelete = new P.InventoryDelete { ItemId = id } }, _ => RequestList());
            panel.PeopleProvider = () => view.People.Values.Select(a => ProtoConvert.ToPerson(a, view.OwnAvatarId));
            panel.GiveRequested += (id, avatar) =>
                requests.Request(new P.ClientMessage { InventoryGive = new P.InventoryGive { ItemId = id, AvatarId = avatar } }, _ => RequestList());
            panel.FlagsRequested += (id, copy, transfer, modify) =>
                requests.Request(new P.ClientMessage { InventorySetFlags = new P.InventorySetFlags { ItemId = id, Copy = copy, Transfer = transfer, Modify = modify } }, _ => RequestList());
            panel.TakeRequested += () => build?.TakeSelection();
            panel.ScriptRequested += (id, member) =>
                requests.Request(new P.ClientMessage { InventoryScriptGet = new P.InventoryScriptGet { ItemId = id, Member = member } },
                    r => { if (r.InventoryScript != null) panel.SetScriptSource(id, member, r.InventoryScript.Source); },
                    text => { panel.CancelScript(); toast(text, ToastKind.Error); });
            panel.ScriptSaveRequested += (id, member, source) =>
                requests.Request(new P.ClientMessage { InventoryScriptSet = new P.InventoryScriptSet { ItemId = id, Member = member, Source = source ?? "" } },
                    _ => { panel.ScriptSaved(id); RequestList(); },
                    text => { panel.ScriptFailed(id, text); toast(text, ToastKind.Error); });
            panel.RunWhileWornRequested += (id, on) =>
                requests.Request(new P.ClientMessage { InventoryRunWhileWornSet = new P.InventoryRunWhileWornSet { ItemId = id, RunWhileWorn = on } }, null,
                    text => { toast(text, ToastKind.Error); RequestList(); });
            panel.WearRequested += (id, point) =>
                requests.Request(new P.ClientMessage { InventoryWear = new P.InventoryWear { ItemId = id, Point = ProtoConvert.ToProto(point) } }, null);
            panel.TakeOffRequested += id =>
                requests.Request(new P.ClientMessage { InventoryTakeOff = new P.InventoryTakeOff { ItemId = id } }, null);
            panel.FitRequested += (id, pos, rot, scale) =>
                requests.Request(new P.ClientMessage
                {
                    InventoryFit = new P.InventoryFit { ItemId = id, Position = ProtoConvert.ToProto(pos), Rotation = ProtoConvert.ToProto(rot), Scale = ProtoConvert.ToProto(scale) },
                }, null);

            if (build != null)
            {
                build.CanTake = d => InventoryRules.CanTakeObject(ProtoConvert.ToUI(view.Role), view.UserId, d.OwnerId);
                build.InventoryHasRoom = () => !panel.IsFull;
                build.TakeRequested += id =>
                    requests.Request(new P.ClientMessage { InventoryTake = new P.InventoryTake { ObjectId = id } }, _ => RequestList(),
                        text => toast(text, ToastKind.Error), TakeRefusal);
            }
        }

        /// <summary>A refused take: the server's explanation for an invalid group ("unlink it and take each item separately"), not the generic text for the code.</summary>
        public static string TakeRefusal(P.ErrorCode code, string serverMessage) =>
            code == P.ErrorCode.InvalidArgument && !string.IsNullOrWhiteSpace(serverMessage)
                ? char.ToUpperInvariant(serverMessage.Trim()[0]) + serverMessage.Trim().Substring(1) + "."
                : ErrorText.Describe(code, serverMessage);

        public void Welcomed(P.Welcome w)
        {
            // The list of the previous connection may be stale: clear it and ask again (the server does not push it on join).
            panel.Clear();
            panel.SetLimits(w.Limits != null ? (int)w.Limits.MaxInventoryItems : 0, w.Limits != null ? (int)w.Limits.MaxNameChars : 0);
            panel.SetWornLimit(w.Limits != null ? (int)w.Limits.MaxWornItems : 0);
            panel.SetRole(ProtoConvert.ToUI(w.Role));
            panel.SetWornScripts(w.World == null || w.World.WornScripts);
            panel.SetMaxScriptBytes(w.Limits != null ? (int)System.Math.Min(w.Limits.MaxScriptBytes, int.MaxValue) : 0);
            lastPlacePoint = null;
            RequestList();
        }

        /// <summary>Asks for the list: when the panel opens, after a change, and after every Welcome.</summary>
        void RequestList()
        {
            if (conn.RequestInventory() != 0) RequestsSent++;
        }

        void OnInventoryList(P.InventoryList m)
        {
            var items = new List<InventoryItemInfo>();
            foreach (var i in m.Items) items.Add(ToInfo(i));
            panel?.SetItems(items);
        }

        void OnInventoryUpdated(P.InventoryUpdated m)
        {
            if (m.Item != null) panel?.AddOrUpdate(ToInfo(m.Item));
        }

        InventoryItemInfo ToInfo(P.InventoryItem i)
        {
            var info = new InventoryItemInfo(i.Id, i.Name ?? "", i.Objects.Count, !string.IsNullOrEmpty(view.UserId) && i.CreatorId == view.UserId, i.Copy, i.Transfer, i.Modify,
                ProtoConvert.ToWearPoint(i.WornAt), ProtoConvert.ToVector3(i.FitPosition), ProtoConvert.ToQuaternion(i.FitRotation),
                i.FitScale == null ? Vector3.one : ProtoConvert.ToVector3(i.FitScale));
            info.HasScript = i.HasScript;
            info.RunWhileWorn = i.RunWhileWorn;
            info.Touchable = i.Touchable;
            info.ScriptedMembers = i.ScriptedMembers.ToArray();
            info.TouchableMembers = i.TouchableMembers.ToArray();
            info.BottomOffset = BottomOffsetOf(i.Objects);
            return info;
        }

        /// <summary>The lowest point of any of the specs, relative to the item's origin (0 for an item with none).</summary>
        static float BottomOffsetOf(IReadOnlyList<P.ObjectSpec> specs)
        {
            if (specs == null || specs.Count == 0) return 0f;
            float lowest = float.PositiveInfinity;
            foreach (var s in specs)
            {
                var shape = ProtoConvert.ToPrimShape(s.Shape);
                float bottom = ProtoConvert.ToVector3(s.Position).y
                    + BuildMath.BottomOffset(shape, ProtoConvert.ToVector3(s.Scale), ProtoConvert.ToQuaternion(s.Rotation));
                lowest = Mathf.Min(lowest, bottom);
            }
            return lowest;
        }

        void OnInventoryPlace(ulong itemId)
        {
            var point = PlacePoint();
            // The item's bottom rests on the ground at the point, not its origin.
            if (panel.Model.TryGet(itemId, out var item)) point.y -= item.BottomOffset;
            requests.Request(new P.ClientMessage { InventoryPlace = new P.InventoryPlace { ItemId = itemId, Position = ProtoConvert.ToProto(point) } }, _ => RequestList());
        }

        /// <summary>
        /// Where Place puts an item: the point build mode last showed, else in front of the avatar, moved down to
        /// the ground (or whatever surface is below it). The build preview can float in the air, so it is not
        /// used as it is.
        /// </summary>
        Vector3 PlacePoint()
        {
            if (build != null && build.Enabled && lastPlacePoint.HasValue) return GroundUnder(lastPlacePoint.Value);
            var pos = view.LocalAvatar != null ? view.LocalAvatar.transform.position : ProtoConvert.ToVector3(view.Welcome?.World?.SpawnPoint);
            var fwd = view.LocalAvatar != null ? view.LocalAvatar.transform.forward : Vector3.forward;
            return GroundUnder(InventoryRules.PointInFront(pos, fwd));
        }

        /// <summary>The ground or surface straight below a point; the point itself when there is none.</summary>
        Vector3 GroundUnder(Vector3 point) => build != null && build.TryGroundBelow(point, out var ground) ? ground : point;

        public void Tick()
        {
            if (build != null)
            {
                if (build.Enabled && build.PreviewVisible && build.PreviewValid) lastPlacePoint = build.PreviewData.Position;
                if (!build.Enabled) lastPlacePoint = null;
                var block = build.SelectionTakeBlock;
                var state = block switch
                {
                    TakeBlock.None => TakeAvailability.Available,
                    TakeBlock.NotYours => TakeAvailability.NotYours,
                    TakeBlock.InventoryFull => TakeAvailability.InventoryFull,
                    _ => TakeAvailability.NothingSelected,
                };
                if (state != shownTake)
                {
                    shownTake = state;
                    panel.SetTake(state);
                }
            }
            var role = ProtoConvert.ToUI(view.Role);
            if (panel.LocalRole != role) panel.SetRole(role);

            var kb = Keyboard.current;
            if (kb == null || ui == null || ui.Screen != UIScreen.Hud) return;
            if (kb.iKey.wasPressedThisFrame && !ui.IsTextInputFocused && !ui.IsModalOpen &&
                !kb.ctrlKey.isPressed && !kb.altKey.isPressed)
                panel.Toggle();
            // Escape closes the panel before it opens the menu.
            if (kb.escapeKey.wasPressedThisFrame && panel.IsVisible && !ui.IsTextInputFocused && !ui.IsModalOpen)
            {
                panel.Hide();
                ui.HotkeysEnabled = false; // for this frame only: UIRoot updates after the session
            }
        }

        public void Dispose()
        {
            panel?.Detach();
            panel = null;
        }
    }
}
