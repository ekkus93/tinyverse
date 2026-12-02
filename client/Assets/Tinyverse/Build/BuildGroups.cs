using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Building
{
    /// <summary>
    /// Pure logic of linked groups (SPEC 19.2): which objects a pick selects, how a picked set toggles, and what a
    /// group move does. A group is the set of objects that share one non-zero link group; 0 means not linked.
    /// </summary>
    public static class BuildGroups
    {
        /// <summary>The ids selected by picking <paramref name="id"/>: its whole group, or just itself.</summary>
        public static List<ulong> MembersOf(IEnumerable<PrimData> all, Func<PrimData, ulong> groupOf, ulong id)
        {
            var one = new List<ulong>(1) { id };
            return Expand(all, groupOf, one);
        }

        /// <summary>
        /// The ids a picked set selects: each pick and every member of its group, once each, picks first in pick
        /// order, then the other members in registry order. Picks that no longer exist are left out.
        /// </summary>
        public static List<ulong> Expand(IEnumerable<PrimData> all, Func<PrimData, ulong> groupOf, IReadOnlyList<ulong> picks)
        {
            var result = new List<ulong>();
            if (picks.Count == 0) return result;
            var seen = new HashSet<ulong>();
            var groups = new HashSet<ulong>();
            var groupById = new Dictionary<ulong, ulong>();
            var order = new List<ulong>();
            foreach (var d in all)
            {
                groupById[d.Id] = groupOf?.Invoke(d) ?? 0;
                order.Add(d.Id);
            }
            foreach (var p in picks)
            {
                if (!groupById.TryGetValue(p, out var g)) continue;
                if (seen.Add(p)) result.Add(p);
                if (g != 0) groups.Add(g);
            }
            if (groups.Count > 0)
                foreach (var id in order)
                    if (groupById[id] != 0 && groups.Contains(groupById[id]) && seen.Add(id)) result.Add(id);
            return result;
        }

        /// <summary>
        /// Shift+click on <paramref name="id"/>: removes it (and the picks that share its group) from the picked set if it
        /// is selected already, else adds it. Returns true if it was added.
        /// </summary>
        public static bool TogglePick(List<ulong> picks, ulong id, Func<ulong, ulong> groupOfId)
        {
            ulong g = groupOfId?.Invoke(id) ?? 0;
            bool removed = false;
            for (int i = picks.Count - 1; i >= 0; i--)
            {
                ulong p = picks[i];
                if (p != id && !(g != 0 && (groupOfId?.Invoke(p) ?? 0) == g)) continue;
                picks.RemoveAt(i);
                removed = true;
            }
            if (removed) return false;
            picks.Add(id);
            return true;
        }

        /// <summary>True when there are at least two ids and every one is in the same non-zero group.</summary>
        public static bool IsSingleGroup(IReadOnlyList<ulong> ids, Func<ulong, ulong> groupOfId)
        {
            if (ids.Count < 2) return false;
            ulong g = groupOfId(ids[0]);
            if (g == 0) return false;
            for (int i = 1; i < ids.Count; i++)
                if (groupOfId(ids[i]) != g) return false;
            return true;
        }

        /// <summary>
        /// One id per group or loose object among <paramref name="ids"/>: what a request that acts on a whole group
        /// (delete, duplicate) is sent for, so a group is never asked for twice.
        /// </summary>
        public static List<ulong> Units(IReadOnlyList<ulong> ids, Func<ulong, ulong> groupOfId)
        {
            var result = new List<ulong>();
            var groups = new HashSet<ulong>();
            foreach (var id in ids)
            {
                ulong g = groupOfId(id);
                if (g == 0 || groups.Add(g)) result.Add(id);
            }
            return result;
        }

        /// <summary>The offset a group move applies to every member: how far the dragged member went.</summary>
        public static Vector3 MoveOffset(Vector3 dragStart, Vector3 dragNow) => dragNow - dragStart;

        /// <summary>Where a member goes when the group moves by <paramref name="offset"/>, kept inside the world bounds.</summary>
        public static Vector3 MovedPosition(Vector3 start, Vector3 offset, Vector3 boundsMin, Vector3 boundsMax) =>
            BuildMath.ClampToBounds(start + offset, boundsMin, boundsMax);

        /// <summary>
        /// The member of a group after its dragged prim went from <paramref name="from"/> to <paramref name="to"/>:
        /// the same turn and the same per-axis size change, applied about the dragged prim's position. A move alone
        /// shifts every member by the same offset. False when a member would leave the scale limits; the caller
        /// then keeps the change from happening rather than cutting the group out of proportion.
        /// </summary>
        public static bool TryTransformed(PrimData member, PrimData from, PrimData to, BuildLimits limits, out PrimData result)
        {
            Quaternion turn = BuildMath.Normalised(to.Rotation * Quaternion.Inverse(from.Rotation));
            Vector3 ratio = new Vector3(SizeRatio(to.Scale.x, from.Scale.x), SizeRatio(to.Scale.y, from.Scale.y), SizeRatio(to.Scale.z, from.Scale.z));

            result = member;
            result.Scale = Vector3.Scale(member.Scale, ratio);
            for (int axis = 0; axis < 3; axis++)
                if (result.Scale[axis] < limits.MinScale - 1e-5f || result.Scale[axis] > limits.MaxScale + 1e-5f) return false;

            Vector3 offset = turn * Vector3.Scale(member.Position - from.Position, ratio);
            result.Position = BuildMath.ClampToBounds(to.Position + offset, limits.BoundsMin, limits.BoundsMax);
            result.Rotation = BuildMath.Normalised(turn * member.Rotation);
            return true;
        }

        static float SizeRatio(float to, float from) => from > 0f ? to / from : 1f;
    }
}
