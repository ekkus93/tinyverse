using System;
using System.Collections.Generic;
using System.Linq;
using Tinyverse.World;

namespace Tinyverse.Building
{
    public enum UndoKind
    {
        /// <summary>The user created a prim. Undo deletes it; redo creates it again (new id).</summary>
        Create,
        /// <summary>The user deleted a prim. Undo creates it again (new id); redo deletes it.</summary>
        Delete,
        /// <summary>The user changed a prim. Undo restores <see cref="UndoStep.Before"/>; redo applies <see cref="UndoStep.After"/>.</summary>
        Modify,
        /// <summary>The user linked the prims in <see cref="UndoStep.Members"/>, or dissolved their group. Undo does the opposite.</summary>
        Link,
    }

    /// <summary>One recorded action. Ids are remapped in place when an undo or redo recreates a prim.</summary>
    public sealed class UndoStep
    {
        public UndoKind Kind;
        /// <summary>The prim's current id (0 while it does not exist).</summary>
        public ulong Id;
        /// <summary>State before the action (Delete, Modify).</summary>
        public PrimData Before;
        /// <summary>State after the action (Create, Modify).</summary>
        public PrimData After;
        /// <summary>Non-zero while a create raised by undo/redo awaits its server id.</summary>
        public int PendingToken;
        /// <summary>The script source the prim had when it was last recreated by this step, or null.</summary>
        public string Script;
        /// <summary>Non-zero: steps recorded together (a group moved or deleted) with the same value undo and redo as one.</summary>
        public int Batch;
        /// <summary>Link steps: the prims the action was on.</summary>
        public ulong[] Members;
        /// <summary>Link steps: true if the action linked them, false if it dissolved their group.</summary>
        public bool Linked;
        /// <summary>Update requests still awaiting their reply that were sent for this step (AF4).</summary>
        internal readonly List<UndoTicket> Tickets = new List<UndoTicket>();
        /// <summary>For a step cleared off the redo stack with its undo request unanswered (A1): the step recorded when it was cleared, which it goes back below.</summary>
        internal UndoStep Anchor;
    }

    /// <summary>What an update request sent for a step did: the original edit, or the step's undo or redo.</summary>
    internal enum UndoAction { Edit, Undo, Redo }

    internal struct UndoTicket
    {
        public int Ticket;
        public UndoAction Action;
    }

    public enum UndoResult
    {
        /// <summary>The step's request was raised.</summary>
        Applied,
        /// <summary>Nothing to undo or redo.</summary>
        Nothing,
        /// <summary>The prim was deleted or changed by someone else since; the step was discarded.</summary>
        Dropped,
        /// <summary>The step waits for a server id from an earlier recreate; try again shortly.</summary>
        Busy,
        /// <summary>
        /// A deletion was not sent: the objects' group is not the one the step recorded, or its restoration is still
        /// pending. The step is untouched; <see cref="UndoHistory.LastRefusal"/> says why.
        /// </summary>
        Refused,
    }

    /// <summary>The target's answer to the preflight of a guarded delete.</summary>
    public enum DeleteCheck
    {
        /// <summary>The objects' current group is exactly the expected set.</summary>
        Ok,
        /// <summary>The current group differs from the expected set (someone linked, unlinked or removed members).</summary>
        Changed,
        /// <summary>The expected objects are still being restored or relinked after an undo or redo.</summary>
        Restoring,
    }

    /// <summary>What the registry showed once it settled after a guarded delete got no answer.</summary>
    public enum GuardedDeleteOutcome
    {
        /// <summary>The objects are gone: the deletion happened.</summary>
        Deleted,
        /// <summary>The objects are still there: nothing was deleted.</summary>
        StillThere,
        /// <summary>The server answered nothing more within the bound, the connection still up.</summary>
        NoAnswer,
        /// <summary>The connection was lost and no fresh snapshot arrived within the bound.</summary>
        ConnectionLost,
    }

