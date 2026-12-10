using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    // Selection (BuildController is split across BuildController*.cs).
    public sealed partial class BuildController
    {
        // ------------------------------------------------------------------ selection

        internal ulong GroupOf(PrimData d) => LinkGroupOf?.Invoke(d) ?? 0;

        internal ulong GroupOfId(ulong id) => registry.TryGet(id, out var d) ? GroupOf(d) : 0;

        void OnAdded(PrimData d)
        {
            if (Sel.PendingSelect == d.Id) Select(d.Id);
            // A new member of a selected group joins the selection.
            else if (GroupOf(d) != 0 && Sel.SelectedGroups.Contains(GroupOf(d)))
            {
                Sel.RebuildSelection();
                Sel.RaiseChanged();
            }
            Bridge.RecordAwaitedCreate(d);
        }

        void OnChanged(PrimData d)
        {
            if (Bridge.PendingRelink.TryGetValue(d.Id, out var relink) && Bridge.RelinkLanded(relink))
                foreach (var id in relink) Bridge.PendingRelink.Remove(id); // seen linked: later changes are other builders'
            Echoes.OnChanged(d);

            // The server linked or unlinked something that touches the selection: select what its group is now.
            if (!Drag.Dragging && Sel.Members.Count > 0)
            {
                ulong g = GroupOf(d);
                bool known = Sel.SeenGroup.TryGetValue(d.Id, out var before);
                if ((known && before != g) || (!known && g != 0 && Sel.SelectedGroups.Contains(g)))
                {
                    Sel.RebuildSelection();
                    Gz.Layout();
                    Sel.RaiseChanged();
                }
            }

            if (Sel.Selected == d.Id && !(Drag.Dragging && Drag.Id == d.Id) && TryGetShownData(d.Id, out var shown))
                SelectedDataChanged?.Invoke(shown);
        }

        void OnRemoved(ulong id)
        {
            if (Drag.Dragging && Drag.Id == id) Drag.EndState();
            else Drag.RemoveMember(id);
            Echoes.Unhold(id);
            Echoes.LastRequested.Remove(id);
            Echoes.DropOptimistic(id);
            Edits.PendingDeletes.Remove(id);
            Bridge.PendingRelink.Remove(id);
            history.NotifyDeleted(id);
            if (Sel.PendingSelect == id) Sel.PendingSelect = null;
            if (Sel.Members.Contains(id) || Sel.Picks.Contains(id))
            {
                Sel.Picks.Remove(id);
                Sel.RebuildSelection();
                Gz.Hovered = BuildHandle.None;
                if (!Sel.Selected.HasValue) Gz.Handles?.Hide();
                Sel.RaiseChanged();
            }
        }

    }
}
