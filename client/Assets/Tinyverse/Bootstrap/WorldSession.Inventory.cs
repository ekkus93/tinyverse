using System.Collections.Generic;
using System.Linq;
using Tinyverse.Building;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    // The inventory (SPEC 19.3): the panel, the Take action in build mode, and the messages that feed them.
    public sealed partial class WorldSession
    {
        /// <summary>The key that opens and closes the inventory panel.</summary>
        public const Key InventoryKey = Key.I;

        BuildController build => buildGlue.Controller;

        InventoryPanel inventory;
        TakeAvailability shownTake = (TakeAvailability)(-1);
        /// <summary>The last point build mode would have placed something at, while its preview showed.</summary>
        Vector3? lastPlacePoint;

        /// <summary>The inventory panel; null without a UI.</summary>
        public InventoryPanel Inventory => inventory;

        /// <summary>InventoryRequests sent so far.</summary>
        public int InventoryRequestsSent { get; private set; }

        /// <summary>What every avatar wears and the shapes drawn for it (SPEC 19.5).</summary>
        public WornAvatars Worn { get; } = new WornAvatars();

        void WireInventory()
        {
            Worn.Resolve = id => id == OwnAvatarId
                ? (LocalAvatar != null ? LocalAvatar.Attachments : null)
                : (remotes.TryGetValue(id, out var r) && r != null ? r.Attachments : null);
            On<System.Action<P.AvatarWorn, uint>>(h => conn.AvatarWorn += h, h => conn.AvatarWorn -= h, (m, _) => Worn.Set(m.AvatarId, m.Items));
            // The owner's own list also follows what the inventory says, as the brief asks; both agree.
            On<System.Action<P.InventoryUpdated, uint>>(h => conn.InventoryUpdated += h, h => conn.InventoryUpdated -= h, (m, _) =>
            {
                if (OwnAvatarId != 0 && m.Item != null) Worn.Update(OwnAvatarId, m.Item);
            });
            On<System.Action<P.InventoryRemoved, uint>>(h => conn.InventoryRemoved += h, h => conn.InventoryRemoved -= h, (m, _) =>
            {
                if (OwnAvatarId != 0) Worn.RemoveItem(OwnAvatarId, m.ItemId);
            });

            if (ui == null) return;
            inventory = InventoryPanel.Create(ui);
            inventory.SetRole(ProtoConvert.ToUI(Role));

            On<System.Action<P.InventoryList, uint>>(h => conn.InventoryList += h, h => conn.InventoryList -= h, (m, _) => OnInventoryList(m));
            On<System.Action<P.InventoryUpdated, uint>>(h => conn.InventoryUpdated += h, h => conn.InventoryUpdated -= h, (m, _) => OnInventoryUpdated(m));
            On<System.Action<P.InventoryRemoved, uint>>(h => conn.InventoryRemoved += h, h => conn.InventoryRemoved -= h, (m, _) => inventory.Remove(m.ItemId));

            inventory.RefreshRequested += RequestInventory;
            inventory.PlaceRequested += OnInventoryPlace;
            inventory.RenameRequested += (id, name) =>
                Request(new P.ClientMessage { InventoryRename = new P.InventoryRename { ItemId = id, Name = name } }, _ => RequestInventory());
            inventory.DeleteRequested += id =>
                Request(new P.ClientMessage { InventoryDelete = new P.InventoryDelete { ItemId = id } }, _ => RequestInventory());
            inventory.PeopleProvider = () => people.Values.Select(a => ProtoConvert.ToPerson(a, OwnAvatarId));
            inventory.GiveRequested += (id, avatar) =>
                Request(new P.ClientMessage { InventoryGive = new P.InventoryGive { ItemId = id, AvatarId = avatar } }, _ => RequestInventory());
            inventory.FlagsRequested += (id, copy, transfer, modify) =>
                Request(new P.ClientMessage { InventorySetFlags = new P.InventorySetFlags { ItemId = id, Copy = copy, Transfer = transfer, Modify = modify } }, _ => RequestInventory());
            inventory.TakeRequested += () => build?.TakeSelection();
            inventory.ScriptRequested += (id, member) =>
                Request(new P.ClientMessage { InventoryScriptGet = new P.InventoryScriptGet { ItemId = id, Member = member } },
                    r => { if (r.InventoryScript != null) inventory.SetScriptSource(id, member, r.InventoryScript.Source); },
                    text => { inventory.CancelScript(); Toast(text, ToastKind.Error); });
            inventory.ScriptSaveRequested += (id, member, source) =>
                Request(new P.ClientMessage { InventoryScriptSet = new P.InventoryScriptSet { ItemId = id, Member = member, Source = source ?? "" } },
                    _ => { inventory.ScriptSaved(id); RequestInventory(); },
                    text => { inventory.ScriptFailed(id, text); Toast(text, ToastKind.Error); });
            inventory.RunWhileWornRequested += (id, on) =>
                Request(new P.ClientMessage { InventoryRunWhileWornSet = new P.InventoryRunWhileWornSet { ItemId = id, RunWhileWorn = on } }, null,
                    text => { Toast(text, ToastKind.Error); RequestInventory(); });
            inventory.WearRequested += (id, point) =>
                Request(new P.ClientMessage { InventoryWear = new P.InventoryWear { ItemId = id, Point = ProtoConvert.ToProto(point) } }, null);
            inventory.TakeOffRequested += id =>
                Request(new P.ClientMessage { InventoryTakeOff = new P.InventoryTakeOff { ItemId = id } }, null);
            inventory.FitRequested += (id, pos, rot, scale) =>
                Request(new P.ClientMessage
                {
                    InventoryFit = new P.InventoryFit { ItemId = id, Position = ProtoConvert.ToProto(pos), Rotation = ProtoConvert.ToProto(rot), Scale = ProtoConvert.ToProto(scale) },
                }, null);

            if (build != null)
            {
                build.CanTake = d => InventoryRules.CanTakeObject(ProtoConvert.ToUI(Role), UserId, d.OwnerId);
                build.InventoryHasRoom = () => !inventory.IsFull;
                build.TakeRequested += id =>
                    Request(new P.ClientMessage { InventoryTake = new P.InventoryTake { ObjectId = id } }, _ => RequestInventory(),
                        text => Toast(text, ToastKind.Error), TakeRefusal);
            }
        }

        /// <summary>A refused take: the server's explanation for an invalid group ("unlink it and take each item separately"), not the generic text for the code.</summary>
        public static string TakeRefusal(P.ErrorCode code, string serverMessage) =>
            code == P.ErrorCode.InvalidArgument && !string.IsNullOrWhiteSpace(serverMessage)
                ? char.ToUpperInvariant(serverMessage.Trim()[0]) + serverMessage.Trim().Substring(1) + "."
                : ErrorText.Describe(code, serverMessage);

        /// <summary>A new Welcome: the previous connection's avatars are gone; the own avatar's worn list comes with the Welcome.</summary>
        void WornWelcomed(P.Welcome w) => Worn.Set(w.AvatarId, w.Avatar?.Worn);

        /// <summary>An avatar joined, or was in the snapshot: draw what it wears.</summary>
        void WornJoined(P.AvatarInfo a) => Worn.Set(a.Id, a.Worn);

        void InventoryWelcomed(P.Welcome w)
        {
            WornWelcomed(w);
            if (inventory == null) return;
            // The list of the previous connection may be stale: clear it and ask again (the server does not push it on join).
            inventory.Clear();
            inventory.SetLimits(w.Limits != null ? (int)w.Limits.MaxInventoryItems : 0, w.Limits != null ? (int)w.Limits.MaxNameChars : 0);
            inventory.SetWornLimit(w.Limits != null ? (int)w.Limits.MaxWornItems : 0);
            inventory.SetRole(ProtoConvert.ToUI(w.Role));
            inventory.SetWornScripts(w.World == null || w.World.WornScripts);
            inventory.SetMaxScriptBytes(w.Limits != null ? (int)System.Math.Min(w.Limits.MaxScriptBytes, int.MaxValue) : 0);
            lastPlacePoint = null;
            RequestInventory();
        }

        /// <summary>Asks for the list: when the panel opens, after a change, and after every Welcome.</summary>
        void RequestInventory()
        {
            if (conn.RequestInventory() != 0) InventoryRequestsSent++;
        }

        void OnInventoryList(P.InventoryList m)
        {
            var items = new List<InventoryItemInfo>();
            foreach (var i in m.Items) items.Add(ToInfo(i));
            inventory?.SetItems(items);
        }

        void OnInventoryUpdated(P.InventoryUpdated m)
        {
            if (m.Item != null) inventory?.AddOrUpdate(ToInfo(m.Item));
        }

        InventoryItemInfo ToInfo(P.InventoryItem i)
        {
            var info = new InventoryItemInfo(i.Id, i.Name ?? "", i.Objects.Count, !string.IsNullOrEmpty(UserId) && i.CreatorId == UserId, i.Copy, i.Transfer, i.Modify,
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
            if (inventory.Model.TryGet(itemId, out var item)) point.y -= item.BottomOffset;
            Request(new P.ClientMessage { InventoryPlace = new P.InventoryPlace { ItemId = itemId, Position = ProtoConvert.ToProto(point) } }, _ => RequestInventory());
        }

        /// <summary>
        /// Where Place puts an item: the point build mode last showed, else in front of the avatar, moved down to
        /// the ground (or whatever surface is below it). The build preview can float in the air, so it is not
        /// used as it is.
        /// </summary>
        Vector3 PlacePoint()
        {
            if (BuildMode && lastPlacePoint.HasValue) return GroundUnder(lastPlacePoint.Value);
            var pos = LocalAvatar != null ? LocalAvatar.transform.position : ProtoConvert.ToVector3(Welcome?.World?.SpawnPoint);
            var fwd = LocalAvatar != null ? LocalAvatar.transform.forward : Vector3.forward;
            return GroundUnder(InventoryRules.PointInFront(pos, fwd));
        }

        /// <summary>The ground or surface straight below a point; the point itself when there is none.</summary>
        Vector3 GroundUnder(Vector3 point) => build != null && build.TryGroundBelow(point, out var ground) ? ground : point;

        void InventoryTick()
        {
            if (inventory == null) return;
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
                    inventory.SetTake(state);
                }
            }
            var role = ProtoConvert.ToUI(Role);
            if (inventory.LocalRole != role) inventory.SetRole(role);

            var kb = Keyboard.current;
            if (kb == null || ui == null || ui.Screen != UIScreen.Hud) return;
            if (kb.iKey.wasPressedThisFrame && !ui.IsTextInputFocused && !ui.IsModalOpen &&
                !kb.ctrlKey.isPressed && !kb.altKey.isPressed)
                inventory.Toggle();
            // Escape closes the inventory before it opens the menu.
            if (kb.escapeKey.wasPressedThisFrame && inventory.IsVisible && !ui.IsTextInputFocused && !ui.IsModalOpen)
            {
                inventory.Hide();
                ui.HotkeysEnabled = false; // for this frame only: UIRoot updates after the session
            }
        }

        void InventoryDispose()
        {
            Worn.Clear();
            inventory?.Detach();
            inventory = null;
        }
    }
}
