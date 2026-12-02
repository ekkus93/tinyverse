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
        /// <summary>The local user made the item: every right is theirs and they set the flags.</summary>
        public bool IsCreator;
        /// <summary>The flags (SPEC 19.4); they bind everyone but the creator.</summary>
        public bool Copy, Transfer, Modify;
        /// <summary>Where it is worn now (SPEC 19.5); None when it is not.</summary>
        public WearPoint WornAt;
        /// <summary>How it is fitted on its point: position in metres, rotation, scale (1,1,1 for none).</summary>
        public Vector3 FitPosition;
        public Quaternion FitRotation;
        public Vector3 FitScale;

        /// <summary>The item carries a script (SPEC 19.6).</summary>
        public bool HasScript;
        /// <summary>Its script runs while the item is worn (the owner's setting).</summary>
        public bool RunWhileWorn;
        /// <summary>Its script reacts to touches (used when it is worn).</summary>
        public bool Touchable;
        /// <summary>The members (indexes in the item's objects) that have a script, ascending (SPEC 19.6.1).</summary>
        public uint[] ScriptedMembers;
        /// <summary>The members whose script reacts to touches, ascending (SPEC 19.6.1).</summary>
        public uint[] TouchableMembers;
        /// <summary>The lowest point of the item's objects, in metres from the item's origin (negative: the origin
        /// is above the bottom). Placing the item puts this point on the ground.</summary>
        public float BottomOffset;

        public bool IsWorn => WornAt != WearPoint.None;

        /// <summary>An item with all three flags on, as a new one is.</summary>
        public InventoryItemInfo(ulong id, string name, int objectCount)
            : this(id, name, objectCount, false, true, true, true) { }

        public InventoryItemInfo(ulong id, string name, int objectCount, bool isCreator, bool copy, bool transfer, bool modify)
            : this(id, name, objectCount, isCreator, copy, transfer, modify, WearPoint.None, Vector3.zero, Quaternion.identity, Vector3.one) { }

        public InventoryItemInfo(ulong id, string name, int objectCount, bool isCreator, bool copy, bool transfer, bool modify,
            WearPoint wornAt, Vector3 fitPosition, Quaternion fitRotation, Vector3 fitScale)
        {
            HasScript = false;
            RunWhileWorn = false;
            Touchable = false;
            ScriptedMembers = System.Array.Empty<uint>();
            TouchableMembers = System.Array.Empty<uint>();
            BottomOffset = 0f;
            WornAt = wornAt;
            FitPosition = fitPosition;
            FitRotation = fitRotation;
            FitScale = fitScale;
            Id = id;
            Name = name;
            ObjectCount = objectCount;
            IsCreator = isCreator;
            Copy = copy;
            Transfer = transfer;
            Modify = modify;
        }
    }

    /// <summary>A place on the body where an item is worn. The numbers are the protocol's AttachPoint.</summary>
    public enum WearPoint { None = 0, Head = 1, LeftHand = 2, RightHand = 3, Back = 4, Chest = 5 }

    /// <summary>The three sets of fields of the Adjust dialog, as numbers.</summary>
    public struct FitValues
    {
        public Vector3 Position;
        /// <summary>Euler degrees, x y z.</summary>
        public Vector3 EulerDegrees;
        public Vector3 Scale;

        public Quaternion Rotation => Quaternion.Euler(EulerDegrees);

        public static FitValues Of(InventoryItemInfo item)
        {
            var rot = item.FitRotation;
            if (rot.x == 0f && rot.y == 0f && rot.z == 0f && rot.w == 0f) rot = Quaternion.identity;
            var scale = item.FitScale;
            if (scale == Vector3.zero) scale = Vector3.one;
            return new FitValues { Position = item.FitPosition, EulerDegrees = InventoryRules.NormalEuler(rot.eulerAngles), Scale = scale };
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

        /// <summary>
        /// Whether an item's name matches the search text: any part of the name, ignoring case and the spaces at
        /// either end. A blank search matches every item.
        /// </summary>
        public static bool NameMatches(string name, string query)
        {
            string q = (query ?? "").Trim();
            if (q.Length == 0) return true;
            return (name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>"3 objects", "1 object".</summary>
        public static string ObjectsText(int count) =>
            count == 1 ? "1 object" : count.ToString(CultureInfo.InvariantCulture) + " objects";

        /// <summary>"5 / 200 items"; just "5 items" while the server has announced no limit (max 0).</summary>
        public static string CountText(int count, int max) =>
            max > 0
                ? count.ToString(CultureInfo.InvariantCulture) + " / " + max.ToString(CultureInfo.InvariantCulture) + " items"
                : count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " item" : " items");

        /// <summary>The count line: the usual count, or while a search is typed, how many of the items it shows.</summary>
        public static string CountLabel(int count, int max, string query, int shown) =>
            string.IsNullOrWhiteSpace(query)
                ? CountText(count, max)
                : shown.ToString(CultureInfo.InvariantCulture) + " of " + count.ToString(CultureInfo.InvariantCulture) + " shown";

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

        /// <summary>"can copy, can't give, can change": the three flags in plain words.</summary>
        public static string FlagsText(bool copy, bool transfer, bool modify) =>
            (copy ? "can copy" : "can't copy") + ", " + (transfer ? "can give" : "can't give") + ", " + (modify ? "can change" : "can't change");

        /// <summary>The line under an item's name: who made it and what its owner may do.</summary>
        public static string RightsText(InventoryItemInfo item) => item.IsCreator
            ? "You made this. Others " + FlagsText(item.Copy, item.Transfer, item.Modify)
            : "You " + FlagsText(item.Copy, item.Transfer, item.Modify);

        /// <summary>Giving: the creator always, anyone else only with transfer on.</summary>
        public static bool CanGive(bool isCreator, bool transfer) => isCreator || transfer;

        /// <summary>Only the creator sets the flags.</summary>
        public static bool CanSetRights(bool isCreator) => isCreator;

        /// <summary>Renaming needs modify, which the creator does not need.</summary>
        public static bool CanRename(bool isCreator, bool modify) => isCreator || modify;

        public const string RenameBlockedText = "The creator does not allow changes to this item.";

        /// <summary>Placing an item the user may not copy takes it out of the inventory; "" when it stays.</summary>
        public static string PlaceNote(bool isCreator, bool copy) =>
            !isCreator && !copy ? "This item can't be copied: placing it moves it out of your inventory." : "";

        /// <summary>Who an item can be given to: everyone present but the local user, by name.</summary>
        public static List<PersonInfo> GiveTargets(IEnumerable<PersonInfo> people)
        {
            var list = new List<PersonInfo>();
            if (people != null)
                foreach (var p in people)
                    if (!p.IsLocal) list.Add(p);
            list.Sort((a, b) =>
            {
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.AvatarId.CompareTo(b.AvatarId);
            });
            return list;
        }

        // ---------------------------------------------------------------- scripts on items (SPEC 19.6)

        public const string HasScriptText = "has a script";
        public const string ScriptWornText = "Take it off first to change its script.";
        public const string ScriptModifyText = "The creator does not allow changes to this item.";
        public const string WornScriptsOffText = "This world has worn scripts switched off: scripts on worn items do not run here.";

        /// <summary>Whether the Script button is enabled: not while worn (the server refuses), and changing needs modify unless the user is the creator.</summary>
        public static bool CanEditScript(bool isCreator, bool modify, bool worn) => !worn && (isCreator || modify);

        /// <summary>Why the Script button is off; "" when it is on.</summary>
        public static string ScriptBlockedText(bool isCreator, bool modify, bool worn) =>
            worn ? ScriptWornText : !(isCreator || modify) ? ScriptModifyText : "";

        /// <summary>The "Runs while worn" toggle shows for a scripted item and is enabled with the same right as editing, worn or not.</summary>
        public static bool ShowRunWhileWorn(bool hasScript) => hasScript;

        public static bool CanSetRunWhileWorn(bool isCreator, bool modify) => isCreator || modify;

        /// <summary>The note under the toggle: the world's switch, then the modify right; "" when nothing needs saying.</summary>
        public static string RunWhileWornNote(bool worldWornScripts, bool isCreator, bool modify) =>
            !worldWornScripts ? WornScriptsOffText : !CanSetRunWhileWorn(isCreator, modify) ? ScriptModifyText : "";

        // ---------------------------------------------------------------- wearing (SPEC 19.5)

        /// <summary>The points in the order the chooser lists them.</summary>
        public static readonly WearPoint[] WearPoints = { WearPoint.Head, WearPoint.LeftHand, WearPoint.RightHand, WearPoint.Back, WearPoint.Chest };

        public static string PointName(WearPoint p) => p switch
        {
            WearPoint.Head => "Head",
            WearPoint.LeftHand => "Left hand",
            WearPoint.RightHand => "Right hand",
            WearPoint.Back => "Back",
            WearPoint.Chest => "Chest",
            _ => "",
        };

        /// <summary>The points that already have an item on them (one item per point).</summary>
        public static HashSet<WearPoint> TakenPoints(IEnumerable<InventoryItemInfo> items)
        {
            var taken = new HashSet<WearPoint>();
            if (items != null)
                foreach (var i in items)
                    if (i.IsWorn) taken.Add(i.WornAt);
            return taken;
        }

        public static int WornCount(IEnumerable<InventoryItemInfo> items)
        {
            int n = 0;
            if (items != null)
                foreach (var i in items)
                    if (i.IsWorn) n++;
            return n;
        }

        /// <summary>"2 of 4 worn"; just "2 worn" while the server has announced no limit (max 0).</summary>
        public static string WornText(int worn, int max) =>
            max > 0
                ? worn.ToString(CultureInfo.InvariantCulture) + " of " + max.ToString(CultureInfo.InvariantCulture) + " worn"
                : worn.ToString(CultureInfo.InvariantCulture) + " worn";

        /// <summary>Whether another item may be worn: below the limit (no limit announced: yes).</summary>
        public static bool CanWearMore(int worn, int max) => max <= 0 || worn < max;

        /// <summary>The wear buttons of a row: Wear while not worn (off when the limit or the points are used up), Take off and Adjust while worn.</summary>
        public struct WearButtons
        {
            public bool ShowWear, WearEnabled, ShowTakeOff, ShowAdjust;
        }

        public static WearButtons RowWearButtons(bool worn, int wornCount, int max, int freePoints) => new WearButtons
        {
            ShowWear = !worn,
            WearEnabled = !worn && CanWearMore(wornCount, max) && freePoints > 0,
            ShowTakeOff = worn,
            ShowAdjust = worn,
        };

        public static string WearBlockedText(int wornCount, int max, int freePoints) =>
            !CanWearMore(wornCount, max) ? "You wear as many items as allowed. Take one off first." :
            freePoints <= 0 ? "Every place on your body is taken. Take an item off first." : "Put this on your body.";

        /// <summary>The line under a worn item's name: where it is worn.</summary>
        public static string WornAtText(WearPoint p) => p == WearPoint.None ? "" : "Worn on: " + PointName(p).ToLowerInvariant();

        /// <summary>Euler angles in -180..180 (a quaternion gives 0..360), rounded to the field's precision.</summary>
        public static Vector3 NormalEuler(Vector3 e) => new Vector3(Wrap(e.x), Wrap(e.y), Wrap(e.z));

        static float Wrap(float d)
        {
            d %= 360f;
            if (d > 180f) d -= 360f;
            if (d < -180f) d += 360f;
            return Mathf.Round(d * 100f) / 100f;
        }

        /// <summary>A number as the fit fields show it: up to three decimals, no trailing zeros.</summary>
        public static string FieldText(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>Reads the nine fields (position, rotation degrees, scale; each x y z). False when one is not a finite number.</summary>
        public static bool TryParseFit(IList<string> fields, out FitValues values)
        {
            values = default;
            if (fields == null || fields.Count != 9) return false;
            var n = new float[9];
            for (int i = 0; i < 9; i++)
            {
                string t = (fields[i] ?? "").Trim().Replace(',', '.');
                if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || float.IsNaN(n[i]) || float.IsInfinity(n[i]))
                    return false;
            }
            values = new FitValues { Position = new Vector3(n[0], n[1], n[2]), EulerDegrees = new Vector3(n[3], n[4], n[5]), Scale = new Vector3(n[6], n[7], n[8]) };
            return true;
        }

        /// <summary>The largest fit offset per axis, in metres, and the smallest and largest fit scale: the server's
        /// defaults (Limits.max_fit_offset, min_scale, max_scale). The server still checks every fit.</summary>
        public const float MaxFitOffset = 1f, MinFitScale = 0.01f, MaxFitScale = 64f;

        /// <summary>Why a fit is out of range, for the Adjust dialog to show; null when every value is allowed.</summary>
        public static string FitRangeProblem(FitValues v)
        {
            if (Mathf.Abs(v.Position.x) > MaxFitOffset || Mathf.Abs(v.Position.y) > MaxFitOffset || Mathf.Abs(v.Position.z) > MaxFitOffset)
                return $"Position must be between -{FieldText(MaxFitOffset)} and {FieldText(MaxFitOffset)} m on each axis.";
            foreach (float s in new[] { v.Scale.x, v.Scale.y, v.Scale.z })
                if (s < MinFitScale || s > MaxFitScale)
                    return $"Size must be between {FieldText(MinFitScale)} and {FieldText(MaxFitScale)} on each axis.";
            return null;
        }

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