    /// <summary>What <see cref="UndoHistory"/> acts on. The build controller implements it; tests fake it.</summary>
    public interface IUndoTarget
    {
        /// <summary>True if the prim exists and is in (or has just been asked to be in) the given state.</summary>
        bool IsInState(ulong id, in PrimData expected);
        void RequestUpdate(ulong id, PrimData data);
        /// <summary>
        /// Preflight of a history-driven deletion against the current registry: is the group of the first id exactly
        /// the expected set (all of them, nobody else), and are no restore or relink requests pending for it?
        /// </summary>
        DeleteCheck CheckGuardedDelete(IReadOnlyList<ulong> expected);
        /// <summary>
        /// Deletes the objects only if the server's current group of <paramref name="anchor"/> is exactly the expected
        /// set (which includes it). Never an ordinary delete: that would take the whole current group. The outcome
        /// comes back through <see cref="UndoHistory.NotifyDeleteRefused"/> (refused) or the objects disappearing.
        /// </summary>
        void RequestGuardedDelete(ulong anchor, IReadOnlyList<ulong> expected);
        /// <summary>A fresh, non-zero create request token.</summary>
        int ReserveToken();
        /// <summary>Raises a create with a token from <see cref="ReserveToken"/>. The reply may arrive synchronously.</summary>
        void RequestCreate(PrimData data, int token);
        /// <summary>True if the members are all in one link group (linked) or all unlinked (not linked), as the target last knew.</summary>
        bool IsLinked(IReadOnlyList<ulong> members, bool linked);
        /// <summary>Links the members into one group.</summary>
        void RequestLink(IReadOnlyList<ulong> members);
        /// <summary>Dissolves the group of this member.</summary>
        void RequestUnlink(ulong member);
    }

    /// <summary>
    /// Bounded undo/redo of the local user's own actions. Every undo or redo is only a request: if the prim has
    /// since been deleted or changed by someone else, the step is dropped. A recreated prim gets a new id from
    /// the server; <see cref="NotifyCreated"/> remaps every step that referred to the old one.
    /// </summary>
    public sealed class UndoHistory
    {
        public const int DefaultCapacity = 100;

        readonly List<UndoStep> undo = new List<UndoStep>();
        readonly List<UndoStep> redo = new List<UndoStep>();
        readonly Dictionary<int, UndoStep> pending = new Dictionary<int, UndoStep>();
        // Steps a new action cleared off the redo stack whose undo request is still unanswered (A1). They are not
        // visible, but their request's reply still reconciles the history; a step leaves when its last ticket settles.
        readonly List<UndoStep> orphans = new List<UndoStep>();

        public UndoHistory(int capacity = DefaultCapacity)
        {
            Capacity = Math.Max(1, capacity);
        }

        public int Capacity { get; }
        public int UndoCount => undo.Count;
        public int RedoCount => redo.Count;
        /// <summary>True if there is a step to undo and its unit is not waiting for a guarded delete to settle.</summary>
        public bool CanUndo => undo.Count > 0 && !TopInFlight(undo);
        /// <summary>True if there is a step to redo and its unit is not waiting for a guarded delete to settle.</summary>
        public bool CanRedo => redo.Count > 0 && !TopInFlight(redo);

        /// <summary>True if the run of steps on top of the stack (one step, or its batch) has a guarded delete open.</summary>
        bool TopInFlight(List<UndoStep> stack)
        {
            int batch = stack[stack.Count - 1].Batch;
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                if (batch != 0 && stack[i].Batch != batch) break;
                if (IsInFlight(stack[i])) return true;
                if (batch == 0) break;
            }
            return false;
        }

        /// <summary>The steps, oldest first (for inspection and tests).</summary>
        public IReadOnlyList<UndoStep> UndoSteps => undo;
        public IReadOnlyList<UndoStep> RedoSteps => redo;

        /// <summary>Raised whenever <see cref="CanUndo"/> or <see cref="CanRedo"/> may have changed.</summary>
        public event Action Changed;

        /// <summary>
        /// The script source of a prim by id, as far as the glue knows it (null or empty: none or unknown). Asked
        /// when an undo or redo recreates a prim, with the id the prim had when it was deleted, so a scripted prim
        /// comes back with its script (see <see cref="ScriptRestoreRequested"/>).
        /// </summary>
        public Func<ulong, string> ScriptOf { get; set; }

        /// <summary>
        /// A recreated prim had a script: (new id, source) for the glue to set again. Only the source comes back:
        /// the script's stored data (<c>store.get/set</c>) lived with the deleted object on the server and is lost.
        /// </summary>
        public event Action<ulong, string> ScriptRestoreRequested;

        /// <summary>
        /// The members of a deleted linked group that an undo brought back (their new ids, at least two), once they
        /// are all present again: the glue links them, as the server creates them unlinked.
        /// </summary>
        public event Action<IReadOnlyList<ulong>> GroupRestored;

