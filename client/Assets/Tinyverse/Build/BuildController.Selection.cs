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
            RecordAwaitedCreate(d);
        }

        void OnChanged(PrimData d)
        {
            if (pendingRelink.TryGetValue(d.Id, out var relink) && RelinkLanded(relink))
                foreach (var id in relink) pendingRelink.Remove(id); // seen linked: later changes are other builders'
            Echoes.OnChanged(d);

            // The server linked or unlinked something that touches the selection: select what its group is now.
            if (!dragging && Sel.Members.Count > 0)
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

            if (Sel.Selected == d.Id && !(dragging && dragId == d.Id) && TryGetShownData(d.Id, out var shown))
                SelectedDataChanged?.Invoke(shown);
        }

        void OnRemoved(ulong id)
        {
            if (dragging && dragId == id) EndDragState();
            else RemoveDragMember(id);
            Echoes.Unhold(id);
            Echoes.LastRequested.Remove(id);
            Echoes.DropOptimistic(id);
            pendingDeletes.Remove(id);
            pendingRelink.Remove(id);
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

        /// <summary>The primary dragged prim is gone: the drag ends, and the others stop being held.</summary>
        void EndDragState()
        {
            dragging = false;
            foreach (var m in dragMemberStart) registry.SetLocallyControlled(m.Id, false);
            dragMemberStart.Clear();
            dragMemberLive.Clear();
        }

        void RemoveDragMember(ulong id)
        {
            for (int i = dragMemberStart.Count - 1; i >= 0; i--)
            {
                if (dragMemberStart[i].Id != id) continue;
                dragMemberStart.RemoveAt(i);
                dragMemberLive.RemoveAt(i);
            }
        }
    }
}
