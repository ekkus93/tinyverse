using System;
using System.Collections.Generic;
using System.Linq;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// What every avatar wears (SPEC 19.5), kept in one place: the worn list of each avatar as the server last
    /// announced it, and the shapes drawn for it under the avatar's attachment points. The shapes are drawn by an
    /// <see cref="ObjectRegistry"/> parented under the point's holder (the same drawing as world objects), then
    /// stripped of their colliders: worn items are visual only, except that an item with a script that reacts to
    /// touches (<see cref="CanTouch"/>) keeps a trigger collider on each shape so a click can find it (SPEC 19.6).
    /// Triggers never block, are never physics, and are only seen by the touch ray.
    /// </summary>
    public sealed class WornAvatars
    {
        sealed class Drawn
        {
            public ulong ItemId;
            public bool Touchable;
            /// <summary>The members whose script handles touch (SPEC 19.6.1), ascending.</summary>
            public List<uint> TouchMembers = new List<uint>();
            public List<P.ObjectSpec> Specs;
            public ObjectRegistry Registry;
        }

        sealed class AvatarState
        {
            public List<P.InventoryItem> Items = new List<P.InventoryItem>();
            public AvatarAttachments Target;
            public readonly Dictionary<AttachPoint, Drawn> Drawn = new Dictionary<AttachPoint, Drawn>();
        }

        readonly Dictionary<ulong, AvatarState> avatars = new Dictionary<ulong, AvatarState>();

        /// <summary>The rule for touching a worn item: only an item whose script reacts to touches is sent.</summary>
        public static bool CanTouch(P.InventoryItem item) => item != null && item.Touchable;

        /// <summary>Whether the shapes drawn for a worn item carry (trigger) colliders: exactly when it can be touched.</summary>
        public static bool HasColliders(P.InventoryItem item) => CanTouch(item);

        /// <summary>The worn item the avatar wears with this id, or null.</summary>
        public P.InventoryItem FindWorn(ulong itemId)
        {
            foreach (var s in avatars.Values)
                foreach (var i in s.Items)
                    if (i.Id == itemId) return i;
            return null;
        }

        /// <summary>Whether a collider is one of a touchable worn item's: its id and the position of its wearer.</summary>
        public bool TryResolve(Collider collider, out ulong itemId, out Vector3 wearerPosition, out uint member)
        {
            itemId = 0;
            wearerPosition = default;
            member = 0;
            if (collider == null) return false;
            foreach (var s in avatars.Values)
            {
                if (s.Target == null) continue;
                foreach (var d in s.Drawn.Values)
                {
                    if (!d.Touchable || !d.Registry.TryGetId(collider, out var prim)) continue;
                    itemId = d.ItemId;
                    wearerPosition = s.Target.transform.position;
                    member = MemberTouched(d, prim);
                    return true;
                }
            }
            return false;
        }

        /// <summary>The member a click on the drawn prim <paramref name="prim"/> touches: the prim's own member (prims
        /// are numbered from 1 in the item's order), or the item's first touchable member if that one does not react.</summary>
        static uint MemberTouched(Drawn d, ulong prim)
        {
            uint member = (uint)(prim - 1);
            if (d.TouchMembers.Count == 0 || d.TouchMembers.Contains(member)) return member;
            return d.TouchMembers[0];
        }

        /// <summary>How many colliders the shapes drawn for the item on a point of an avatar have.</summary>
        public int DrawnColliders(ulong avatarId, AttachPoint point)
        {
            if (!avatars.TryGetValue(avatarId, out var s) || !s.Drawn.TryGetValue(point, out var d) || s.Target == null) return 0;
            var holder = s.Target.Holder(point);
            return holder == null ? 0 : holder.GetComponentsInChildren<Collider>().Count(c => c.enabled);
        }

        /// <summary>Finds the attachment points of an avatar (the local one or a remote one); null while it has none.</summary>
        public Func<ulong, AvatarAttachments> Resolve { get; set; }

        /// <summary>What the avatar wears, as last announced.</summary>
        public IReadOnlyList<P.InventoryItem> ItemsOf(ulong avatarId) =>
            avatars.TryGetValue(avatarId, out var s) ? s.Items : (IReadOnlyList<P.InventoryItem>)Array.Empty<P.InventoryItem>();

        /// <summary>The holder an item is drawn under on an avatar, or null.</summary>
        public Transform HolderOf(ulong avatarId, AttachPoint point) =>
            avatars.TryGetValue(avatarId, out var s) && s.Drawn.ContainsKey(point) ? s.Target?.Holder(point) : null;

        /// <summary>How many shapes are drawn for the item on a point of an avatar.</summary>
        public int DrawnShapes(ulong avatarId, AttachPoint point) =>
            avatars.TryGetValue(avatarId, out var s) && s.Drawn.TryGetValue(point, out var d) ? d.Registry.Count : 0;

        /// <summary>Replaces the avatar's worn list (AvatarWorn, AvatarInfo) and draws it.</summary>
        public void Set(ulong avatarId, IEnumerable<P.InventoryItem> items)
        {
            var s = StateOf(avatarId);
            s.Items = new List<P.InventoryItem>();
            if (items != null)
                foreach (var i in items)
                    if (i != null && ProtoConvert.ToAttachPoint(i.WornAt) != AttachPoint.None) s.Items.Add(i);
            Apply(avatarId);
        }

        /// <summary>Puts one item of the avatar into its list (the owner's InventoryUpdated); not worn means off.</summary>
        public void Update(ulong avatarId, P.InventoryItem item)
        {
            if (item == null) return;
            var s = StateOf(avatarId);
            var list = s.Items.Where(i => i.Id != item.Id).ToList();
            if (ProtoConvert.ToAttachPoint(item.WornAt) != AttachPoint.None)
            {
                list.RemoveAll(i => i.WornAt == item.WornAt);
                list.Add(item);
            }
            s.Items = list;
            Apply(avatarId);
        }

        /// <summary>An item left the avatar's list (deleted, given away).</summary>
        public void RemoveItem(ulong avatarId, ulong itemId)
        {
            if (!avatars.TryGetValue(avatarId, out var s)) return;
            if (s.Items.RemoveAll(i => i.Id == itemId) > 0) Apply(avatarId);
        }

        /// <summary>Draws the avatar's list under its attachment points; call again when its body was built anew.</summary>
        public void Apply(ulong avatarId)
        {
            if (!avatars.TryGetValue(avatarId, out var s)) return;
            var target = Resolve?.Invoke(avatarId);
            if (target != s.Target)
            {
                // A new body: whatever hung on the old one went with it.
                s.Drawn.Clear();
                s.Target = target;
            }
            if (target == null) return;

            var want = new Dictionary<AttachPoint, P.InventoryItem>();
            foreach (var i in s.Items) want[ProtoConvert.ToAttachPoint(i.WornAt)] = i;

            foreach (var point in s.Drawn.Keys.Where(p => !want.ContainsKey(p)).ToList())
            {
                target.Unmount(point);
                s.Drawn.Remove(point);
            }
            foreach (var kv in want)
            {
                var point = kv.Key;
                var item = kv.Value;
                var fit = ProtoConvert.ToFit(item);
                if (s.Drawn.TryGetValue(point, out var d) && d.ItemId == item.Id && d.Touchable == item.Touchable && d.TouchMembers.SequenceEqual(item.TouchableMembers) && d.Specs.SequenceEqual(item.Objects) && target.Holder(point) != null)
                {
                    target.Mount(point, fit); // the same item: only its fit may have changed
                    continue;
                }
                target.Unmount(point);
                var holder = target.Mount(point, fit);
                s.Drawn[point] = new Drawn { ItemId = item.Id, Touchable = item.Touchable, TouchMembers = item.TouchableMembers.ToList(), Specs = item.Objects.ToList(), Registry = Draw(holder, item) };
            }
        }

        /// <summary>The avatar left or was rebuilt: forget its list. Its body, and the shapes on it, are gone with it.</summary>
        public void Forget(ulong avatarId) => avatars.Remove(avatarId);

        /// <summary>Forget everybody (a new Welcome); unmounts the shapes of avatars that still have bodies.</summary>
        public void Clear()
        {
            foreach (var s in avatars.Values)
                if (s.Target != null) s.Target.UnmountAll();
            avatars.Clear();
        }

        AvatarState StateOf(ulong avatarId)
        {
            if (!avatars.TryGetValue(avatarId, out var s)) avatars[avatarId] = s = new AvatarState();
            return s;
        }

        static ObjectRegistry Draw(Transform holder, P.InventoryItem item)
        {
            var registry = new ObjectRegistry(holder);
            ulong n = 0;
            foreach (var spec in item.Objects)
            {
                var prim = ProtoConvert.ToPrim(new P.ObjectInfo { Id = ++n, Spec = spec });
                // Visual only: no floating text, no seat, no water, no script.
                prim.Text = "";
                prim.Seat = false;
                prim.Water = false;
                prim.Solid = false;
                prim.Scripted = false;
                prim.Touchable = false;
                registry.Upsert(prim);
                var go = registry.GetGameObject(prim.Id);
                if (go == null) continue;
                if (HasColliders(item)) continue;
                foreach (var c in go.GetComponents<Collider>())
                {
                    c.enabled = false;
                    if (Application.isPlaying) UnityEngine.Object.Destroy(c);
                    else UnityEngine.Object.DestroyImmediate(c);
                }
            }
            return registry;
        }
    }
}