        public Func<PrimData, bool> CanRestoreOrigin { get; set; }

        public bool CanRecreate(PrimData data)
        {
            var origin = data.EffectiveOrigin;
            return origin.Copy && origin.Transfer && origin.Modify && (CanRestoreOrigin?.Invoke(data) ?? !data.Origin.HasValue);
        }

        public void InvalidateRedo()
        {
            ClearRedo(null);
            Changed?.Invoke();
        }

        public bool RecordCreate(PrimData created, int batch = 0)
        {
            if (!CanRecreate(created)) { InvalidateRedo(); return false; }
            Record(new UndoStep { Kind = UndoKind.Create, Id = created.Id, After = created, Batch = batch });
            return true;
        }

        int lastBatch;

        /// <summary>A fresh batch number: steps recorded with it undo and redo together.</summary>
        public int NextBatch() => ++lastBatch;

        public bool RecordDelete(PrimData before, int batch = 0)
        {
            if (!CanRecreate(before)) { InvalidateRedo(); return false; }
            Record(new UndoStep { Kind = UndoKind.Delete, Id = before.Id, Before = before, Batch = batch });
            return true;
        }

        public void RecordModify(ulong id, PrimData before, PrimData after, int batch = 0)
        {
            before.Id = id;
            after.Id = id;
            var step = new UndoStep { Kind = UndoKind.Modify, Id = id, Before = before, After = after, Batch = batch };
            Record(step);
            Touch(step, UndoAction.Edit);
        }

        // The step whose update request is about to be raised (set just before it, taken by AttachTicket).
        UndoStep touched;
        UndoAction touchedAction;

        void Touch(UndoStep step, UndoAction action)
        {
            touched = step;
            touchedAction = action;
        }

        /// <summary>Ties the update request <paramref name="ticket"/> just raised for <paramref name="id"/> to the step it carries out, if any.</summary>
        internal void AttachTicket(ulong id, int ticket)
        {
            var step = touched;
            touched = null;
            if (step == null || step.Id != id) return;
            step.Tickets.Add(new UndoTicket { Ticket = ticket, Action = touchedAction });
        }

        UndoStep FindTicket(int ticket, out int index)
        {
            foreach (var list in new[] { undo, redo, orphans })
                foreach (var s in list)
                    for (int i = 0; i < s.Tickets.Count; i++)
                        if (s.Tickets[i].Ticket == ticket) { index = i; return s; }
            index = -1;
            return null;
        }

        /// <summary>The server accepted the update request <paramref name="ticket"/>: nothing more to settle for it.</summary>
        internal void SettleAccepted(int ticket)
        {
            var s = FindTicket(ticket, out int i);
            if (s == null) return;
            s.Tickets.RemoveAt(i);
            if (s.Tickets.Count == 0) orphans.Remove(s);
        }

