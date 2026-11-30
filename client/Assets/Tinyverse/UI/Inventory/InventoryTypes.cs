using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Tinyverse.UI
{
    /// <summary>One item of the user's inventory as the panel shows it.</summary>
    public struct InventoryItemInfo
    {
        public ulong Id;
        public string Name;
        /// <summary>How many objects the item holds.</summary>
        public int ObjectCount;

        public InventoryItemInfo(ulong id, string name, int objectCount)
        {
            Id = id;
            Name = name;
            ObjectCount = objectCount;
        }
    }

    /// <summary>Whether Take is available, or why not; the panel shows <see cref="InventoryRules.TakeText"/> for it.</summary>
    public enum TakeAvailability { Available, NothingSelected, NotYours, Scripted, InventoryFull }

    /// <summary>The list of items, kept in display order: by name (ignoring case), then by id.</summary>
    public sealed class InventoryModel
    {
        readonly Dictionary<ulong, InventoryItemInfo> _items = new Dictionary<ulong, InventoryItemInfo>();

        public int Count => _items.Count;

        public bool TryGet(ulong id, out InventoryItemInfo item) => _items.TryGetValue(id, out item);

        /// <summary>Replaces everything (the answer to an InventoryRequest).</summary>
        public void SetItems(IEnumerable<InventoryItemInfo> items)
        {
            _items.Clear();
            if (items == null) return;
            foreach (var i in items) _items[i.Id] = i;
        }

        /// <summary>Adds an item, or replaces the one with the same id (a take, a rename).</summary>
        public void AddOrUpdate(InventoryItemInfo item) => _items[item.Id] = item;

        public bool Remove(ulong id) => _items.Remove(id);

        public void Clear() => _items.Clear();

        public List<InventoryItemInfo> Sorted()
        {
            var list = new List<InventoryItemInfo>(_items.Values);
            list.Sort((a, b) =>
            {
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Id.CompareTo(b.Id);
            });
            return list;
        }
    }

    /// <summary>The pure rules and texts of the inventory UI.</summary>
    public static class InventoryRules
    {
        public const float PlaceDistance = 2f;

        /// <summary>"3 objects", "1 object".</summary>
        public static string ObjectsText(int count) =>
            count == 1 ? "1 object" : count.ToString(CultureInfo.InvariantCulture) + " objects";

        /// <summary>"5 / 200 items"; just "5 items" while the server has announced no limit (max 0).</summary>
        public static string CountText(int count, int max) =>
            max > 0
                ? count.ToString(CultureInfo.InvariantCulture) + " / " + max.ToString(CultureInfo.InvariantCulture) + " items"
                : count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " item" : " items");

        public static bool IsFull(int count, int max) => max > 0 && count >= max;

        /// <summary>Placing makes objects, which takes the builder role (a visitor may not build).</summary>
        public static bool CanPlace(Role role) => role != Role.Visitor;

        /// <summary>Whether the user may take an object: the one who made it, or a world owner.</summary>
        public static bool CanTakeObject(Role role, string localUserId, string creatorId) =>
            role == Role.Owner || (!string.IsNullOrEmpty(localUserId) && localUserId == creatorId);

        /// <summary>Take is available when something is selected, it is the user's (or the user owns the world), has no script and there is room.</summary>
        public static TakeAvailability TakeState(bool hasSelection, bool mayTake, bool scripted, bool full)
        {
            if (!hasSelection) return TakeAvailability.NothingSelected;
            if (!mayTake) return TakeAvailability.NotYours;
            if (scripted) return TakeAvailability.Scripted;
            if (full) return TakeAvailability.InventoryFull;
            return TakeAvailability.Available;
        }

        public static string TakeText(TakeAvailability a) => a switch
        {
            TakeAvailability.NothingSelected => "Select an object to take.",
            TakeAvailability.NotYours => "Only its creator or a world owner can take this.",
            TakeAvailability.Scripted => "Objects with a script can't be taken yet.",
            TakeAvailability.InventoryFull => "Your inventory is full. Delete an item first.",
            _ => "Move the selection, with its group, into your inventory.",
        };

        /// <summary>A name to send for a rename: trimmed and cut to the limit; null when it is empty or unchanged.</summary>
        public static string RenameTo(string current, string typed, int maxChars)
        {
            string n = (typed ?? "").Trim();
            if (maxChars > 0 && n.Length > maxChars) n = n.Substring(0, maxChars);
            return n.Length == 0 || n == current ? null : n;
        }

        /// <summary>A point in front of the avatar, at its own height, for placing when build mode has none.</summary>
        public static Vector3 PointInFront(Vector3 avatarPosition, Vector3 avatarForward, float distance = PlaceDistance)
        {
            var flat = new Vector3(avatarForward.x, 0f, avatarForward.z);
            if (flat.sqrMagnitude < 1e-6f) flat = Vector3.forward;
            return avatarPosition + flat.normalized * distance;
        }
    }
}
