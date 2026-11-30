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

        InventoryPanel inventory;
        TakeAvailability shownTake = (TakeAvailability)(-1);
        /// <summary>The last point build mode would have placed something at, while its preview showed.</summary>
        Vector3? lastPlacePoint;

        /// <summary>The inventory panel; null without a UI.</summary>
        public InventoryPanel Inventory => inventory;

        /// <summary>InventoryRequests sent so far.</summary>
        public int InventoryRequestsSent { get; private set; }

        void WireInventory()
        {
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

            if (build != null)
            {
                build.CanTake = d => InventoryRules.CanTakeObject(ProtoConvert.ToUI(Role), UserId, d.OwnerId);
                build.InventoryHasRoom = () => !inventory.IsFull;
                build.TakeRequested += id =>
                    Request(new P.ClientMessage { InventoryTake = new P.InventoryTake { ObjectId = id } }, _ => RequestInventory());
            }
        }

        void InventoryWelcomed(P.Welcome w)
        {
            if (inventory == null) return;
            // The list of the previous connection may be stale: clear it and ask again (the server does not push it on join).
            inventory.Clear();
            inventory.SetLimits(w.Limits != null ? (int)w.Limits.MaxInventoryItems : 0, w.Limits != null ? (int)w.Limits.MaxNameChars : 0);
            inventory.SetRole(ProtoConvert.ToUI(w.Role));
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

        InventoryItemInfo ToInfo(P.InventoryItem i) =>
            new InventoryItemInfo(i.Id, i.Name ?? "", i.Objects.Count, !string.IsNullOrEmpty(UserId) && i.CreatorId == UserId, i.Copy, i.Transfer, i.Modify);

        void OnInventoryPlace(ulong itemId)
        {
            var point = PlacePoint();
            Request(new P.ClientMessage { InventoryPlace = new P.InventoryPlace { ItemId = itemId, Position = ProtoConvert.ToProto(point) } }, _ => RequestInventory());
        }

        /// <summary>Where Place puts an item: the point build mode last showed, else in front of the avatar.</summary>
        Vector3 PlacePoint()
        {
            if (BuildMode && lastPlacePoint.HasValue) return lastPlacePoint.Value;
            var pos = LocalAvatar != null ? LocalAvatar.transform.position : ProtoConvert.ToVector3(Welcome?.World?.SpawnPoint);
            var fwd = LocalAvatar != null ? LocalAvatar.transform.forward : Vector3.forward;
            return InventoryRules.PointInFront(pos, fwd);
        }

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
                    TakeBlock.Scripted => TakeAvailability.Scripted,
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
            inventory?.Detach();
            inventory = null;
        }
    }
}
