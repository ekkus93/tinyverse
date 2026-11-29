using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// Measurements of a posed humanoid's skin, for authoring and checking the sitting pose: where the flesh under
    /// the hips is, and whether the hands rest on the thighs or sink into them. Bakes the skinned meshes and reads
    /// their bone weights, so it needs readable meshes (the editor; not a player build).
    /// </summary>
    public static class SeatedMeasure
    {
        /// <summary>
        /// World positions of the vertices of <paramref name="renderers"/> whose strongest bone passes
        /// <paramref name="bone"/>, as posed now.
        /// </summary>
        public static List<Vector3> Vertices(IEnumerable<SkinnedMeshRenderer> renderers, Func<Transform, bool> bone, Mesh scratch)
        {
            var result = new List<Vector3>();
            foreach (var smr in renderers)
            {
                if (smr == null || smr.sharedMesh == null) continue;
                var weights = smr.sharedMesh.boneWeights;
                var bones = smr.bones;
                if (weights.Length == 0) continue;
                smr.BakeMesh(scratch, true);
                var m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                var v = scratch.vertices;
                for (int i = 0; i < v.Length && i < weights.Length; i++)
                {
                    var w = weights[i];
                    int best = w.boneIndex0;
                    float bw = w.weight0;
                    if (w.weight1 > bw) { best = w.boneIndex1; bw = w.weight1; }
                    if (w.weight2 > bw) { best = w.boneIndex2; bw = w.weight2; }
                    if (w.weight3 > bw) best = w.boneIndex3;
                    if (best < 0 || best >= bones.Length || bones[best] == null || !bone(bones[best])) continue;
                    result.Add(m.MultiplyPoint3x4(v[i]));
                }
            }
            return result;
        }

        /// <summary>Whether <paramref name="t"/> is <paramref name="ancestor"/> or below it.</summary>
        public static bool IsUnder(Transform t, Transform ancestor)
        {
            for (var p = t; p != null; p = p.parent)
                if (p == ancestor) return true;
            return false;
        }

        /// <summary>
        /// How a hand rests on its thigh: the least height of any hand vertex above the thigh's surface right under
        /// it (within <paramref name="radius"/> horizontally), metres. Negative: the hand sinks in that deep. NaN when
        /// no part of the hand is over the thigh.
        /// </summary>
        public static float HandOnThigh(Animator animator, IEnumerable<SkinnedMeshRenderer> renderers, bool left, Mesh scratch, float radius = 0.015f)
        {
            var hand = animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            var thigh = animator.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
            var list = new List<SkinnedMeshRenderer>(renderers);
            var h = Vertices(list, b => IsUnder(b, hand), scratch);
            var t = Vertices(list, b => b == thigh, scratch);
            float best = float.PositiveInfinity;
            float r2 = radius * radius;
            foreach (var p in h)
            {
                float top = float.NegativeInfinity;
                foreach (var q in t)
                {
                    float dx = p.x - q.x, dz = p.z - q.z;
                    if (dx * dx + dz * dz <= r2 && q.y > top) top = q.y;
                }
                if (top > float.NegativeInfinity) best = Mathf.Min(best, p.y - top);
            }
            return float.IsPositiveInfinity(best) ? float.NaN : best;
        }

        /// <summary>
        /// The lowest point of the seated body's buttocks and thighs (vertices of the hips and both thighs), as a
        /// height in world space: what rests on the seat.
        /// </summary>
        public static float SeatContact(Animator animator, IEnumerable<SkinnedMeshRenderer> renderers, Mesh scratch)
        {
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var l = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            var r = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            float lowest = float.PositiveInfinity;
            foreach (var p in Vertices(renderers, b => b == hips || b == l || b == r, scratch))
                lowest = Mathf.Min(lowest, p.y);
            return lowest;
        }
    }
}
