using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>A place on the body where an item is worn (SPEC 19.5). The numbers are the protocol's AttachPoint.</summary>
    public enum AttachPoint
    {
        None = 0,
        Head = 1,
        LeftHand = 2,
        RightHand = 3,
        Back = 4,
        Chest = 5,
    }

    /// <summary>A place relative to a point: a position in metres, a rotation and a scale.</summary>
    public struct AttachmentPlace
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;

        public AttachmentPlace(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            Position = position;
            Rotation = rotation;
            Scale = scale;
        }

        public static AttachmentPlace Identity => new AttachmentPlace(Vector3.zero, Quaternion.identity, Vector3.one);
    }

    /// <summary>
    /// The pure rules of where worn items sit: which bone each point is on, the default place of each point, and
    /// how a fit combines with it. Every offset is in the avatar's own frame at rest (x right, y up, z forward),
    /// measured from the bone, so a rig's bone axes do not matter.
    /// </summary>
    public static class AttachmentRules
    {
        public static readonly AttachPoint[] All = { AttachPoint.Head, AttachPoint.LeftHand, AttachPoint.RightHand, AttachPoint.Back, AttachPoint.Chest };

        /// <summary>
        /// The default place of each point: where an item with the identity fit sits, relative to the point's bone,
        /// in the avatar's rest frame. The one table to tune.
        /// </summary>
        public static Vector3 DefaultOffset(AttachPoint point)
        {
            switch (point)
            {
                case AttachPoint.Head: return new Vector3(0f, 0.15f, 0f);       // a hat: just above the head bone
                case AttachPoint.LeftHand: return new Vector3(-0.08f, 0f, 0f); // the palm, out along the arm (left is -x)
                case AttachPoint.RightHand: return new Vector3(0.08f, 0f, 0f);
                case AttachPoint.Back: return new Vector3(0f, 0.10f, -0.15f);   // behind the spine, a little above it
                case AttachPoint.Chest: return new Vector3(0f, 0.02f, 0.14f);   // in front of the chest
                default: return Vector3.zero;
            }
        }

        /// <summary>The default rotation of a point: none for every point for now.</summary>
        public static Quaternion DefaultRotation(AttachPoint point) => Quaternion.identity;

        public static AttachmentPlace DefaultPlace(AttachPoint point) =>
            new AttachmentPlace(DefaultOffset(point), DefaultRotation(point), Vector3.one);

        /// <summary>The humanoid bones a point may sit on, best first; the first one the rig has is used.</summary>
        public static HumanBodyBones[] BoneCandidates(AttachPoint point)
        {
            switch (point)
            {
                case AttachPoint.Head: return new[] { HumanBodyBones.Head, HumanBodyBones.Neck };
                case AttachPoint.LeftHand: return new[] { HumanBodyBones.LeftHand, HumanBodyBones.LeftLowerArm };
                case AttachPoint.RightHand: return new[] { HumanBodyBones.RightHand, HumanBodyBones.RightLowerArm };
                case AttachPoint.Chest: return new[] { HumanBodyBones.UpperChest, HumanBodyBones.Chest, HumanBodyBones.Spine };
                case AttachPoint.Back: return new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Hips };
                default: return new HumanBodyBones[0];
            }
        }

        /// <summary>The first candidate bone that exists, using <paramref name="has"/> to ask; null if none.</summary>
        public static HumanBodyBones? PickBone(AttachPoint point, System.Func<HumanBodyBones, bool> has)
        {
            foreach (var b in BoneCandidates(point))
                if (has(b)) return b;
            return null;
        }

        /// <summary>Where a point is on a figure without a skeleton, as a position in the avatar root's frame.</summary>
        public static Vector3 FallbackAnchor(AttachPoint point, float height)
        {
            switch (point)
            {
                case AttachPoint.Head: return new Vector3(0f, height - 0.15f, 0f);
                case AttachPoint.LeftHand: return new Vector3(-0.35f, height * 0.5f, 0f);
                case AttachPoint.RightHand: return new Vector3(0.35f, height * 0.5f, 0f);
                case AttachPoint.Back: return new Vector3(0f, height * 0.68f, 0f);
                case AttachPoint.Chest: return new Vector3(0f, height * 0.72f, 0f);
                default: return Vector3.zero;
            }
        }

        /// <summary>A fit's rotation: an all-zero or non-finite quaternion is none.</summary>
        public static Quaternion NormalRotation(Quaternion q)
        {
            float len = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (len < 1e-6f || float.IsNaN(len) || float.IsInfinity(len)) return Quaternion.identity;
            return new Quaternion(q.x / len, q.y / len, q.z / len, q.w / len);
        }

        /// <summary>A fit's scale: an axis of zero (unset) reads as 1.</summary>
        public static Vector3 NormalScale(Vector3 s) =>
            new Vector3(s.x == 0f ? 1f : s.x, s.y == 0f ? 1f : s.y, s.z == 0f ? 1f : s.z);

        /// <summary>
        /// The fit on top of the default place, in the avatar's rest frame: the fit's position and rotation are
        /// relative to the default place; its scale is the item's scale.
        /// </summary>
        public static AttachmentPlace Compose(AttachmentPlace defaultPlace, AttachmentPlace fit)
        {
            var rot = NormalRotation(defaultPlace.Rotation);
            return new AttachmentPlace(
                defaultPlace.Position + rot * fit.Position,
                rot * NormalRotation(fit.Rotation),
                NormalScale(fit.Scale));
        }

        /// <summary>
        /// A place in the avatar's rest frame as the local place under a bone. <paramref name="boneToAvatar"/> is
        /// the rotation from the bone's frame to the avatar's, captured at rest; <paramref name="boneScale"/> is how
        /// much bigger the bone's space is than the avatar's (rigs are often scaled).
        /// </summary>
        public static AttachmentPlace ToBoneLocal(AttachmentPlace place, Quaternion boneToAvatar, float boneScale)
        {
            float k = boneScale > 1e-6f ? 1f / boneScale : 1f;
            return new AttachmentPlace(boneToAvatar * place.Position * k, boneToAvatar * place.Rotation, place.Scale * k);
        }
    }
}
