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

        /// <summary>Selects a prim (highlighting it), or clears the selection with null. Unknown ids clear it.</summary>
        public void Select(ulong? id)
        {
            if (id.HasValue && !registry.Contains(id.Value)) id = null;
            if (id == selected && picks.Count <= 1) return;
            if (dragging) CancelDrag();
            picks.Clear();
            if (id.HasValue) picks.Add(id.Value);
            pendingSelect = null;
            hovered = BuildHandle.None;
            RebuildSelection();
            LayoutGizmo();
            RaiseSelectionChanged();
        }

        /// <summary>Shift+click: adds the prim (and its group) to the selection, or removes it if it is selected already.</summary>
        public void TogglePick(ulong id)
        {
            if (!registry.Contains(id)) return;
            if (dragging) CancelDrag();
            BuildGroups.TogglePick(picks, id, GroupOfId);
            pendingSelect = null;
            hovered = BuildHandle.None;
            RebuildSelection();
            LayoutGizmo();
            RaiseSelectionChanged();
        }

        ulong GroupOf(PrimData d) => LinkGroupOf?.Invoke(d) ?? 0;

        ulong GroupOfId(ulong id) => registry.TryGet(id, out var d) ? GroupOf(d) : 0;

        bool AllMembersEditable()
        {
            foreach (var id in members)
                if (!registry.TryGet(id, out var d) || !Editable(d)) return false;
            return members.Count > 0;
        }

        void RaiseSelectionChanged()
        {
            PrimData? data = null;
            if (selected.HasValue && registry.TryGet(selected.Value, out var d)) data = d;
            SelectionChanged?.Invoke(data);
        }

        /// <summary>Recomputes what the picks select and moves the highlight to match.</summary>
        void RebuildSelection()
        {
            // Picks that are gone drop out; the primary prim is the last one left.
            for (int i = picks.Count - 1; i >= 0; i--)
                if (!registry.Contains(picks[i])) picks.RemoveAt(i);
            var next = BuildGroups.Expand(registry.All, GroupOf, picks);
            var keep = new HashSet<ulong>(next);
            foreach (var old in members)
                if (!keep.Contains(old) && registry.Contains(old)) registry.SetHighlighted(old, false);
            foreach (var id in next) registry.SetHighlighted(id, true);
            members.Clear();
            members.AddRange(next);
            seenGroup.Clear();
            selectedGroups.Clear();
            foreach (var id in members)
            {
                ulong g = GroupOfId(id);
                seenGroup[id] = g;
                if (g != 0) selectedGroups.Add(g);
            }
            selected = picks.Count > 0 ? picks[picks.Count - 1] : (ulong?)null;
        }

        void OnAdded(PrimData d)
        {
            if (pendingSelect == d.Id) Select(d.Id);
            // A new member of a selected group joins the selection.
            else if (GroupOf(d) != 0 && selectedGroups.Contains(GroupOf(d)))
            {
                RebuildSelection();
                RaiseSelectionChanged();
            }
            RecordAwaitedCreate(d);
        }

        void OnChanged(PrimData d)
        {
            if (pendingRelink.TryGetValue(d.Id, out var relink) && RelinkLanded(relink))
                foreach (var id in relink) pendingRelink.Remove(id); // seen linked: later changes are other builders'
            if (lastRequested.TryGetValue(d.Id, out var lr) && BuildMath.SameState(lr, d))
                lastRequested.Remove(d.Id);
            // The echo of the latest edit: the registry shows it now. An echo of an older edit (two quick ticks)
            // leaves the newer one shown.
            if (optimistic.TryGetValue(d.Id, out var o) && BuildMath.SameState(o.Data, d))
                optimistic.Remove(d.Id);

            for (int i = pendingReleases.Count - 1; i >= 0; i--)
            {
                var p = pendingReleases[i];
                if (p.Id != d.Id || !BuildMath.SameTransform(p.Target, d)) continue;
                pendingReleases.RemoveAt(i);
                registry.SetLocallyControlled(d.Id, false);
            }

            // The server linked or unlinked something that touches the selection: select what its group is now.
            if (!dragging && members.Count > 0)
            {
                ulong g = GroupOf(d);
                bool known = seenGroup.TryGetValue(d.Id, out var before);
                if ((known && before != g) || (!known && g != 0 && selectedGroups.Contains(g)))
                {
                    RebuildSelection();
                    LayoutGizmo();
                    RaiseSelectionChanged();
                }
            }

            if (selected == d.Id && !(dragging && dragId == d.Id) && TryGetShownData(d.Id, out var shown))
                SelectedDataChanged?.Invoke(shown);
        }

        void OnRemoved(ulong id)
        {
            if (dragging && dragId == id) EndDragState();
            else RemoveDragMember(id);
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
                if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
            lastRequested.Remove(id);
            optimistic.Remove(id);
            pendingDeletes.Remove(id);
            pendingRelink.Remove(id);
            history.NotifyDeleted(id);
            if (pendingSelect == id) pendingSelect = null;
            if (members.Contains(id) || picks.Contains(id))
            {
                picks.Remove(id);
                RebuildSelection();
                hovered = BuildHandle.None;
                if (!selected.HasValue) gizmo?.Hide();
                RaiseSelectionChanged();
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
