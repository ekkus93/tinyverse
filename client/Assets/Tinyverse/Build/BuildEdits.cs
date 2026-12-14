using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// What the user does to the selected prims: edits from the inspector and the colour and material buttons,
    /// delete, take into the inventory, link and unlink. Validates against the limits and permissions, records undo
    /// steps and raises the intent events through the controller.
    /// </summary>
    internal sealed class BuildEdits
    {
        readonly BuildController c;

        internal BuildEdits(BuildController c)
        {
            this.c = c;
        }

        // Delete requests in flight: the request's id -> every prim it takes with it.
        internal readonly Dictionary<ulong, List<ulong>> PendingDeletes = new Dictionary<ulong, List<ulong>>();

        // Update requests sent and not yet answered, oldest first, by prim: what each asked for (AF4). A reply settles
        // only its own request; the newest one still outstanding decides what the prim shows meanwhile.
        struct Outstanding
        {
            public int Ticket;
            public PrimData Data;
        }

        const int MaxOutstandingPerPrim = 64;
        readonly Dictionary<ulong, List<Outstanding>> outstanding = new Dictionary<ulong, List<Outstanding>>();
        int lastTicket;

        /// <summary>Numbers an update request about to be raised, and ties it to the undo step it carries out.</summary>
        internal int Issue(ulong id, PrimData data)
        {
            int ticket = ++lastTicket;
            if (!outstanding.TryGetValue(id, out var list)) outstanding[id] = list = new List<Outstanding>();
            list.Add(new Outstanding { Ticket = ticket, Data = data });
            if (list.Count > MaxOutstandingPerPrim) list.RemoveAt(0);
            c.history.AttachTicket(id, ticket);
            return ticket;
        }

        /// <summary>
        /// Ends the update request <paramref name="ticket"/>. True if it was the newest outstanding one for the prim
        /// (so its refusal changes what the prim shows); <paramref name="newer"/> is then the newest older one still
        /// outstanding, if any.
        /// </summary>
        internal bool Settle(ulong id, int ticket, out PrimData? newer)
        {
            newer = null;
            if (!outstanding.TryGetValue(id, out var list)) return false;
            int at = list.FindIndex(o => o.Ticket == ticket);
            if (at < 0) return false;
            bool newest = at == list.Count - 1;
            list.RemoveAt(at);
            if (list.Count == 0) outstanding.Remove(id);
            else if (newest) newer = list[list.Count - 1].Data;
            return newest;
        }

        internal void ForgetOutstanding(ulong id) => outstanding.Remove(id);

        /// <summary>Requests a change of the selected prim with undo, showing transform changes at once.</summary>
        internal void RequestEdit(PrimData before, PrimData after, int batch = 0)
        {
            c.history.RecordModify(before.Id, before, after, batch);
            RequestUpdate(before.Id, after);
        }

        internal void RequestUpdate(ulong id, PrimData data)
        {
            data.Id = id;
            if (c.registry.TryGet(id, out var stored) && !BuildMath.SameTransform(stored, data))
            {
                c.registry.SetLocallyControlled(id, true);
                c.Drag.ApplyTransform(data);
                c.Echoes.Unhold(id);
                c.Echoes.Hold(id, data);
            }
            c.Echoes.LastRequested[id] = data;
            c.Echoes.Expect(id, data);
            if (c.Sel.Selected == id) c.RaiseSelectedDataChanged(data);
            c.RaiseUpdateRequested(id, data);
        }

        internal bool TryEditableSelection(out PrimData data)
        {
            data = default;
            if (!c.Sel.Selected.HasValue || !c.registry.TryGet(c.Sel.Selected.Value, out var stored)) return false;
            if (!c.Editable(stored))
            {
                c.Refuse("You can't edit this object.");
                return false;
            }
            // Edits build on the edits still waiting for their echo, so a second quick change keeps the first.
            c.TryGetShownData(c.Sel.Selected.Value, out data);
            return true;
        }

        /// <summary>Applies <see cref="CurrentColor"/> to the selected prim.</summary>
        internal void ApplyColorToSelection()
        {
            if (!TryEditableSelection(out var d)) return;
            if (c.Sel.Members.Count > 1 && !c.Sel.AllMembersEditable())
            {
                c.Refuse("You can't edit all of these objects.");
                return;
            }
            // A group is coloured as a whole.
            int batch = c.Sel.Members.Count > 1 ? c.history.NextBatch() : 0;
            foreach (var id in c.Sel.Members)
            {
                if (!c.TryGetShownData(id, out var m) || m.Color == c.CurrentColor) continue;
                var after = m;
                after.Color = c.CurrentColor;
                RequestEdit(m, after, batch);
            }
        }

        /// <summary>Applies <see cref="CurrentMaterial"/> to the selected prim.</summary>
        internal void ApplyMaterialToSelection()
        {
            if (!TryEditableSelection(out var d)) return;
            if (c.Sel.Members.Count > 1 && !c.Sel.AllMembersEditable())
            {
                c.Refuse("You can't edit all of these objects.");
                return;
            }
            int batch = c.Sel.Members.Count > 1 ? c.history.NextBatch() : 0;
            foreach (var id in c.Sel.Members)
            {
                if (!c.TryGetShownData(id, out var m) || m.Material == c.CurrentMaterial) continue;
                var after = m;
                after.Material = c.CurrentMaterial;
                RequestEdit(m, after, batch);
            }
        }

        /// <summary>
        /// The inspector edited the selected prim (any fields: transform, name, flags, colour, material, shape).
        /// Validated against the limits; refused values raise <see cref="Refused"/> and change nothing.
        /// </summary>
        internal void SetSelectedData(PrimData data)
        {
            if (c.Drag.Dragging) return;
            if (!TryEditableSelection(out var d)) return;
            data.Id = d.Id;
            data.OwnerId = d.OwnerId;
            data.Rotation = BuildMath.Normalised(data.Rotation);
            data.Name = data.Name ?? "";
            if (data.Name.Length > BuildController.MaxNameLength)
            {
                c.Refuse($"Names are at most {BuildController.MaxNameLength} characters.");
                return;
            }
            data.Text = data.Text ?? "";
            if (data.Text.Length > c.MaxTextLength)
            {
                c.Refuse($"Floating text is at most {c.MaxTextLength} characters.");
                return;
            }
            // Only the server sets these.
            data.Scripted = d.Scripted;
            data.Touchable = d.Touchable;
            if (!IsFinite(data.Position) || !BuildMath.InBounds(data.Position, c.limits.BoundsMin, c.limits.BoundsMax))
            {
                c.Refuse("That position is outside the world bounds.");
                return;
            }
            if (!IsFinite(data.Scale) || !BuildMath.ScaleInLimits(data.Scale, c.limits.MinScale, c.limits.MaxScale))
            {
                c.Refuse($"Sizes must be between {c.limits.MinScale:0.##} and {c.limits.MaxScale:0.##} m.");
                return;
            }
            if ((int)data.Shape < 0 || (int)data.Shape > (int)PrimShape.Plane) data.Shape = d.Shape;
            if ((int)data.Material < 0 || (int)data.Material > (int)PrimMaterial.Emissive) data.Material = d.Material;
            if (BuildMath.SameState(d, data)) return;
            if (c.Sel.Members.Count > 1)
            {
                // Typed values of a group: every member takes the same change as the selected prim (moved, turned, sized).
                if (!c.Sel.AllMembersEditable())
                {
                    c.Refuse("You can't edit all of these objects.");
                    return;
                }
                var edits = new List<(PrimData before, PrimData after)>();
                foreach (var id in c.Sel.Members)
                {
                    if (!c.TryGetShownData(id, out var m)) continue;
                    var after = data;
                    if (id != d.Id && !BuildGroups.TryTransformed(m, d, data, c.limits, out after))
                    {
                        c.Refuse("A member of the group would go past the size limits.");
                        return;
                    }
                    if (BuildMath.SameState(m, after)) continue;
                    edits.Add((m, after));
                }
                int batch = c.history.NextBatch();
                foreach (var (before, after) in edits) RequestEdit(before, after, batch);
                return;
            }
            RequestEdit(d, data);
        }

        /// <summary>Sets the selected prim's floating text (undoable, like a name change). Empty removes it.</summary>
        internal void SetSelectedText(string text)
        {
            if (!c.Sel.Selected.HasValue || !c.TryGetShownData(c.Sel.Selected.Value, out var d)) return;
            d.Text = text ?? "";
            SetSelectedData(d);
        }

        static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        /// <summary>
        /// Deletes the selected prims (undoable): one request per group or loose prim, and every member is recorded for
        /// undo. The selection clears when the server removes them.
        /// </summary>
        /// <summary>Why the selection can not be taken into the inventory, or <see cref="TakeBlock.None"/>.</summary>
        internal TakeBlock SelectionTakeBlock
        {
            get
            {
                if (!c.Sel.Selected.HasValue || !c.registry.TryGet(c.Sel.Selected.Value, out _)) return TakeBlock.NothingSelected;
                foreach (var id in c.Sel.Members)
                {
                    if (!c.registry.TryGet(id, out var d)) continue;
                    if (c.CanTake != null && !c.CanTake(d)) return TakeBlock.NotYours;
                }
                if (c.InventoryHasRoom != null && !c.InventoryHasRoom()) return TakeBlock.InventoryFull;
                return TakeBlock.None;
            }
        }

        /// <summary>Asks the server to move the selected prim, with its group, into the inventory.</summary>
        internal void TakeSelection()
        {
            if (c.Drag.Dragging || !c.Sel.Selected.HasValue) return;
            var block = SelectionTakeBlock;
            if (block != TakeBlock.None)
            {
                c.Refuse(BuildTypes.TakeBlockText(block));
                return;
            }
            c.RaiseTakeRequested(c.Sel.Selected.Value);
        }

        internal void DeleteSelection()
        {
            if (c.Drag.Dragging) return;
            if (!TryEditableSelection(out _)) return;
            if (c.Sel.Members.Count > 1 && !c.Sel.AllMembersEditable())
            {
                c.Refuse("You can't edit all of these objects.");
                return;
            }
            var all = new List<ulong>(c.Sel.Members);
            var units = BuildGroups.Units(all, c.GroupOfId);
            int batch = all.Count > 1 ? c.history.NextBatch() : 0;
            bool restorable = true;
            foreach (var id in all)
                if (c.registry.TryGet(id, out var data) && !c.history.CanRecreate(data)) restorable = false;
            if (restorable)
            {
                foreach (var id in all)
                    if (c.registry.TryGet(id, out var m))
                    {
                        m.LinkGroup = c.GroupOf(m);
                        c.history.RecordDelete(m, batch);
                    }
            }
            else
            {
                c.history.InvalidateRedo();
                c.Refuse("This deletion cannot be undone while preserving the objects' creator and permissions.");
            }
            foreach (var unit in units)
            {
                var taken = new List<ulong>();
                ulong g = c.GroupOfId(unit);
                foreach (var id in all)
                    if (id == unit || (g != 0 && c.GroupOfId(id) == g)) taken.Add(id);
                PendingDeletes[unit] = taken;
            }
            foreach (var unit in units) c.RaiseDeleteRequested(unit);
        }

        /// <summary>Links the selected prims (two or more, not already one group) into a group.</summary>
        internal void LinkSelection()
        {
            if (c.Drag.Dragging) return;
            if (c.Sel.Members.Count < 2)
            {
                c.Refuse("Pick two or more objects to link (Shift+click adds one).");
                return;
            }
            if (c.SelectionIsGroup) return;
            if (!c.Sel.AllMembersEditable())
            {
                c.Refuse("You can't edit all of these objects.");
                return;
            }
            c.Sel.KeepSelectionAsPicks();
            c.history.RecordLink(c.Sel.Members, true);
            c.RaiseLinkRequested(new List<ulong>(c.Sel.Members));
        }

        /// <summary>Dissolves the selected group. Its members stay selected, as separate objects.</summary>
        internal void UnlinkSelection()
        {
            if (c.Drag.Dragging || !c.Sel.Selected.HasValue || !c.SelectionIsGroup) return;
            if (!c.Sel.AllMembersEditable())
            {
                c.Refuse("You can't edit all of these objects.");
                return;
            }
            c.Sel.KeepSelectionAsPicks();
            c.history.RecordLink(new List<ulong>(c.Sel.Members), false);
            c.RaiseUnlinkRequested(c.Sel.Selected.Value);
        }
    }
}
