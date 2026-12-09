using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    // Edits and replies from the glue, and the undo target (BuildController is split across BuildController*.cs).
    public sealed partial class BuildController
    {
        // ------------------------------------------------------------------ edits from the glue

        /// <summary>Requests a change of the selected prim with undo, showing transform changes at once.</summary>
        void RequestEdit(PrimData before, PrimData after, int batch = 0)
        {
            history.RecordModify(before.Id, before, after, batch);
            RequestUpdate(before.Id, after);
        }

        void RequestUpdate(ulong id, PrimData data)
        {
            data.Id = id;
            if (registry.TryGet(id, out var stored) && !BuildMath.SameTransform(stored, data))
            {
                registry.SetLocallyControlled(id, true);
                ApplyTransform(data);
                for (int i = pendingReleases.Count - 1; i >= 0; i--)
                    if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
                pendingReleases.Add(new PendingRelease { Id = id, Target = data, Deadline = now + ReleaseTimeout });
            }
            lastRequested[id] = data;
            Expect(id, data);
            if (selected == id) SelectedDataChanged?.Invoke(data);
            UpdateRequested?.Invoke(id, data);
        }

        bool TryEditableSelection(out PrimData data)
        {
            data = default;
            if (!selected.HasValue || !registry.TryGet(selected.Value, out var stored)) return false;
            if (!Editable(stored))
            {
                Refuse("You can't edit this object.");
                return false;
            }
            // Edits build on the edits still waiting for their echo, so a second quick change keeps the first.
            TryGetShownData(selected.Value, out data);
            return true;
        }

        /// <summary>Applies <see cref="CurrentColor"/> to the selected prim.</summary>
        public void ApplyColorToSelection()
        {
            if (!TryEditableSelection(out var d)) return;
            if (members.Count > 1 && !AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            // A group is coloured as a whole.
            int batch = members.Count > 1 ? history.NextBatch() : 0;
            foreach (var id in members)
            {
                if (!TryGetShownData(id, out var m) || m.Color == CurrentColor) continue;
                var after = m;
                after.Color = CurrentColor;
                RequestEdit(m, after, batch);
            }
        }

        /// <summary>Applies <see cref="CurrentMaterial"/> to the selected prim.</summary>
        public void ApplyMaterialToSelection()
        {
            if (!TryEditableSelection(out var d)) return;
            if (members.Count > 1 && !AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            int batch = members.Count > 1 ? history.NextBatch() : 0;
            foreach (var id in members)
            {
                if (!TryGetShownData(id, out var m) || m.Material == CurrentMaterial) continue;
                var after = m;
                after.Material = CurrentMaterial;
                RequestEdit(m, after, batch);
            }
        }

        /// <summary>
        /// The inspector edited the selected prim (any fields: transform, name, flags, colour, material, shape).
        /// Validated against the limits; refused values raise <see cref="Refused"/> and change nothing.
        /// </summary>
        public void SetSelectedData(PrimData data)
        {
            if (dragging) return;
            if (!TryEditableSelection(out var d)) return;
            data.Id = d.Id;
            data.OwnerId = d.OwnerId;
            data.Rotation = BuildMath.Normalised(data.Rotation);
            data.Name = data.Name ?? "";
            if (data.Name.Length > MaxNameLength)
            {
                Refuse($"Names are at most {MaxNameLength} characters.");
                return;
            }
            data.Text = data.Text ?? "";
            if (data.Text.Length > MaxTextLength)
            {
                Refuse($"Floating text is at most {MaxTextLength} characters.");
                return;
            }
            // Only the server sets these.
            data.Scripted = d.Scripted;
            data.Touchable = d.Touchable;
            if (!IsFinite(data.Position) || !BuildMath.InBounds(data.Position, limits.BoundsMin, limits.BoundsMax))
            {
                Refuse("That position is outside the world bounds.");
                return;
            }
            if (!IsFinite(data.Scale) || !BuildMath.ScaleInLimits(data.Scale, limits.MinScale, limits.MaxScale))
            {
                Refuse($"Sizes must be between {limits.MinScale:0.##} and {limits.MaxScale:0.##} m.");
                return;
            }
            if ((int)data.Shape < 0 || (int)data.Shape > (int)PrimShape.Plane) data.Shape = d.Shape;
            if ((int)data.Material < 0 || (int)data.Material > (int)PrimMaterial.Emissive) data.Material = d.Material;
            if (BuildMath.SameState(d, data)) return;
            if (members.Count > 1)
            {
                // Typed values of a group: every member takes the same change as the selected prim (moved, turned, sized).
                if (!AllMembersEditable())
                {
                    Refuse("You can't edit all of these objects.");
                    return;
                }
                var edits = new List<(PrimData before, PrimData after)>();
                foreach (var id in members)
                {
                    if (!TryGetShownData(id, out var m)) continue;
                    var after = data;
                    if (id != d.Id && !BuildGroups.TryTransformed(m, d, data, limits, out after))
                    {
                        Refuse("A member of the group would go past the size limits.");
                        return;
                    }
                    if (BuildMath.SameState(m, after)) continue;
                    edits.Add((m, after));
                }
                int batch = history.NextBatch();
                foreach (var (before, after) in edits) RequestEdit(before, after, batch);
                return;
            }
            RequestEdit(d, data);
        }

        /// <summary>Sets the selected prim's floating text (undoable, like a name change). Empty removes it.</summary>
        public void SetSelectedText(string text)
        {
            if (!selected.HasValue || !TryGetShownData(selected.Value, out var d)) return;
            d.Text = text ?? "";
            SetSelectedData(d);
        }

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        /// <summary>
        /// Copies the selected prim, offset by one move-snap step along +X; the copy is selected when created. A group
        /// (or several picks) is copied by one request per group: the server makes the copies and announces them.
        /// </summary>
        public void DuplicateSelection()
        {
            if (!selected.HasValue || !TryGetShownData(selected.Value, out var d)) return;
            if (!CanBuild)
            {
                Refuse("You don't have permission to build here.");
                return;
            }
            float step = MoveSnap > 0f ? MoveSnap : 0.5f;
            if (!SelectionDuplicable)
            {
                Refuse("The creator does not allow copying one or more selected objects.");
                return;
            }
            float sign = 1f;
            foreach (var id in members)
                if (registry.TryGet(id, out var m) && !BuildMath.InBounds(m.Position + Vector3.right * step, limits.BoundsMin, limits.BoundsMax))
                    sign = -1f;
            var offset = Vector3.right * (step * sign);
            int batch = history.NextBatch();
            var units = BuildGroups.Units(members, GroupOfId);
            foreach (var id in members)
                if (registry.TryGet(id, out var data) && !history.CanRecreate(data))
                {
                    // One copy of every member is expected back; the batch is forgotten when all have been seen, or
                    // when the requests that would make them fail.
                    var pending = new PendingDuplicateBatch { Left = members.Count };
                    foreach (var unit in units)
                    {
                        ulong g = GroupOfId(unit);
                        int size = 0;
                        foreach (var m in members)
                            if (m == unit || (g != 0 && GroupOfId(m) == g)) size++;
                        pending.UnitSizes[unit] = size;
                    }
                    nonRestorableDuplicateBatches[batch] = pending;
                    break;
                }
            foreach (var unit in units)
                DuplicateRequested?.Invoke(unit, offset, batch);
        }

        /// <summary>
        /// The duplicate request for this unit (as given to <see cref="DuplicateRequested"/>) failed or timed out: the
        /// copies it would have made are not waited for any more.
        /// </summary>
        public void NotifyDuplicateFailed(int batch, ulong unit)
        {
            if (!nonRestorableDuplicateBatches.TryGetValue(batch, out var pending)) return;
            if (!pending.UnitSizes.TryGetValue(unit, out int size)) return;
            pending.UnitSizes.Remove(unit);
            pending.Left -= size;
            if (pending.Left <= 0 || pending.UnitSizes.Count == 0) nonRestorableDuplicateBatches.Remove(batch);
        }

        /// <summary>
        /// A copy the server made for a duplicate action (batch from <see cref="DuplicateRequested"/>): recorded so
        /// undo removes it with the rest of that action's copies.
        /// </summary>
        int lastSelectedDuplicateBatch, lastUnrecordedDuplicateBatch;
        /// <summary>A duplicate action that cannot be undone: the copies still to arrive, and how many each request makes.</summary>
        sealed class PendingDuplicateBatch
        {
            public int Left;
            public readonly Dictionary<ulong, int> UnitSizes = new Dictionary<ulong, int>();
        }

        /// <summary>Duplicate batches that cannot be undone, with the copies still to arrive; emptied with the history.</summary>
        readonly Dictionary<int, PendingDuplicateBatch> nonRestorableDuplicateBatches = new Dictionary<int, PendingDuplicateBatch>();
        /// <summary>Creates the server has answered before the registry has the object: id to the request's data.</summary>
        readonly Dictionary<ulong, PrimData> createsAwaitingObject = new Dictionary<ulong, PrimData>();

        void OnHistoryCleared()
        {
            nonRestorableDuplicateBatches.Clear();
            createsAwaitingObject.Clear();
        }

        /// <summary>From <see cref="OnAdded"/>: a create the server answered before the object arrived is recorded now.</summary>
        void RecordAwaitedCreate(PrimData d)
        {
            if (!createsAwaitingObject.TryGetValue(d.Id, out var requested)) return;
            createsAwaitingObject.Remove(d.Id);
            RecordCreated(requested, d);
        }

        /// <summary>
        /// Without a <see cref="CanDuplicate"/> rule: the prim's copy permission, or being its creator, as
        /// <c>Rules.CanDuplicate</c> says.
        /// </summary>
        bool CanDuplicateData(PrimData data)
        {
            if (CanDuplicate != null) return CanDuplicate(data);
            var origin = data.EffectiveOrigin;
            return origin.Copy || (!string.IsNullOrEmpty(origin.CreatorId) && origin.CreatorId == data.OwnerId);
        }

        public bool SelectionDuplicable
        {
            get
            {
                if (!CanBuild || !selected.HasValue) return false;
                foreach (var id in members)
                    if (registry.TryGet(id, out var data) && !CanDuplicateData(data)) return false;
                return true;
            }
        }

        public void NotifyDuplicated(int batch, PrimData copy)
        {
            bool nonRestorable = nonRestorableDuplicateBatches.TryGetValue(batch, out var pending);
            if (nonRestorable && --pending.Left <= 0) nonRestorableDuplicateBatches.Remove(batch);
            // The group the server put the copy in, as confirmed: undo may delete exactly that group's recorded members.
            copy.LinkGroup = GroupOf(copy);
            bool recorded = !nonRestorable && history.RecordCreate(copy, batch);
            if (!recorded && lastUnrecordedDuplicateBatch != batch)
            {
                history.InvalidateRedo();
                lastUnrecordedDuplicateBatch = batch;
                Refuse("This copy keeps its creator and permissions and is not added to undo history.");
            }
            if (lastSelectedDuplicateBatch != batch)
            {
                lastSelectedDuplicateBatch = batch;
                Select(copy.Id);
            }
        }

        /// <summary>
        /// Deletes the selected prims (undoable): one request per group or loose prim, and every member is recorded for
        /// undo. The selection clears when the server removes them.
        /// </summary>
        /// <summary>Why the selection can not be taken into the inventory, or <see cref="TakeBlock.None"/>.</summary>
        public TakeBlock SelectionTakeBlock
        {
            get
            {
                if (!selected.HasValue || !registry.TryGet(selected.Value, out _)) return TakeBlock.NothingSelected;
                foreach (var id in members)
                {
                    if (!registry.TryGet(id, out var d)) continue;
                    if (CanTake != null && !CanTake(d)) return TakeBlock.NotYours;
                }
                if (InventoryHasRoom != null && !InventoryHasRoom()) return TakeBlock.InventoryFull;
                return TakeBlock.None;
            }
        }

        /// <summary>Asks the server to move the selected prim, with its group, into the inventory.</summary>
        public void TakeSelection()
        {
            if (dragging || !selected.HasValue) return;
            var block = SelectionTakeBlock;
            if (block != TakeBlock.None)
            {
                Refuse(BuildTypes.TakeBlockText(block));
                return;
            }
            TakeRequested?.Invoke(selected.Value);
        }

        public void DeleteSelection()
        {
            if (dragging) return;
            if (!TryEditableSelection(out _)) return;
            if (members.Count > 1 && !AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            var all = new List<ulong>(members);
            var units = BuildGroups.Units(all, GroupOfId);
            int batch = all.Count > 1 ? history.NextBatch() : 0;
            bool restorable = true;
            foreach (var id in all)
                if (registry.TryGet(id, out var data) && !history.CanRecreate(data)) restorable = false;
            if (restorable)
            {
                foreach (var id in all)
                    if (registry.TryGet(id, out var m))
                    {
                        m.LinkGroup = GroupOf(m);
                        history.RecordDelete(m, batch);
                    }
            }
            else
            {
                history.InvalidateRedo();
                Refuse("This deletion cannot be undone while preserving the objects' creator and permissions.");
            }
            foreach (var unit in units)
            {
                var taken = new List<ulong>();
                ulong g = GroupOfId(unit);
                foreach (var id in all)
                    if (id == unit || (g != 0 && GroupOfId(id) == g)) taken.Add(id);
                pendingDeletes[unit] = taken;
            }
            foreach (var unit in units) DeleteRequested?.Invoke(unit);
        }

        /// <summary>Links the selected prims (two or more, not already one group) into a group.</summary>
        public void LinkSelection()
        {
            if (dragging) return;
            if (members.Count < 2)
            {
                Refuse("Pick two or more objects to link (Shift+click adds one).");
                return;
            }
            if (SelectionIsGroup) return;
            if (!AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            KeepSelectionAsPicks();
            history.RecordLink(members, true);
            LinkRequested?.Invoke(new List<ulong>(members));
        }

        /// <summary>Dissolves the selected group. Its members stay selected, as separate objects.</summary>
        public void UnlinkSelection()
        {
            if (dragging || !selected.HasValue || !SelectionIsGroup) return;
            if (!AllMembersEditable())
            {
                Refuse("You can't edit all of these objects.");
                return;
            }
            KeepSelectionAsPicks();
            history.RecordLink(new List<ulong>(members), false);
            UnlinkRequested?.Invoke(selected.Value);
        }

        /// <summary>Makes every selected prim a pick, so the selection survives a change of grouping.</summary>
        void KeepSelectionAsPicks()
        {
            var primary = selected;
            picks.Clear();
            foreach (var id in members)
                if (id != primary) picks.Add(id);
            if (primary.HasValue) picks.Add(primary.Value);
        }

        public void Undo()
        {
            if (dragging) return;
            Report(history.Undo(target), "undo");
        }

        public void Redo()
        {
            if (dragging) return;
            Report(history.Redo(target), "redo");
        }

        void Report(UndoResult r, string what)
        {
            if (r == UndoResult.Dropped)
                Refuse($"Can't {what}: the object was deleted or changed by someone else.");
            else if (r == UndoResult.Busy)
                Refuse($"Can't {what} yet: waiting for the server.");
            // Some units of a selection may have gone ahead while others were refused.
            if (history.LastRefusal != null) Refuse(history.LastRefusal);
        }

        /// <summary>
        /// The server refused a guarded delete asked for by an undo or redo (its group changed, or it is an older
        /// server without the guard): nothing was deleted. The steps go back, no redo entry claims success, and the
        /// message is shown.
        /// </summary>
        public void NotifyGuardedDeleteRefused(ulong anchor, string message)
        {
            // Already seen to succeed (the objects are gone): a late error is not news.
            if (history.NotifyDeleteRefused(anchor)) Refuse(message);
        }

        /// <summary>
        /// The server answered a guarded delete with success. The history unit stays unavailable until the registry
        /// shows all its objects gone; true if that is already so (the request is settled).
        /// </summary>
        public bool NotifyGuardedDeleteAnswered(ulong anchor) => history.NotifyDeleteAnswered(anchor);

        /// <summary>
        /// A guarded delete asked for by an undo or redo got no answer (timeout or dropped connection). Nothing is
        /// decided yet: the steps stay put and cannot be replayed until <see cref="NotifyGuardedDeleteSettled"/>. False
        /// if the deletion was already seen to succeed (nothing to settle).
        /// </summary>
        public bool NotifyGuardedDeleteUnanswered(ulong anchor) => history.NotifyDeleteUnanswered(anchor);

        /// <summary>
        /// Decides an unanswered guarded delete once the glue has seen the registry settle, and says what happened. It
        /// never blames another user: the server did not answer. Deleted keeps the history as if the request had
        /// succeeded; anything else puts the steps back (when it is not known, a later undo or redo that finds the
        /// objects gone is dropped).
        /// </summary>
        public void NotifyGuardedDeleteSettled(ulong anchor, GuardedDeleteOutcome outcome, bool answered = false)
        {
            bool deleted = outcome == GuardedDeleteOutcome.Deleted;
            if (!history.ResolveUnanswered(anchor, deleted, out bool wasUndo)) return;
            string what = wasUndo ? "undo" : "redo";
            if (answered && deleted) return; // the server said it succeeded: nothing to report
            switch (outcome)
            {
                case GuardedDeleteOutcome.Deleted:
                    Refuse($"The server did not answer in time, but the objects were deleted: the {what} went through.");
                    break;
                case GuardedDeleteOutcome.StillThere:
                    Refuse($"The server did not answer in time and the objects are still there: nothing was deleted. You can {what} again.");
                    break;
                case GuardedDeleteOutcome.ConnectionLost:
                    Refuse($"The server did not answer and the connection was lost, so it is not known whether the objects were deleted. The {what} was put back; check the world before trying again.");
                    break;
                default:
                    Refuse($"The server did not answer, so it is not known whether the objects were deleted. The {what} was put back; check the world before trying again.");
                    break;
            }
        }

        /// <summary>True once the registry shows all of these in one link group.</summary>
        bool RelinkLanded(List<ulong> ids)
        {
            ulong group = 0;
            foreach (var id in ids)
            {
                if (!registry.TryGet(id, out var d)) return true; // gone: nothing to wait for
                ulong g = GroupOf(d);
                if (g == 0 || (group != 0 && g != group)) return false;
                group = g;
            }
            return true;
        }

        /// <summary>A request to link these objects failed: they are not waiting to be grouped any more.</summary>
        public void NotifyLinkRefused(IReadOnlyList<ulong> ids)
        {
            foreach (var id in ids) pendingRelink.Remove(id);
        }

        // ------------------------------------------------------------------ replies from the glue

        /// <summary>The server created the prim requested with this token.</summary>
        public void NotifyCreated(int requestToken, ulong id)
        {
            if (createTokens.TryGetValue(requestToken, out var d))
            {
                createTokens.Remove(requestToken);
                d.Id = id;
                // The origin is the server's: recorded once the registry has the object, whichever of the reply
                // and the object event came first.
                if (registry.TryGet(id, out var stored)) RecordCreated(d, stored);
                else createsAwaitingObject[id] = d;
                if (registry.Contains(id)) Select(id);
                else pendingSelect = id;
                return;
            }
            history.NotifyCreated(requestToken, id);
        }

        void RecordCreated(PrimData requested, PrimData stored)
        {
            requested.OwnerId = stored.OwnerId;
            requested.Origin = stored.Origin;
            requested.LinkGroup = GroupOf(stored);
            if (!history.RecordCreate(requested))
                Refuse("This object keeps its creator and permissions and is not added to undo history.");
        }

        public void NotifyCreateFailed(int requestToken, string reason)
        {
            if (createTokens.Remove(requestToken)) return;
            history.NotifyCreateFailed(requestToken);
        }

        /// <summary>
        /// The server refused an edit or delete of this prim. Ends any drag on it, eases it back to the server's
        /// state and forgets the newest undo step about it. Does not raise <see cref="Refused"/> (the glue has the
        /// server's message).
        /// </summary>
        public void NotifyRefused(ulong id, string reason)
        {
            if (dragging && dragId == id) dragging = false;
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
                if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
            registry.SetLocallyControlled(id, false);
            lastRequested.Remove(id);
            optimistic.Remove(id);
            history.DropLatest(id);
            // A refused group delete: its other members' steps go too, or undo would recreate objects that still exist.
            if (pendingDeletes.TryGetValue(id, out var taken))
            {
                pendingDeletes.Remove(id);
                foreach (var other in taken)
                    if (other != id) history.DropLatest(other);
            }
            if (selected == id && registry.TryGet(id, out var d)) SelectedDataChanged?.Invoke(d);
        }

        // ------------------------------------------------------------------ undo target

        sealed class Target : IUndoTarget
        {
            readonly BuildController c;

            public Target(BuildController c)
            {
                this.c = c;
            }

            public bool IsInState(ulong id, in PrimData expected)
            {
                if (!c.registry.TryGet(id, out var cur)) return false;
                if (BuildMath.SameState(cur, expected)) return true;
                return c.lastRequested.TryGetValue(id, out var lr) && BuildMath.SameState(lr, expected);
            }

            public void RequestUpdate(ulong id, PrimData data) => c.RequestUpdate(id, data);

            public DeleteCheck CheckGuardedDelete(IReadOnlyList<ulong> expected)
            {
                if (expected.Count == 0 || !c.registry.TryGet(expected[0], out var anchor)) return DeleteCheck.Changed;
                ulong group = c.GroupOf(anchor);
                var actual = new HashSet<ulong> { anchor.Id };
                if (group != 0)
                    foreach (var d in c.registry.All)
                        if (c.GroupOf(d) == group) actual.Add(d.Id);
                if (actual.SetEquals(expected))
                {
                    foreach (var id in expected) c.pendingRelink.Remove(id);
                    return DeleteCheck.Ok;
                }
                // Not the expected group: still waiting for the relink to land, or somebody changed it since.
                foreach (var id in expected)
                    if (c.pendingRelink.TryGetValue(id, out var set) && !c.RelinkLanded(set)) return DeleteCheck.Restoring;
                foreach (var id in expected) c.pendingRelink.Remove(id);
                return DeleteCheck.Changed;
            }

            public void RequestGuardedDelete(ulong anchor, IReadOnlyList<ulong> expected) =>
                c.GuardedDeleteRequested?.Invoke(anchor, new List<ulong>(expected));

            public int ReserveToken() => c.nextToken++;

            public void RequestCreate(PrimData data, int token) => c.CreateRequested?.Invoke(data, token);

            public bool IsLinked(IReadOnlyList<ulong> members, bool linked)
            {
                ulong group = 0;
                foreach (var id in members)
                {
                    if (!c.registry.TryGet(id, out var d)) return false;
                    ulong g = c.GroupOf(d);
                    if (!linked)
                    {
                        if (g != 0) return false;
                        continue;
                    }
                    if (g == 0 || (group != 0 && g != group)) return false;
                    group = g;
                }
                return true;
            }

            public void RequestLink(IReadOnlyList<ulong> members) => c.LinkRequested?.Invoke(new List<ulong>(members));

            public void RequestUnlink(ulong member) => c.UnlinkRequested?.Invoke(member);
        }
    }
}
