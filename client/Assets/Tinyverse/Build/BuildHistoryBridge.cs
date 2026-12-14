using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// The undo history's link to the world: replays steps through the controller's intents (the undo target),
    /// answers for the server's replies to creates, refusals and guarded deletes, and tracks the creates and relinks
    /// still waiting to settle.
    /// </summary>
    internal sealed class BuildHistoryBridge
    {
        readonly BuildController c;
        readonly Target target;
        internal int NextToken = 1;

        readonly Dictionary<int, PrimData> createTokens = new Dictionary<int, PrimData>();

        // Objects an undo restored and asked to be linked again, until the registry shows the group (or the link failed).
        // Each restored object maps to the set it is to be linked with.
        internal readonly Dictionary<ulong, List<ulong>> PendingRelink = new Dictionary<ulong, List<ulong>>();
        /// <summary>Creates the server has answered before the registry has the object: id to the request's data.</summary>
        readonly Dictionary<ulong, PrimData> createsAwaitingObject = new Dictionary<ulong, PrimData>();

        internal BuildHistoryBridge(BuildController c)
        {
            this.c = c;
            target = new Target(c);
            c.history.Changed += () => c.RaiseUndoStateChanged();
            c.history.Cleared += OnHistoryCleared;
            c.history.GroupRestored += ids =>
            {
                var set = new List<ulong>(ids);
                foreach (var id in set) PendingRelink[id] = set;
                c.RaiseLinkRequested(new List<ulong>(ids));
            };
        }

        void OnHistoryCleared()
        {
            c.Dups.Clear();
            createsAwaitingObject.Clear();
        }

        /// <summary>From <see cref="OnAdded"/>: a create the server answered before the object arrived is recorded now.</summary>
        internal void RecordAwaitedCreate(PrimData d)
        {
            if (!createsAwaitingObject.TryGetValue(d.Id, out var requested)) return;
            createsAwaitingObject.Remove(d.Id);
            RecordCreated(requested, d);
        }

        internal void Undo()
        {
            if (c.Drag.Dragging) return;
            Report(c.history.Undo(target), "undo");
        }

        internal void Redo()
        {
            if (c.Drag.Dragging) return;
            Report(c.history.Redo(target), "redo");
        }

        void Report(UndoResult r, string what)
        {
            if (r == UndoResult.Dropped)
                c.Refuse($"Can't {what}: the object was deleted or changed by someone else.");
            else if (r == UndoResult.Busy)
                c.Refuse($"Can't {what} yet: waiting for the server.");
            // Some units of a selection may have gone ahead while others were refused.
            if (c.history.LastRefusal != null) c.Refuse(c.history.LastRefusal);
        }

        /// <summary>
        /// The server refused a guarded delete asked for by an undo or redo (its group changed, or it is an older
        /// server without the guard): nothing was deleted. The steps go back, no redo entry claims success, and the
        /// message is shown.
        /// </summary>
        internal void NotifyGuardedDeleteRefused(ulong anchor, string message)
        {
            // Already seen to succeed (the objects are gone): a late error is not news.
            if (c.history.NotifyDeleteRefused(anchor)) c.Refuse(message);
        }

        /// <summary>
        /// The server answered a guarded delete with success. The history unit stays unavailable until the registry
        /// shows all its objects gone; true if that is already so (the request is settled).
        /// </summary>
        internal bool NotifyGuardedDeleteAnswered(ulong anchor) => c.history.NotifyDeleteAnswered(anchor);

        /// <summary>
        /// A guarded delete asked for by an undo or redo got no answer (timeout or dropped connection). Nothing is
        /// decided yet: the steps stay put and cannot be replayed until <see cref="NotifyGuardedDeleteSettled"/>. False
        /// if the deletion was already seen to succeed (nothing to settle).
        /// </summary>
        internal bool NotifyGuardedDeleteUnanswered(ulong anchor) => c.history.NotifyDeleteUnanswered(anchor);

        /// <summary>
        /// Decides an unanswered guarded delete once the glue has seen the registry settle, and says what happened. It
        /// never blames another user: the server did not answer. Deleted keeps the history as if the request had
        /// succeeded; anything else puts the steps back (when it is not known, a later undo or redo that finds the
        /// objects gone is dropped).
        /// </summary>
        internal void NotifyGuardedDeleteSettled(ulong anchor, GuardedDeleteOutcome outcome, bool answered = false)
        {
            bool deleted = outcome == GuardedDeleteOutcome.Deleted;
            if (!c.history.ResolveUnanswered(anchor, deleted, out bool wasUndo)) return;
            string what = wasUndo ? "undo" : "redo";
            if (answered && deleted) return; // the server said it succeeded: nothing to report
            switch (outcome)
            {
                case GuardedDeleteOutcome.Deleted:
                    c.Refuse($"The server did not answer in time, but the objects were deleted: the {what} went through.");
                    break;
                case GuardedDeleteOutcome.StillThere:
                    c.Refuse($"The server did not answer in time and the objects are still there: nothing was deleted. You can {what} again.");
                    break;
                case GuardedDeleteOutcome.ConnectionLost:
                    c.Refuse($"The server did not answer and the connection was lost, so it is not known whether the objects were deleted. The {what} was put back; check the world before trying again.");
                    break;
                default:
                    c.Refuse($"The server did not answer, so it is not known whether the objects were deleted. The {what} was put back; check the world before trying again.");
                    break;
            }
        }

        /// <summary>True once the registry shows all of these in one link group.</summary>
        internal bool RelinkLanded(List<ulong> ids)
        {
            ulong group = 0;
            foreach (var id in ids)
            {
                if (!c.registry.TryGet(id, out var d)) return true; // gone: nothing to wait for
                ulong g = c.GroupOf(d);
                if (g == 0 || (group != 0 && g != group)) return false;
                group = g;
            }
            return true;
        }

        /// <summary>A request to link these objects failed: they are not waiting to be grouped any more.</summary>
        internal void NotifyLinkRefused(IReadOnlyList<ulong> ids)
        {
            foreach (var id in ids) PendingRelink.Remove(id);
        }

        /// <summary>The server created the prim requested with this token.</summary>
        internal void NotifyCreated(int requestToken, ulong id)
        {
            if (createTokens.TryGetValue(requestToken, out var d))
            {
                createTokens.Remove(requestToken);
                d.Id = id;
                // The origin is the server's: recorded once the registry has the object, whichever of the reply
                // and the object event came first.
                if (c.registry.TryGet(id, out var stored)) RecordCreated(d, stored);
                else createsAwaitingObject[id] = d;
                if (c.registry.Contains(id)) c.Select(id);
                else c.Sel.PendingSelect = id;
                return;
            }
            c.history.NotifyCreated(requestToken, id);
        }

        void RecordCreated(PrimData requested, PrimData stored)
        {
            requested.OwnerId = stored.OwnerId;
            requested.Origin = stored.Origin;
            requested.LinkGroup = c.GroupOf(stored);
            if (!c.history.RecordCreate(requested))
                c.Refuse("This object keeps its creator and permissions and is not added to undo history.");
        }

        internal void NotifyCreateFailed(int requestToken, string reason)
        {
            if (createTokens.Remove(requestToken)) return;
            c.history.NotifyCreateFailed(requestToken);
        }

        /// <summary>
        /// The server refused an edit or delete of this prim. Ends any drag on it, eases it back to the server's
        /// state and forgets the newest undo step about it. Does not raise <see cref="Refused"/> (the glue has the
        /// server's message).
        /// </summary>
        internal void NotifyRefused(ulong id, string reason)
        {
            if (c.Drag.Dragging && c.Drag.Id == id) c.Drag.Dragging = false;
            c.Echoes.Unhold(id);
            c.registry.SetLocallyControlled(id, false);
            c.Echoes.LastRequested.Remove(id);
            c.Echoes.DropOptimistic(id);
            c.history.DropLatest(id);
            // A refused group delete: its other members' steps go too, or undo would recreate objects that still exist.
            if (c.Edits.PendingDeletes.TryGetValue(id, out var taken))
            {
                c.Edits.PendingDeletes.Remove(id);
                foreach (var other in taken)
                    if (other != id) c.history.DropLatest(other);
            }
            if (c.Sel.Selected == id && c.registry.TryGet(id, out var d)) c.RaiseSelectedDataChanged(d);
        }

        /// <summary>
        /// The server refused one update request. Only that request's edit leaves the history; when a newer request
        /// of the prim is still outstanding its optimistic state and its step stay, and the prim keeps showing it.
        /// When the refused one was the newest, the prim shows the next newest outstanding request, else the server's state.
        /// </summary>
        internal void NotifyUpdateRefused(ulong id, int ticket, string reason)
        {
            bool newest = c.Edits.Settle(id, ticket, out var older);
            c.history.SettleRefused(ticket);
            if (!newest) return;
            if (c.Drag.Dragging && c.Drag.Id == id) c.Drag.Dragging = false;
            c.Echoes.Unhold(id);
            if (older.HasValue)
            {
                var r = older.Value;
                c.Echoes.LastRequested[id] = r;
                c.Echoes.Expect(id, r);
                if (c.registry.TryGet(id, out var stored) && !BuildMath.SameTransform(stored, r))
                {
                    c.registry.SetLocallyControlled(id, true);
                    c.Drag.ApplyTransform(r);
                    c.Echoes.Hold(id, r);
                }
                else c.registry.SetLocallyControlled(id, false);
            }
            else
            {
                c.registry.SetLocallyControlled(id, false);
                c.Echoes.LastRequested.Remove(id);
                c.Echoes.DropOptimistic(id);
            }
            if (c.Sel.Selected == id && c.TryGetShownData(id, out var shown)) c.RaiseSelectedDataChanged(shown);
        }

        internal void NotifyUpdateAccepted(ulong id, int ticket)
        {
            c.Edits.Settle(id, ticket, out _);
            c.history.SettleAccepted(ticket);
        }

        internal int RequestCreate(PrimData d)
        {
            d.Id = 0;
            int token = NextToken++;
            createTokens[token] = d;
            c.RaiseCreateRequested(d, token);
            return token;
        }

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
                    foreach (var id in expected) c.Bridge.PendingRelink.Remove(id);
                    return DeleteCheck.Ok;
                }
                // Not the expected group: still waiting for the relink to land, or somebody changed it since.
                foreach (var id in expected)
                    if (c.Bridge.PendingRelink.TryGetValue(id, out var set) && !c.Bridge.RelinkLanded(set)) return DeleteCheck.Restoring;
                foreach (var id in expected) c.Bridge.PendingRelink.Remove(id);
                return DeleteCheck.Changed;
            }

            public void RequestGuardedDelete(ulong anchor, IReadOnlyList<ulong> expected) =>
                c.RaiseGuardedDeleteRequested(anchor, new List<ulong>(expected));

            public int ReserveToken() => c.Bridge.NextToken++;

            public void RequestCreate(PrimData data, int token) => c.RaiseCreateRequested(data, token);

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

            public void RequestLink(IReadOnlyList<ulong> members) => c.RaiseLinkRequested(new List<ulong>(members));

            public void RequestUnlink(ulong member) => c.RaiseUnlinkRequested(member);
        }
    }
}
