using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// Edits and drags the user made that the server has not echoed yet: the prims held under local control until
    /// the echo (or a timeout), the optimistic state the inspector shows meanwhile, and the last state requested.
    /// </summary>
    internal sealed class BuildEchoes
    {
        readonly BuildController c;

        internal BuildEchoes(BuildController c)
        {
            this.c = c;
        }

        struct PendingRelease
        {
            public ulong Id;
            public PrimData Target;
            public float Deadline;
        }

        readonly List<PendingRelease> releases = new List<PendingRelease>();

        /// <summary>Edits requested and not yet echoed by the server: what the inspector shows meanwhile.</summary>
        struct Optimistic
        {
            public PrimData Data;
            public float Deadline;
        }

        readonly Dictionary<ulong, Optimistic> optimistic = new Dictionary<ulong, Optimistic>();

        internal readonly Dictionary<ulong, PrimData> LastRequested = new Dictionary<ulong, PrimData>();

        /// <summary>Holds a prim under local control until the registry shows <paramref name="target"/> or the timeout passes.</summary>
        internal void Hold(ulong id, PrimData target) =>
            releases.Add(new PendingRelease { Id = id, Target = target, Deadline = c.now + BuildController.ReleaseTimeout });

        /// <summary>Drops the waits for a prim (it stays under local control).</summary>
        internal void Unhold(ulong id)
        {
            for (int i = releases.Count - 1; i >= 0; i--)
                if (releases[i].Id == id) releases.RemoveAt(i);
        }

        internal void DropOptimistic(ulong id) => optimistic.Remove(id);

        /// <summary>Gives back local control of every prim still held (on destroy).</summary>
        internal void ReleaseAll()
        {
            foreach (var p in releases) c.registry.SetLocallyControlled(p.Id, false);
            releases.Clear();
        }

        /// <summary>The registry changed this prim: a matching echo ends the waits for it.</summary>
        internal void OnChanged(PrimData d)
        {
            if (LastRequested.TryGetValue(d.Id, out var lr) && BuildMath.SameState(lr, d))
                LastRequested.Remove(d.Id);
            // The echo of the latest edit: the registry shows it now. An echo of an older edit (two quick ticks)
            // leaves the newer one shown.
            if (optimistic.TryGetValue(d.Id, out var o) && BuildMath.SameState(o.Data, d))
                optimistic.Remove(d.Id);

            for (int i = releases.Count - 1; i >= 0; i--)
            {
                var p = releases[i];
                if (p.Id != d.Id || !BuildMath.SameTransform(p.Target, d)) continue;
                releases.RemoveAt(i);
                c.registry.SetLocallyControlled(d.Id, false);
            }
        }

        /// <summary>The prim is gone: nothing is awaited for it.</summary>
        internal void Forget(ulong id)
        {
            Unhold(id);
            LastRequested.Remove(id);
            optimistic.Remove(id);
            c.Edits.ForgetOutstanding(id);
        }

        /// <summary>
        /// The state to show for a prim: the latest edit this user requested while the server has not yet echoed it
        /// (so a ticked checkbox stays ticked), else the registry's. False if the prim is unknown.
        /// </summary>
        internal bool TryGetShown(ulong id, out PrimData data)
        {
            if (!c.registry.TryGet(id, out data)) return false;
            if (optimistic.TryGetValue(id, out var o) && c.now < o.Deadline)
            {
                var stored = data;
                data = o.Data;
                // The server's own flags are never guessed.
                data.OwnerId = stored.OwnerId;
                data.Scripted = stored.Scripted;
                data.Touchable = stored.Touchable;
            }
            return true;
        }

        internal bool HasUnconfirmed(ulong id) => optimistic.TryGetValue(id, out var o) && c.now < o.Deadline;

        internal bool IsAwaiting(ulong id)
        {
            foreach (var p in releases)
                if (p.Id == id) return true;
            return false;
        }

        /// <summary>Shows <paramref name="data"/> for the prim until the server echoes it (or the timeout).</summary>
        internal void Expect(ulong id, PrimData data)
        {
            data.Id = id;
            optimistic[id] = new Optimistic { Data = data, Deadline = c.now + BuildController.OptimisticTimeout };
        }

        internal void ProcessTimeouts()
        {
            for (int i = releases.Count - 1; i >= 0; i--)
            {
                var p = releases[i];
                if (c.now < p.Deadline) continue;
                releases.RemoveAt(i);
                if (!(c.Drag.Dragging && c.Drag.Id == p.Id)) c.registry.SetLocallyControlled(p.Id, false);
            }
            if (optimistic.Count == 0) return;
            List<ulong> expired = null;
            foreach (var kv in optimistic)
                if (c.now >= kv.Value.Deadline) (expired ??= new List<ulong>()).Add(kv.Key);
            if (expired == null) return;
            foreach (var id in expired)
            {
                // No echo in time (refused silently, or changed by the server): show the server's state again.
                optimistic.Remove(id);
                if (c.Sel.Selected == id && !(c.Drag.Dragging && c.Drag.Id == id) && c.registry.TryGet(id, out var d)) c.RaiseSelectedDataChanged(d);
            }
        }
    }
}
