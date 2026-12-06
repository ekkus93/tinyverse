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
    }

    /// <summary>What <see cref="UndoHistory"/> acts on. The build controller implements it; tests fake it.</summary>
    public interface IUndoTarget
    {
        /// <summary>True if the prim exists and is in (or has just been asked to be in) the given state.</summary>
        bool IsInState(ulong id, in PrimData expected);
        void RequestUpdate(ulong id, PrimData data);
        void RequestDelete(ulong id);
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

        public UndoHistory(int capacity = DefaultCapacity)
        {
            Capacity = Math.Max(1, capacity);
        }

        public int Capacity { get; }
        public int UndoCount => undo.Count;
        public int RedoCount => redo.Count;
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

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
            foreach (var step in redo) Forget(step);
            redo.Clear();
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
            Record(new UndoStep { Kind = UndoKind.Modify, Id = id, Before = before, After = after, Batch = batch });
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
            foreach (var s in redo) Forget(s);
            redo.Clear();
            Changed?.Invoke();
        }

        void Forget(UndoStep s)
        {
            if (s.PendingToken != 0) pending.Remove(s.PendingToken);
            s.PendingToken = 0;
        }

        public UndoResult Undo(IUndoTarget target) => Run(target, undo, redo, true);

        public UndoResult Redo(IUndoTarget target) => Run(target, redo, undo, false);

        UndoResult Run(IUndoTarget target, List<UndoStep> from, List<UndoStep> to, bool isUndo)
        {
            if (from.Count == 0) return UndoResult.Nothing;
            int batch = from[from.Count - 1].Batch;
            if (batch == 0) return RunOne(target, from, to, isUndo);

            // A batch is the run of steps on top that share its number: all or none start, so none is left behind.
            int n = 0;
            for (int i = from.Count - 1; i >= 0 && from[i].Batch == batch; i--)
            {
                if (from[i].PendingToken != 0) return UndoResult.Busy;
                n++;
            }
            var result = UndoResult.Dropped;
            for (int i = 0; i < n; i++)
            {
                var r = RunOne(target, from, to, isUndo);
                if (r == UndoResult.Applied || result != UndoResult.Applied) result = r;
            }
            return result;
        }

        UndoResult RunOne(IUndoTarget target, List<UndoStep> from, List<UndoStep> to, bool isUndo)
        {
            var step = from[from.Count - 1];
            if (step.PendingToken != 0) return UndoResult.Busy;

            if (step.Kind == UndoKind.Link)
            {
                // The state the step expects now: after the action for undo, before it for redo.
                bool expected = isUndo ? step.Linked : !step.Linked;
                if (!target.IsLinked(step.Members, expected)) return Drop(from);
                // Undoing a link unlinks, undoing an unlink links again; redo does what the step did.
                bool linkNow = isUndo ? !step.Linked : step.Linked;
                from.RemoveAt(from.Count - 1);
                to.Add(step);
                if (linkNow) target.RequestLink(step.Members);
                else target.RequestUnlink(step.Members[0]);
                Changed?.Invoke();
                return UndoResult.Applied;
            }

            // Create-undo and Delete-redo remove the prim; Delete-undo and Create-redo recreate it.
            bool removes = (step.Kind == UndoKind.Create) == isUndo;
            if (step.Kind == UndoKind.Modify)
            {
                var expected = isUndo ? step.After : step.Before;
                if (!target.IsInState(step.Id, expected)) return Drop(from);
                var apply = isUndo ? step.Before : step.After;
                apply.Id = step.Id;
                from.RemoveAt(from.Count - 1);
                to.Add(step);
                target.RequestUpdate(step.Id, apply);
            }
            else if (removes)
            {
                var expected = step.Kind == UndoKind.Create ? step.After : step.Before;
                if (!target.IsInState(step.Id, expected)) return Drop(from);
                from.RemoveAt(from.Count - 1);
                to.Add(step);
                // The server deletes a linked prim's whole group with it, so an earlier step of this batch that
                // removed the same group has already removed this one; asking again would fail.
                if (!GroupRemovedInBatch(step, to)) target.RequestDelete(step.Id);
            }
            else
            {
                var data = step.Kind == UndoKind.Create ? step.After : step.Before;
                if (!CanRecreate(data)) return Drop(from);
                data.Id = 0;
                from.RemoveAt(from.Count - 1);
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

        /// <summary>
        /// True when a step of the same batch, already run in this direction, removes a member of the same link
        /// group as <paramref name="step"/> (a removing step: a Create to undo or a Delete to redo).
        /// </summary>
        static bool GroupRemovedInBatch(UndoStep step, List<UndoStep> done)
        {
            ulong group = LinkGroupOf(step);
            if (group == 0 || step.Batch == 0) return false;
            foreach (var other in done)
                if (other.Kind == step.Kind && other.Batch == step.Batch && other.Id != step.Id && LinkGroupOf(other) == group)
                    return true;
            return false;
        }

        static ulong LinkGroupOf(UndoStep step) =>
            step.Kind == UndoKind.Create ? step.After.LinkGroup : step.Before.LinkGroup;

        UndoResult Drop(List<UndoStep> from)
        {
            Forget(from[from.Count - 1]);
            from.RemoveAt(from.Count - 1);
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
            if (step.Kind != UndoKind.Delete || step.Batch == 0 || LinkGroupOf(step) == 0) return;
            foreach (var p in pending.Values)
                if (SameGroup(p, step)) return;
            var ids = new List<ulong>();
            foreach (var s in redo)
                if (SameGroup(s, step) && s.Id != 0) ids.Add(s.Id);
            if (ids.Count > 1) GroupRestored?.Invoke(ids);
        }

        /// <summary>True when both steps are deletes of members of one group, recorded in one batch.</summary>
        static bool SameGroup(UndoStep s, UndoStep step) =>
            s.Kind == step.Kind && s.Batch == step.Batch && LinkGroupOf(s) == LinkGroupOf(step);

        /// <summary>Replaces an id in every step.</summary>
        public void Remap(ulong oldId, ulong newId)
        {
            if (oldId == 0 || oldId == newId) return;
            Remap(undo, oldId, newId);
            Remap(redo, oldId, newId);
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
            pending.Clear();
            Changed?.Invoke();
            Cleared?.Invoke();
        }
    }
}
