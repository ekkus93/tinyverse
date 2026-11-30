using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// The places on an avatar where worn items hang (SPEC 19.5). <see cref="Mount"/> gives the holder transform of
    /// a point, under the point's bone, at the point's default place with the fit on top; whoever draws the item
    /// parents its shapes under that holder. The holder follows the bone as the avatar animates, and is hidden with
    /// the body (first person). Visual only: nothing here has a collider.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AvatarAttachments : MonoBehaviour
    {
        sealed class Slot
        {
            public Transform Holder;
            public Transform Bone;      // null: the avatar root
            public AttachmentPlace Fit = AttachmentPlace.Identity;
        }

        readonly Dictionary<AttachPoint, Slot> slots = new Dictionary<AttachPoint, Slot>();
        // bone -> rotation from the bone's frame to the avatar's, captured when the bone was first seen (a fresh figure is at rest).
        readonly Dictionary<Transform, Quaternion> rest = new Dictionary<Transform, Quaternion>();
        IAvatarVisual visual;
        bool shown = true;

        public static AvatarAttachments Add(GameObject avatarRoot, IAvatarVisual visual)
        {
            var a = avatarRoot.GetComponent<AvatarAttachments>();
            if (a == null) a = avatarRoot.AddComponent<AvatarAttachments>();
            a.SetVisual(visual);
            return a;
        }

        /// <summary>The visual may have a new figure: the points find their bones again.</summary>
        public void SetVisual(IAvatarVisual v)
        {
            visual = v;
            foreach (var p in AttachmentRules.All) Capture(BoneOf(p));
            foreach (var kv in slots) Refresh(kv.Key, kv.Value);
        }

        /// <summary>The points that have a holder now.</summary>
        public IEnumerable<AttachPoint> Mounted => slots.Keys;

        /// <summary>The holder of a point, or null while nothing is mounted there.</summary>
        public Transform Holder(AttachPoint point) => slots.TryGetValue(point, out var s) ? s.Holder : null;

        /// <summary>The bone a point is on now; null for a figure without a skeleton (the holder then hangs on the avatar's root).</summary>
        public Transform BoneOf(AttachPoint point)
        {
            var human = (visual as HumanAvatarVisual)?.Figure;
            if (human == null) return null;
            var pick = AttachmentRules.PickBone(point, b => human.GetBone(b) != null);
            return pick.HasValue ? human.GetBone(pick.Value) : null;
        }

        /// <summary>Makes (or moves) the holder of a point and places it with the fit. Returns the holder.</summary>
        public Transform Mount(AttachPoint point, AttachmentPlace fit)
        {
            if (point == AttachPoint.None) return null;
            if (!slots.TryGetValue(point, out var slot))
            {
                var go = new GameObject("Worn " + point);
                slot = new Slot { Holder = go.transform, Bone = BoneOf(point) };
                Capture(slot.Bone);
                go.SetActive(shown);
                slots[point] = slot;
            }
            slot.Fit = fit;
            Place(point, slot);
            return slot.Holder;
        }

        /// <summary>Removes the holder of a point, with everything under it.</summary>
        public void Unmount(AttachPoint point)
        {
            if (!slots.TryGetValue(point, out var slot)) return;
            slots.Remove(point);
            if (slot.Holder != null) Destroy(slot.Holder.gameObject);
        }

        public void UnmountAll()
        {
            foreach (var s in slots.Values)
                if (s.Holder != null) Destroy(s.Holder.gameObject);
            slots.Clear();
        }

        void Capture(Transform bone)
        {
            if (bone != null && !rest.ContainsKey(bone)) rest[bone] = Quaternion.Inverse(bone.rotation) * transform.rotation;
        }

        // A swapped figure has new bones: move the holder to the new one.
        void Refresh(AttachPoint point, Slot slot)
        {
            if (slot.Holder == null) return;
            var bone = BoneOf(point);
            if (bone == slot.Bone && slot.Holder.parent != null) return;
            Capture(bone);
            slot.Bone = bone;
            Place(point, slot);
        }

        void Place(AttachPoint point, Slot slot)
        {
            var place = AttachmentRules.Compose(AttachmentRules.DefaultPlace(point), slot.Fit);
            var holder = slot.Holder;
            if (slot.Bone == null)
            {
                float h = visual != null ? visual.Height : 1.8f;
                holder.SetParent(transform, false);
                holder.SetLocalPositionAndRotation(AttachmentRules.FallbackAnchor(point, h) + place.Position, place.Rotation);
                holder.localScale = place.Scale;
                return;
            }
            holder.SetParent(slot.Bone, false);
            float boneScale = slot.Bone.lossyScale.x / Mathf.Max(1e-6f, transform.lossyScale.x);
            var local = AttachmentRules.ToBoneLocal(place, rest.TryGetValue(slot.Bone, out var q) ? q : Quaternion.identity, boneScale);
            holder.SetLocalPositionAndRotation(local.Position, local.Rotation);
            holder.localScale = local.Scale;
        }

        void LateUpdate()
        {
            if (slots.Count == 0) return;
            bool visible = visual == null || VisibleOf(visual);
            foreach (var kv in slots)
            {
                Refresh(kv.Key, kv.Value);
                if (visible != shown && kv.Value.Holder != null) kv.Value.Holder.gameObject.SetActive(visible);
            }
            shown = visible;
        }

        static bool VisibleOf(IAvatarVisual v)
        {
            if (v is HumanAvatarVisual h) return h.Visible;
            if (v is PlaceholderAvatarVisual p) return p.Visible;
            return true;
        }
    }
}
