using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// What is selected: the prims clicked (picks), the prims they select (picks plus their group members) and the
    /// primary one, the last pick. Owns the highlight in the registry.
    /// </summary>
    internal sealed class BuildSelection
    {
        readonly BuildController c;

        internal BuildSelection(BuildController c)
        {
            this.c = c;
        }

        internal ulong? Selected;

        // The clicked prims, and the prims they select (picks plus group members); selected is the last pick.
        internal readonly List<ulong> Picks = new List<ulong>();

        internal readonly List<ulong> Members = new List<ulong>();

        internal readonly Dictionary<ulong, ulong> SeenGroup = new Dictionary<ulong, ulong>();

        internal readonly HashSet<ulong> SelectedGroups = new HashSet<ulong>();

        internal ulong? PendingSelect;

        /// <summary>Selects a prim (highlighting it), or clears the selection with null. Unknown ids clear it.</summary>
        internal void Select(ulong? id)
        {
            if (id.HasValue && !c.registry.Contains(id.Value)) id = null;
            if (id == Selected && Picks.Count <= 1) return;
            if (c.Drag.Dragging) c.CancelDrag();
            Picks.Clear();
            if (id.HasValue) Picks.Add(id.Value);
            PendingSelect = null;
            c.Gz.Hovered = BuildHandle.None;
            RebuildSelection();
            c.Gz.Layout();
            RaiseChanged();
        }

        /// <summary>Shift+click: adds the prim (and its group) to the selection, or removes it if it is selected already.</summary>
        internal void TogglePick(ulong id)
        {
            if (!c.registry.Contains(id)) return;
            if (c.Drag.Dragging) c.CancelDrag();
            BuildGroups.TogglePick(Picks, id, c.GroupOfId);
            PendingSelect = null;
            c.Gz.Hovered = BuildHandle.None;
            RebuildSelection();
            c.Gz.Layout();
            RaiseChanged();
        }

        /// <summary>Selects these picks (the last is the primary), skipping ids that are gone or repeated.</summary>
        internal void SelectPicks(IEnumerable<ulong> ids)
        {
            if (c.Drag.Dragging) c.CancelDrag();
            Picks.Clear();
            foreach (var id in ids)
                if (c.registry.Contains(id) && !Picks.Contains(id)) Picks.Add(id);
            PendingSelect = null;
            c.Gz.Hovered = BuildHandle.None;
            RebuildSelection();
            c.Gz.Layout();
            RaiseChanged();
        }

        internal bool AllMembersEditable()
        {
            foreach (var id in Members)
                if (!c.registry.TryGet(id, out var d) || !c.Editable(d)) return false;
            return Members.Count > 0;
        }

        internal void RaiseChanged()
        {
            PrimData? data = null;
            if (Selected.HasValue && c.registry.TryGet(Selected.Value, out var d)) data = d;
            c.RaiseSelectionChanged(data);
        }

        /// <summary>Recomputes what the picks select and moves the highlight to match.</summary>
        internal void RebuildSelection()
        {
            // Picks that are gone drop out; the primary prim is the last one left.
            for (int i = Picks.Count - 1; i >= 0; i--)
                if (!c.registry.Contains(Picks[i])) Picks.RemoveAt(i);
            var next = BuildGroups.Expand(c.registry.All, c.GroupOf, Picks);
            var keep = new HashSet<ulong>(next);
            foreach (var old in Members)
                if (!keep.Contains(old) && c.registry.Contains(old)) c.registry.SetHighlighted(old, false);
            foreach (var id in next) c.registry.SetHighlighted(id, true);
            Members.Clear();
            Members.AddRange(next);
            SeenGroup.Clear();
            SelectedGroups.Clear();
            foreach (var id in Members)
            {
                ulong g = c.GroupOfId(id);
                SeenGroup[id] = g;
                if (g != 0) SelectedGroups.Add(g);
            }
            Selected = Picks.Count > 0 ? Picks[Picks.Count - 1] : (ulong?)null;
        }

        /// <summary>Makes every selected prim a pick, so the selection survives a change of grouping.</summary>
        internal void KeepSelectionAsPicks()
        {
            var primary = Selected;
            Picks.Clear();
            foreach (var id in Members)
                if (id != primary) Picks.Add(id);
            if (primary.HasValue) Picks.Add(primary.Value);
        }
    }
}
