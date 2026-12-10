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

        /// <summary>Creates the server has answered before the registry has the object: id to the request's data.</summary>
        readonly Dictionary<ulong, PrimData> createsAwaitingObject = new Dictionary<ulong, PrimData>();

        void OnHistoryCleared()
        {
            Dups.Clear();
            createsAwaitingObject.Clear();
        }

        /// <summary>From <see cref="OnAdded"/>: a create the server answered before the object arrived is recorded now.</summary>
        void RecordAwaitedCreate(PrimData d)
        {
            if (!createsAwaitingObject.TryGetValue(d.Id, out var requested)) return;
            createsAwaitingObject.Remove(d.Id);
            RecordCreated(requested, d);
        }

        public void Undo()
        {
            if (Drag.Dragging) return;
            Report(history.Undo(target), "undo");
        }

        public void Redo()
        {
            if (Drag.Dragging) return;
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
                else Sel.PendingSelect = id;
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
            if (Drag.Dragging && Drag.Id == id) Drag.Dragging = false;
            Echoes.Unhold(id);
            registry.SetLocallyControlled(id, false);
            Echoes.LastRequested.Remove(id);
            Echoes.DropOptimistic(id);
            history.DropLatest(id);
            // A refused group delete: its other members' steps go too, or undo would recreate objects that still exist.
            if (Edits.PendingDeletes.TryGetValue(id, out var taken))
            {
                Edits.PendingDeletes.Remove(id);
                foreach (var other in taken)
                    if (other != id) history.DropLatest(other);
            }
            if (Sel.Selected == id && registry.TryGet(id, out var d)) SelectedDataChanged?.Invoke(d);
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
                return c.Echoes.LastRequested.TryGetValue(id, out var lr) && BuildMath.SameState(lr, expected);
            }

            public void RequestUpdate(ulong id, PrimData data) => c.Edits.RequestUpdate(id, data);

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