        /// <summary>
        /// The server refused the update request <paramref name="ticket"/>: undoes only what that request did. A refused
        /// edit leaves the history, and the next newer edit of the prim goes back to the state before it (the
        /// committed one). A refused undo or redo puts its step back where it was taken from. Steps of newer
        /// requests are untouched. True if a step was affected.
        /// </summary>
        internal bool SettleRefused(int ticket)
        {
            var s = FindTicket(ticket, out int i);
            if (s == null) return false;
            var action = s.Tickets[i].Action;
            s.Tickets.RemoveAt(i);
            if (orphans.Contains(s))
            {
                if (s.Tickets.Count == 0) orphans.Remove(s);
                if (action != UndoAction.Undo) return false;
                RestoreOrphan(s);
                Changed?.Invoke();
                return true;
            }
            bool inUndo = undo.Contains(s);
            bool inRedo = !inUndo && redo.Contains(s);
            switch (action)
            {
                case UndoAction.Edit:
                    if (inUndo)
                    {
                        int at = undo.IndexOf(s);
                        undo.RemoveAt(at);
                        for (int k = at; k < undo.Count; k++)
                        {
                            var t = undo[k];
                            if (t.Kind != UndoKind.Modify || t.Id != s.Id) continue;
                            if (BuildMath.SameState(t.Before, s.After)) t.Before = s.Before;
                            break;
                        }
                    }
                    else if (inRedo) redo.Remove(s);
                    else return false;
                    break;
                case UndoAction.Undo:
                    if (!inRedo) return false;
                    redo.Remove(s);
                    undo.Add(s);
                    break;
                default:
                    if (!inUndo) return false;
                    undo.Remove(s);
                    redo.Add(s);
                    break;
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// A refused undo of a step a newer action has since cleared off the redo stack: the edit stands, so the step
        /// goes back on the undo stack below the step that cleared it, and the newer step's before-state, recorded
        /// against the undone value, becomes the edit's value.
        /// </summary>
        void RestoreOrphan(UndoStep s)
        {
            var anchor = s.Anchor;
            s.Anchor = null;
            int at = anchor != null ? undo.IndexOf(anchor) : -1;
            if (at < 0) undo.Add(s);
            else undo.Insert(at, s);
            if (s.Kind != UndoKind.Modify) return;
            UndoStep next = null;
            if (anchor != null && (at >= 0 || redo.Contains(anchor))) next = anchor;
            if (next == null || next.Kind != UndoKind.Modify || next.Id != s.Id || !BuildMath.SameState(next.Before, s.Before))
            {
                next = null;
                for (int k = undo.IndexOf(s) + 1; k < undo.Count; k++)
                {
                    var t = undo[k];
                    if (t.Kind == UndoKind.Modify && t.Id == s.Id && BuildMath.SameState(t.Before, s.Before)) { next = t; break; }
                }
            }
            if (next != null) next.Before = s.After;
        }

        /// <summary>A link (linked true) or unlink (false) of the members. Records nothing for fewer than two.</summary>
        public void RecordLink(IReadOnlyList<ulong> members, bool linked, int batch = 0)
        {
            if (members.Count < 2) return;
            Record(new UndoStep { Kind = UndoKind.Link, Id = members[0], Members = members.ToArray(), Linked = linked, Batch = batch });
        }

        void Record(UndoStep step)
        {
            undo.Add(step);
            while (undo.Count > Capacity)
            {
                Forget(undo[0]);
                undo.RemoveAt(0);
            }
            ClearRedo(step);
            Changed?.Invoke();
        }

        /// <summary>
        /// Empties the redo stack. A step whose undo request is unanswered stays attributable to it (A1): if the
        /// server refuses the undo, the step goes back on the undo stack below <paramref name="anchor"/>, the step
        /// that cleared it.
        /// </summary>
        void ClearRedo(UndoStep anchor)
        {
            foreach (var s in redo)
            {
                Forget(s);
                if (!s.Tickets.Exists(t => t.Action == UndoAction.Undo)) continue;
                s.Anchor = anchor;
                orphans.Add(s);
            }
            redo.Clear();
        }

        void Forget(UndoStep s)
        {
            if (s.PendingToken != 0) pending.Remove(s.PendingToken);
            s.PendingToken = 0;
        }

        public UndoResult Undo(IUndoTarget target) => Run(target, undo, redo, true);

        public UndoResult Redo(IUndoTarget target) => Run(target, redo, undo, false);

        /// <summary>Why the last undo or redo left a deletion unsent (null if nothing was refused).</summary>
        public string LastRefusal { get; private set; }

        UndoResult Run(IUndoTarget target, List<UndoStep> from, List<UndoStep> to, bool isUndo)
        {
            LastRefusal = null;
            if (from.Count == 0) return UndoResult.Nothing;
            // The steps to run, top first: one step, or the run of steps on top that share a batch number.
            var run = new List<UndoStep>();
            int batch = from[from.Count - 1].Batch;
            for (int i = from.Count - 1; i >= 0; i--)
            {
                if (batch != 0 && from[i].Batch != batch) break;
                if (from[i].PendingToken != 0 || IsInFlight(from[i])) return UndoResult.Busy;
                run.Add(from[i]);
                if (batch == 0) break;
            }
            var result = UndoResult.Dropped;
            var handled = new HashSet<UndoStep>();
            foreach (var step in run)
            {
                if (!handled.Add(step)) continue;
                UndoResult r;
                if (RemovesPrim(step, isUndo))
                {
                    var unit = UnitOf(step, run);
                    foreach (var u in unit) handled.Add(u);
                    r = RemoveUnit(target, from, to, isUndo, unit);
                }
                else r = RunOne(target, from, to, isUndo, step);
                if (r == UndoResult.Applied || result != UndoResult.Applied) result = r;
            }
            return result;
        }

        /// <summary>Create-undo and Delete-redo remove the prim; the other combinations recreate or modify it.</summary>
        static bool RemovesPrim(UndoStep step, bool isUndo) =>
            (step.Kind == UndoKind.Create || step.Kind == UndoKind.Delete) && (step.Kind == UndoKind.Create) == isUndo;

        /// <summary>
        /// The steps that make up one deletion: the members of one recorded link group (same batch), or the step
        /// alone for a loose prim. A group is deleted whole or not at all.
        /// </summary>
        static List<UndoStep> UnitOf(UndoStep step, List<UndoStep> run)
        {
            var unit = new List<UndoStep> { step };
            ulong group = LinkGroupOf(step);
            if (group == 0 || step.Batch == 0) return unit;
            foreach (var other in run)
                if (other != step && SameGroup(other, step)) unit.Add(other);
            return unit;
        }

        UndoResult RemoveUnit(IUndoTarget target, List<UndoStep> from, List<UndoStep> to, bool isUndo, List<UndoStep> unit)
        {
            string what = isUndo ? "undo" : "redo";
            // Something deleted or changed one of them since: the step can no longer be replayed.
            foreach (var step in unit)
            {
                var expected = step.Kind == UndoKind.Create ? step.After : step.Before;
                if (!target.IsInState(step.Id, expected))
                {
                    foreach (var u in unit) DropStep(from, u);
                    return UndoResult.Dropped;
                }
            }
            var ids = new List<ulong>();
            foreach (var step in unit) ids.Add(step.Id);
            var check = target.CheckGuardedDelete(ids);
            if (check != DeleteCheck.Ok)
            {
                // Nothing is sent and the steps stay where they are: no redo entry claims a deletion.
                LastRefusal = check == DeleteCheck.Restoring
                    ? $"Can't {what} yet: the restored objects are still being linked back together. Try again in a moment."
                    : $"Can't {what}: the objects' link group changed since (someone linked or unlinked them). Nothing was deleted.";
                return UndoResult.Refused;
            }
            var flight = new InFlight { Anchor = ids[0], Ids = new HashSet<ulong>(ids), From = from, To = to, IsUndo = isUndo };
            // In stack order, so a refusal puts them back as they were.
            foreach (var step in from)
                if (unit.Contains(step)) flight.Steps.Add(step);
            foreach (var step in unit)
            {
                from.Remove(step);
                to.Add(step);
            }
            inFlight.Add(flight);
            Changed?.Invoke();
            target.RequestGuardedDelete(ids[0], ids);
            return UndoResult.Applied;
        }

        sealed class InFlight
        {
            public ulong Anchor;
            public HashSet<ulong> Ids;
            public readonly List<UndoStep> Steps = new List<UndoStep>();
            public List<UndoStep> From, To;
            public bool IsUndo;
            /// <summary>
            /// The request got no answer (timeout or lost connection): whether the server deleted the objects is not
            /// known until the glue has seen the registry settle (<see cref="ResolveUnanswered"/>). Removals seen
            /// meanwhile do not decide it: a reconnect empties the registry too.
            /// </summary>
            public bool Unanswered;
            /// <summary>The server's success reply came (<see cref="NotifyDeleteAnswered"/>); the removals may still be on their way.</summary>
            public bool Answered;
            /// <summary>The expected objects seen removed from the registry so far.</summary>
            public readonly HashSet<ulong> Gone = new HashSet<ulong>();
            public bool Complete => Answered && Gone.IsSupersetOf(Ids);
        }

        /// <summary>Guarded deletes sent and not yet seen to succeed or fail.</summary>
        readonly List<InFlight> inFlight = new List<InFlight>();

        /// <summary>
        /// The server refused the guarded delete asked for with this anchor: nothing was deleted, so its steps go
        /// back to where they came from and no step claims the deletion happened.
        /// </summary>
        public bool NotifyDeleteRefused(ulong anchor)
        {
            int i = inFlight.FindIndex(f => f.Anchor == anchor);
            if (i < 0) return false;
            var flight = inFlight[i];
            inFlight.RemoveAt(i);
            foreach (var step in flight.Steps)
                if (flight.To.Remove(step)) flight.From.Add(step);
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// The prim is gone from the registry. A guarded delete that was answered with success settles once all of its
        /// expected objects are gone; one not yet answered stays open, whatever disappears (an unrelated removal, or
        /// a registry reset). One left unanswered waits for <see cref="ResolveUnanswered"/>.
        /// </summary>
        public void NotifyDeleted(ulong id)
        {
            bool changed = false;
            foreach (var f in inFlight.ToArray())
            {
                if (f.Unanswered || !f.Ids.Contains(id)) continue;
                f.Gone.Add(id);
                if (!f.Complete) continue;
                inFlight.Remove(f);
                changed = true;
            }
            if (changed) Changed?.Invoke();
        }

        /// <summary>
        /// The server answered the guarded delete asked for with this anchor with success. True if the request is
        /// settled (all its objects were already seen removed) or no such request is open any more; false if it still
        /// waits for removals.
        /// </summary>
        public bool NotifyDeleteAnswered(ulong anchor)
        {
            var flight = inFlight.Find(f => f.Anchor == anchor);
            if (flight == null) return true;
            if (flight.Unanswered) return false;
            flight.Answered = true;
            if (!flight.Complete) return false;
            inFlight.Remove(flight);
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// The guarded delete asked for with this anchor got no answer (it timed out, or the connection dropped after
        /// it was sent): the server may or may not have deleted the objects. Its steps stay where the request put them,
        /// but cannot be undone or redone (<see cref="UndoResult.Busy"/>) until <see cref="ResolveUnanswered"/>.
        /// False if no such request is waiting (it was already seen to succeed).
        /// </summary>
        public bool NotifyDeleteUnanswered(ulong anchor)
        {
            var flight = inFlight.Find(f => f.Anchor == anchor);
            if (flight == null) return false;
            flight.Unanswered = true;
            return true;
        }

        /// <summary>
        /// Settles an unanswered guarded delete once the registry is known to be current: <paramref name="deleted"/>
        /// true keeps the history as if it succeeded; false puts its steps back, as for a refusal. False if there was
        /// no unanswered request with this anchor; otherwise <paramref name="wasUndo"/> says whether an undo (rather
        /// than a redo) sent it.
        /// </summary>
        public bool ResolveUnanswered(ulong anchor, bool deleted, out bool wasUndo)
        {
            wasUndo = false;
            int i = inFlight.FindIndex(f => f.Anchor == anchor && f.Unanswered);
            if (i < 0) return false;
            var flight = inFlight[i];
            inFlight.RemoveAt(i);
            wasUndo = flight.IsUndo;
            if (!deleted)
                foreach (var step in flight.Steps)
                    if (flight.To.Remove(step)) flight.From.Add(step);
            Changed?.Invoke();
            return true;
        }

        /// <summary>True while a guarded delete that moved this step is open: the step cannot be replayed either way.</summary>
        bool IsInFlight(UndoStep step)
        {
            foreach (var f in inFlight)
                if (f.Steps.Contains(step)) return true;
            return false;
        }

        UndoResult RunOne(IUndoTarget target, List<UndoStep> from, List<UndoStep> to, bool isUndo, UndoStep step)
        {
            if (step.Kind == UndoKind.Link)
            {
                // The state the step expects now: after the action for undo, before it for redo.
                bool expected = isUndo ? step.Linked : !step.Linked;
                if (!target.IsLinked(step.Members, expected)) return DropStep(from, step);
                // Undoing a link unlinks, undoing an unlink links again; redo does what the step did.
                bool linkNow = isUndo ? !step.Linked : step.Linked;
                from.Remove(step);
                to.Add(step);
                if (linkNow) target.RequestLink(step.Members);
                else target.RequestUnlink(step.Members[0]);
                Changed?.Invoke();
                return UndoResult.Applied;
            }

            if (step.Kind == UndoKind.Modify)
            {
                var expected = isUndo ? step.After : step.Before;
                if (!target.IsInState(step.Id, expected)) return DropStep(from, step);
                var apply = isUndo ? step.Before : step.After;
                apply.Id = step.Id;
                from.Remove(step);
                to.Add(step);
                Touch(step, isUndo ? UndoAction.Undo : UndoAction.Redo);
                target.RequestUpdate(step.Id, apply);
                touched = null;
            }
            else
            {
                var data = step.Kind == UndoKind.Create ? step.After : step.Before;
                if (!CanRecreate(data)) return DropStep(from, step);
                data.Id = 0;
                from.Remove(step);
                to.Add(step);
                int token = target.ReserveToken();
                step.PendingToken = token;
                pending[token] = step;
                Changed?.Invoke();
                target.RequestCreate(data, token);
                return UndoResult.Applied;
            }
            Changed?.Invoke();
            return UndoResult.Applied;
        }

        static ulong LinkGroupOf(UndoStep step) =>
            step.Kind == UndoKind.Create ? step.After.LinkGroup : step.Before.LinkGroup;

        UndoResult DropStep(List<UndoStep> from, UndoStep step)
        {
            Forget(step);
            from.Remove(step);
            Changed?.Invoke();
            return UndoResult.Dropped;
        }

        /// <summary>True if the token belongs to a create raised by this history.</summary>
        public bool OwnsToken(int token) => pending.ContainsKey(token);

        /// <summary>A recreate succeeded: every step that referred to the old id now refers to the new one.</summary>
        public bool NotifyCreated(int token, ulong newId)
        {
            if (!pending.TryGetValue(token, out var step)) return false;
            pending.Remove(token);
            step.PendingToken = 0;
            ulong oldId = step.Id;
            // The prim this recreates was last known under oldId; its script (if the glue knew it) comes back too.
            string script = oldId != 0 ? ScriptOf?.Invoke(oldId) : null;
            if (!string.IsNullOrEmpty(script)) step.Script = script;
            else script = step.Script;
            Remap(oldId, newId);
            step.Id = newId; // also covers oldId == 0
            step.Before.Id = newId;
            step.After.Id = newId;
            if (!string.IsNullOrEmpty(script)) ScriptRestoreRequested?.Invoke(newId, script);
            RelinkRestoredGroup(step);
            return true;
        }

        /// <summary>A recreate failed: its step can no longer be replayed and is removed.</summary>
        public bool NotifyCreateFailed(int token)
        {
            if (!pending.TryGetValue(token, out var step)) return false;
            pending.Remove(token);
            step.PendingToken = 0;
            undo.Remove(step);
            redo.Remove(step);
            // The members that did come back are still a group to link, or redo would delete only part of it.
            RelinkRestoredGroup(step);
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// When every member of a deleted group that an undo recreated is back (none still pending), raises
        /// <see cref="GroupRestored"/> with their ids, once. A member that failed to come back is left out.
        /// </summary>
        void RelinkRestoredGroup(UndoStep step)
        {
            if ((step.Kind != UndoKind.Delete && step.Kind != UndoKind.Create) || step.Batch == 0 || LinkGroupOf(step) == 0) return;
            foreach (var p in pending.Values)
                if (SameGroup(p, step)) return;
            // The members recreated together sit on one stack, wherever the run left them.
            var ids = new List<ulong>();
            foreach (var s in undo)
                if (SameGroup(s, step) && s.Id != 0) ids.Add(s.Id);
            foreach (var s in redo)
                if (SameGroup(s, step) && s.Id != 0) ids.Add(s.Id);
            if (ids.Count > 1) GroupRestored?.Invoke(ids);
        }

        /// <summary>True when both steps are creates (or both deletes) of members of one group, recorded in one batch.</summary>
        static bool SameGroup(UndoStep s, UndoStep step) =>
            s.Kind == step.Kind && s.Batch == step.Batch && LinkGroupOf(s) == LinkGroupOf(step);

        /// <summary>Replaces an id in every step.</summary>
        public void Remap(ulong oldId, ulong newId)
        {
            if (oldId == 0 || oldId == newId) return;
            Remap(undo, oldId, newId);
            Remap(redo, oldId, newId);
            Remap(orphans, oldId, newId);
        }

        static void Remap(List<UndoStep> list, ulong oldId, ulong newId)
        {
            foreach (var s in list)
            {
                if (s.Members != null)
                    for (int i = 0; i < s.Members.Length; i++)
                        if (s.Members[i] == oldId) s.Members[i] = newId;
                if (s.Id != oldId) continue;
                s.Id = newId;
                s.Before.Id = newId;
                s.After.Id = newId;
            }
        }

        /// <summary>The server refused the latest request for this prim: forget the newest undo step about it.</summary>
        public bool DropLatest(ulong id)
        {
            for (int i = undo.Count - 1; i >= 0; i--)
            {
                if (undo[i].Id != id || undo[i].PendingToken != 0) continue;
                undo.RemoveAt(i);
                Changed?.Invoke();
                return true;
            }
            return false;
        }

        /// <summary>Raised by <see cref="Clear"/>, so what the owner keeps about the history can go too.</summary>
        public event Action Cleared;

        public void Clear()
        {
            undo.Clear();
            redo.Clear();
            orphans.Clear();
            pending.Clear();
            inFlight.Clear();
            Changed?.Invoke();
            Cleared?.Invoke();
        }
    }
}
