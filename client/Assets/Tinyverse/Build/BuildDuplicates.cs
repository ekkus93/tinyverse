using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// Duplicating the selection: one request per unit, and the bookkeeping that records each server-made copy for
    /// undo, or knows which copies can never be undone (the creator's rights are not ours to restore).
    /// </summary>
    internal sealed class BuildDuplicates
    {
        readonly BuildController c;

        internal BuildDuplicates(BuildController c)
        {
            this.c = c;
        }

        int lastSelectedDuplicateBatch, lastUnrecordedDuplicateBatch;

        /// <summary>A duplicate action that cannot be undone: the copies still to arrive, and how many each request makes.</summary>
        sealed class PendingDuplicateBatch
        {
            internal int Left;
            internal readonly Dictionary<ulong, int> UnitSizes = new Dictionary<ulong, int>();
        }

        /// <summary>Duplicate batches that cannot be undone, with the copies still to arrive; emptied with the history.</summary>
        readonly Dictionary<int, PendingDuplicateBatch> nonRestorableDuplicateBatches = new Dictionary<int, PendingDuplicateBatch>();

        internal void Clear() => nonRestorableDuplicateBatches.Clear();

        /// <summary>
        /// Copies the selected prim, offset by one move-snap step along +X; the copy is selected when created. A group
        /// (or several picks) is copied by one request per group: the server makes the copies and announces them.
        /// </summary>
        internal void DuplicateSelection()
        {
            if (!c.Sel.Selected.HasValue || !c.TryGetShownData(c.Sel.Selected.Value, out var d)) return;
            if (!c.CanBuild)
            {
                c.Refuse("You don't have permission to build here.");
                return;
            }
            float step = c.MoveSnap > 0f ? c.MoveSnap : 0.5f;
            if (!SelectionDuplicable)
            {
                c.Refuse("The creator does not allow copying one or more c.Sel.Selected objects.");
                return;
            }
            float sign = 1f;
            foreach (var id in c.Sel.Members)
                if (c.registry.TryGet(id, out var m) && !BuildMath.InBounds(m.Position + Vector3.right * step, c.limits.BoundsMin, c.limits.BoundsMax))
                    sign = -1f;
            var offset = Vector3.right * (step * sign);
            int batch = c.history.NextBatch();
            var units = BuildGroups.Units(c.Sel.Members, c.GroupOfId);
            foreach (var id in c.Sel.Members)
                if (c.registry.TryGet(id, out var data) && !c.history.CanRecreate(data))
                {
                    // One copy of every member is expected back; the batch is forgotten when all have been seen, or
                    // when the requests that would make them fail.
                    var pending = new PendingDuplicateBatch { Left = c.Sel.Members.Count };
                    foreach (var unit in units)
                    {
                        ulong g = c.GroupOfId(unit);
                        int size = 0;
                        foreach (var m in c.Sel.Members)
                            if (m == unit || (g != 0 && c.GroupOfId(m) == g)) size++;
                        pending.UnitSizes[unit] = size;
                    }
                    nonRestorableDuplicateBatches[batch] = pending;
                    break;
                }
            foreach (var unit in units)
                c.RaiseDuplicateRequested(unit, offset, batch);
        }

        /// <summary>
        /// The duplicate request for this unit (as given to <see cref="DuplicateRequested"/>) failed or timed out: the
        /// copies it would have made are not waited for any more.
        /// </summary>
        internal void NotifyDuplicateFailed(int batch, ulong unit)
        {
            if (!nonRestorableDuplicateBatches.TryGetValue(batch, out var pending)) return;
            if (!pending.UnitSizes.TryGetValue(unit, out int size)) return;
            pending.UnitSizes.Remove(unit);
            pending.Left -= size;
            if (pending.Left <= 0 || pending.UnitSizes.Count == 0) nonRestorableDuplicateBatches.Remove(batch);
        }

        /// <summary>
        /// Without a <see cref="CanDuplicate"/> rule: the prim's copy permission, or being its creator, as
        /// <c>Rules.CanDuplicate</c> says.
        /// </summary>
        bool CanDuplicateData(PrimData data)
        {
            if (c.CanDuplicate != null) return c.CanDuplicate(data);
            var origin = data.EffectiveOrigin;
            return origin.Copy || (!string.IsNullOrEmpty(origin.CreatorId) && origin.CreatorId == data.OwnerId);
        }

        internal bool SelectionDuplicable
        {
            get
            {
                if (!c.CanBuild || !c.Sel.Selected.HasValue) return false;
                foreach (var id in c.Sel.Members)
                    if (c.registry.TryGet(id, out var data) && !CanDuplicateData(data)) return false;
                return true;
            }
        }

        /// <summary>
        /// A copy the server made for a duplicate action (batch from <see cref="DuplicateRequested"/>): recorded so
        /// undo removes it with the rest of that action's copies.
        /// </summary>
        internal void NotifyDuplicated(int batch, PrimData copy)
        {
            bool nonRestorable = nonRestorableDuplicateBatches.TryGetValue(batch, out var pending);
            if (nonRestorable && --pending.Left <= 0) nonRestorableDuplicateBatches.Remove(batch);
            // The group the server put the copy in, as confirmed: undo may delete exactly that group's recorded members.
            copy.LinkGroup = c.GroupOf(copy);
            bool recorded = !nonRestorable && c.history.RecordCreate(copy, batch);
            if (!recorded && lastUnrecordedDuplicateBatch != batch)
            {
                c.history.InvalidateRedo();
                lastUnrecordedDuplicateBatch = batch;
                c.Refuse("This copy keeps its creator and permissions and is not added to undo c.history.");
            }
            if (lastSelectedDuplicateBatch != batch)
            {
                lastSelectedDuplicateBatch = batch;
                c.Select(copy.Id);
            }
        }
    }
}
