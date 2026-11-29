using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tinyverse.Avatars.Editor
{
    /// <summary>
    /// Writes <c>Animations/Sit.anim</c>, our own sitting loop (no third-party source; the animation library's
    /// clips in the project have no sitting pose): upright on a chair, thighs level and a little apart, lower legs
    /// hanging down and slightly forward, soles flat, hands resting palms-down on the thighs, with slow breathing, a
    /// gentle look around and a slight shift of the shoulders. Like <see cref="IdleClipAuthor"/> it is a humanoid
    /// muscle clip, so it retargets onto every body. The leg and arm muscles are solved on the reference body for
    /// those geometric aims (thigh and shin angles, sole pitch, where the wrists rest), not guessed. The body does
    /// not move in the loop, so the hips stay on the seat; <see cref="HumanFigure"/> places the hip joints on the
    /// seat point at run time from the pose as drawn, whatever the body's proportions. The foot IK goals are keyed
    /// from the pose itself (normalised, so they scale with each body); the clip plays with foot IK like the others.
    /// Every curve is a sum of sines whose periods divide <see cref="Length"/>, so the loop has no seam.
    /// <code>Unity -batchmode -nographics -quit -projectPath client -executeMethod Tinyverse.Avatars.Editor.SitClipAuthor.Author</code>
    /// </summary>
    public static class SitClipAuthor
    {
        /// <summary>Loop length, seconds: three breaths and one slow look around.</summary>
        public const float Length = 12f;

        private const int SampleRate = 30;
        private const string Target = AvatarAssetTool.AnimationsFolder + "/Sit.anim";
        private const string ReferenceModel = AvatarAssetTool.ModernModels + "/Body_masculine.fbx";
        private const string CalibrationClip = AvatarAssetTool.AnimationsFolder + "/Walk.anim";

        /// <summary>Thighs rise this much from the hip to the knee, degrees (a seat a little lower than the knee).</summary>
        public const float ThighRise = 0f;

        /// <summary>Shins lean forward from the knee to the ankle this much, degrees.</summary>
        public const float ShinLean = 6f;

        /// <summary>Knees apart, centre to centre, as a multiple of the distance between the hip joints.</summary>
        public const float KneeWidth = 1.35f;

        /// <summary>The ankles are this far outside the knees, metres.</summary>
        public const float FeetOutside = 0.025f;

        /// <summary>Where the wrists rest: this far along the thigh from hip to knee, and this high above the hip joint (metres).</summary>
        public const float WristAlongThigh = 0.55f, WristAboveHip = 0.13f;

        /// <summary>The wrists rest this far outside the knee line, metres.</summary>
        public const float WristOutside = 0.015f;

        /// <summary>The hand's lowest point this far above the thigh's surface under it, metres (resting, not sunk in).</summary>
        public const float HandRest = 0.002f;

        /// <summary>The middle finger's base this far below the wrist joint, metres: the hand drapes over the thigh.</summary>
        public const float KnuckleDrop = 0.03f;

        /// <summary>Height of the toe joint above the sole, metres on the reference body (a flat foot).</summary>
        private const float ToeAboveSole = 0.009f;

        /// <summary>Where the hip joints are drawn in the clip, metres above the root (a 0.45 m chair).</summary>
        private const float ClipHipHeight = 0.55f;

        /// <summary>The upper body and fingers, in muscle units; the legs and arms are solved.</summary>
        private static readonly (string muscle, float value)[] RestPose =
        {
            ("Spine Front-Back", 0.1f), ("Chest Front-Back", 0.04f), ("UpperChest Front-Back", 0.02f),
            ("Neck Nod Down-Up", -0.05f), ("Head Nod Down-Up", -0.2f),
            ("Both Upper Leg Twist In-Out", 0.0f), ("Both Lower Leg Twist In-Out", 0f), ("Both Foot Twist In-Out", 0f),
            ("Both Toes Up-Down", 0f),
            ("Both Shoulder Down-Up", -0.15f), ("Both Shoulder Front-Back", 0.1f),
            ("Both Arm Twist In-Out", 0f), ("Both Hand In-Out", 0.0f),
            // Fingers lying nearly flat on the thigh (see IdleClipAuthor for the scale), nearly parallel (the spreads undo the model's fanned rest pose): the
            // hand rests, it does not grip.
            ("Both Thumb 1 Stretched", 0.3f), ("Both Thumb Spread", -0.2f), ("Both Thumb 2 Stretched", 0.5f), ("Both Thumb 3 Stretched", 0.55f),
            ("Both Index 1 Stretched", 0.65f), ("Both Index Spread", -0.5f), ("Both Index 2 Stretched", 0.65f), ("Both Index 3 Stretched", 0.75f),
            ("Both Middle 1 Stretched", 0.6f), ("Both Middle Spread", -0.1f), ("Both Middle 2 Stretched", 0.6f), ("Both Middle 3 Stretched", 0.7f),
            ("Both Ring 1 Stretched", 0.55f), ("Both Ring Spread", -0.85f), ("Both Ring 2 Stretched", 0.55f), ("Both Ring 3 Stretched", 0.65f),
            ("Both Little 1 Stretched", 0.5f), ("Both Little Spread", -0.35f), ("Both Little 2 Stretched", 0.5f), ("Both Little 3 Stretched", 0.6f),
        };

        /// <summary>
        /// Slow motion on top of the pose: (muscle, amplitude, cycles per loop, phase in cycles). Breathing is three
        /// cycles per loop (4 s); the look around and a slight lean one (12 s). Only the upper body moves, so the
        /// hips stay put and the hands stay on the thighs (the arm muscles are not moved).
        /// </summary>
        private static readonly (string muscle, float amplitude, int cycles, float phase)[] Motion =
        {
            ("Chest Front-Back", -0.02f, 3, 0f), ("UpperChest Front-Back", -0.025f, 3, 0f), ("Neck Nod Down-Up", 0.012f, 3, 0f),
            ("Head Turn Left-Right", 0.09f, 1, 0f), ("Neck Turn Left-Right", 0.04f, 1, 0f), ("Head Nod Down-Up", 0.03f, 2, 0.15f),
            ("Spine Left-Right", 0.008f, 1, 0.25f), ("Chest Left-Right", 0.006f, 1, 0.25f), ("Head Tilt Left-Right", -0.02f, 1, 0.3f),
        };

        public static void Author()
        {
            var report = new StringBuilder();
            var go = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(ReferenceModel));
            try
            {
                var animator = go.GetComponent<Animator>();
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.applyRootMotion = false;
                float s = animator.humanScale;
                var (goalRot, goalOffset) = IdleClipAuthor.Calibrate(animator);
                var muscles = Pose(animator, report, out var body);

                var lFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                var rFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                var footGoals = new[] { IdleClipAuthor.GoalOf(lFoot, goalRot, goalOffset), IdleClipAuthor.GoalOf(rFoot, goalRot, goalOffset) };

                var clip = new AnimationClip { name = "Sit", frameRate = SampleRate };
                var curves = new Dictionary<string, List<Keyframe>>();
                void Key(string attr, float t, float v, float slope)
                {
                    if (!curves.TryGetValue(attr, out var keys)) curves[attr] = keys = new List<Keyframe>();
                    keys.Add(new Keyframe(t, v, slope, slope));
                }
                int frames = Mathf.RoundToInt(Length * SampleRate);
                const float h = 1e-3f;
                var (goalL, goalLQ) = IdleClipAuthor.StoredGoal(footGoals[0], body, Quaternion.identity, s);
                var (goalR, goalRQ) = IdleClipAuthor.StoredGoal(footGoals[1], body, Quaternion.identity, s);
                for (int f = 0; f <= frames; f++)
                {
                    float t = f * Length / frames;
                    var m = MusclesAt(muscles, t);
                    var mNext = MusclesAt(muscles, t + h);
                    for (int i = 0; i < m.Length; i++) Key(IdleClipAuthor.ClipName(HumanTrait.MuscleName[i]), t, m[i], (mNext[i] - m[i]) / h);
                    KeyVector("RootT", body);
                    KeyQuat("RootQ", Quaternion.identity);
                    KeyVector("LeftFootT", goalL);
                    KeyQuat("LeftFootQ", goalLQ);
                    KeyVector("RightFootT", goalR);
                    KeyQuat("RightFootQ", goalRQ);

                    void KeyVector(string name, Vector3 v)
                    {
                        Key(name + ".x", t, v.x, 0f);
                        Key(name + ".y", t, v.y, 0f);
                        Key(name + ".z", t, v.z, 0f);
                    }
                    void KeyQuat(string name, Quaternion q)
                    {
                        Key(name + ".x", t, q.x, 0f);
                        Key(name + ".y", t, q.y, 0f);
                        Key(name + ".z", t, q.z, 0f);
                        Key(name + ".w", t, q.w, 0f);
                    }
                }
                foreach (var kv in curves)
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), kv.Key), new AnimationCurve(kv.Value.ToArray()));

                var walk = AssetDatabase.LoadAssetAtPath<AnimationClip>(CalibrationClip);
                var settings = AnimationUtility.GetAnimationClipSettings(walk);
                settings.startTime = 0f;
                settings.stopTime = Length;
                settings.loopTime = true;
                settings.loopBlend = false;
                settings.cycleOffset = 0f;
                settings.level = 0f;
                AnimationUtility.SetAnimationClipSettings(clip, settings);

                AssetDatabase.DeleteAsset(Target);
                AssetDatabase.CreateAsset(clip, Target);
                AssetDatabase.SaveAssets();
                report.AppendLine($"wrote {Target}: {clip.length:0.00} s, human {clip.humanMotion}, {curves.Count} curves, {frames + 1} keys each");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
            Debug.Log("[SitClipAuthor]\n" + report);
        }

        // ---------------------------------------------------------------- solving the pose

        /// <summary>Solves the sitting pose on <paramref name="animator"/>'s body; returns its muscles and (normalised) body position.</summary>
        private static float[] Pose(Animator animator, StringBuilder report, out Vector3 bodyPosition)
        {
            float s = animator.humanScale;
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            var m = new float[HumanTrait.MuscleCount];
            foreach (var (muscle, value) in RestPose)
                foreach (var name in IdleClipAuthor.Sides(muscle))
                    m[IdleClipAuthor.Muscle(name)] = value;
            var pose = new HumanPose { bodyPosition = new Vector3(0f, 1f, 0f), bodyRotation = Quaternion.identity, muscles = m };
            void Apply() => handler.SetHumanPose(ref pose);

            Transform B(HumanBodyBones b) => animator.GetBoneTransform(b);
            var lHip = B(HumanBodyBones.LeftUpperLeg);
            var rHip = B(HumanBodyBones.RightUpperLeg);
            var lKnee = B(HumanBodyBones.LeftLowerLeg);
            var rKnee = B(HumanBodyBones.RightLowerLeg);
            var lFoot = B(HumanBodyBones.LeftFoot);
            var lToes = B(HumanBodyBones.LeftToes);
            var lHand = B(HumanBodyBones.LeftHand);
            var lMiddle = B(HumanBodyBones.LeftMiddleProximal);
            var lIndex = B(HumanBodyBones.LeftIndexProximal);
            var lLittle = B(HumanBodyBones.LeftLittleProximal);
            var lThumb = B(HumanBodyBones.LeftThumbProximal);

            void Set(string both, float v)
            {
                foreach (var n in IdleClipAuthor.Sides(both)) pose.muscles[IdleClipAuthor.Muscle(n)] = v;
            }
            float Get(string side) => pose.muscles[IdleClipAuthor.Muscle(side)];

            Apply();
            float hipWidth = Vector3.Distance(lHip.position, rHip.position);
            float thighLen = Vector3.Distance(lHip.position, lKnee.position);
            float shinLen = Vector3.Distance(lKnee.position, lFoot.position);

            // Legs: thigh angle, knee spread (twice, as they interact), shin angle, sole pitch.
            for (int pass = 0; pass < 3; pass++)
            {
                Root("Both Upper Leg Front-Back", v =>
                {
                    Set("Both Upper Leg Front-Back", v);
                    Apply();
                    return lKnee.position.y - lHip.position.y - thighLen * Mathf.Sin(ThighRise * Mathf.Deg2Rad);
                }, () => lKnee.position.z > lHip.position.z + 0.5f * thighLen, report);
                Root("Both Upper Leg In-Out", v =>
                {
                    Set("Both Upper Leg In-Out", v);
                    Apply();
                    return (rKnee.position.x - lKnee.position.x) - hipWidth * KneeWidth;
                }, () => true, report);
            }
            for (int pass = 0; pass < 2; pass++)
            {
                Root("Both Lower Leg Stretch", v =>
                {
                    Set("Both Lower Leg Stretch", v);
                    Apply();
                    return (lFoot.position.z - lKnee.position.z) - shinLen * Mathf.Sin(ShinLean * Mathf.Deg2Rad);
                }, () => lFoot.position.y < lKnee.position.y - 0.5f * shinLen, report);
                // The feet under the knees, a little outside them: the thigh's twist swings the shin sideways.
                Root("Both Upper Leg Twist In-Out", v =>
                {
                    Set("Both Upper Leg Twist In-Out", v);
                    Apply();
                    return (lFoot.position.x - lKnee.position.x) + FeetOutside;
                }, () => Mathf.Abs(lFoot.position.x - lKnee.position.x) < 0.1f, report);
            }
            float soleDrop = animator.leftFeetBottomHeight;
            Root("Both Foot Up-Down", v =>
            {
                Set("Both Foot Up-Down", v);
                Apply();
                return (lFoot.position.y - lToes.position.y) - (soleDrop - ToeAboveSole);
            }, () => lToes.position.z > lFoot.position.z, report);

            // Height: hip joints at ClipHipHeight.
            Apply();
            pose.bodyPosition.y += (ClipHipHeight - 0.5f * (lHip.position.y + rHip.position.y)) / s;
            Apply();

            // Arms: the left wrist onto its resting point by Arm Down-Up, Arm Front-Back and Forearm Stretch
            // (damped Gauss-Newton on a numeric Jacobian), palms turned down, the hand draped forward; the right arm
            // mirrors it. The wrist's height is then corrected from the skin until the palm just rests on the thigh.
            string[] arm = { "Both Arm Down-Up", "Both Arm Front-Back", "Both Forearm Stretch" };
            var x = new[] { -0.5f, 0.5f, 0.4f };
            Vector3 Wrist(float[] v)
            {
                for (int i = 0; i < 3; i++) Set(arm[i], Mathf.Clamp(v[i], -1f, 1f));
                Apply();
                return lHand.position;
            }
            var renderers = animator.GetComponentsInChildren<SkinnedMeshRenderer>();
            var scratch = new Mesh();
            float lift = WristAboveHip;
            for (int round = 0; round < 6; round++)
            {
                var hip = lHip.position;
                var knee = lKnee.position;
                var aim = new Vector3(knee.x - WristOutside, hip.y + lift, Vector3.Lerp(hip, knee, WristAlongThigh).z);
                for (int it = 0; it < 60; it++)
                {
                    var e = aim - Wrist(x);
                    if (e.magnitude < 3e-4f) break;
                    var J = new Vector3[3];
                    var at = Wrist(x);
                    for (int i = 0; i < 3; i++)
                    {
                        var xp = (float[])x.Clone();
                        xp[i] += 1e-3f;
                        J[i] = (Wrist(xp) - at) / 1e-3f;
                    }
                    // Solve (JᵀJ + λI) dx = Jᵀe.
                    var a = new float[3, 3];
                    var b = new float[3];
                    for (int i = 0; i < 3; i++)
                    {
                        b[i] = Vector3.Dot(J[i], e);
                        for (int j = 0; j < 3; j++) a[i, j] = Vector3.Dot(J[i], J[j]) + (i == j ? 1e-4f : 0f);
                    }
                    var dx = Solve3(a, b);
                    for (int i = 0; i < 3; i++) x[i] = Mathf.Clamp(x[i] + Mathf.Clamp(dx[i], -0.2f, 0.2f), -1f, 1f);
                }
                Wrist(x);
                // Palms down: the knuckles level across the hand, the thumb on the inside (toward +x for the left hand).
                Root("Both Forearm Twist In-Out", v =>
                {
                    Set("Both Forearm Twist In-Out", v);
                    Apply();
                    return lIndex.position.y - lLittle.position.y;
                }, () => lThumb.position.x > lLittle.position.x && lMiddle.position.y < lHand.position.y + 0.02f, report);
                // The hand drapes forward over the thigh.
                Root("Both Hand Down-Up", v =>
                {
                    Set("Both Hand Down-Up", v);
                    Apply();
                    return lMiddle.position.y - (lHand.position.y - KnuckleDrop);
                }, () => lMiddle.position.z > lHand.position.z, report);
                Apply();
                float rest = SeatedMeasure.HandOnThigh(animator, renderers, true, scratch);
                report.AppendLine($"round {round}: wrist {lift:0.000} above the hips, aim {aim:F3}, wrist {lHand.position:F3}, hand over thigh {rest * 100f:0.0} cm; " +
                                  $"arm down-up {x[0]:0.000}, front-back {x[1]:0.000}, forearm stretch {x[2]:0.000}");
                if (float.IsNaN(rest)) break;
                if (Mathf.Abs(rest - HandRest) < 0.002f) break;
                lift += HandRest - rest;
            }
            Object.DestroyImmediate(scratch);

            var hipMid = 0.5f * (lHip.position + rHip.position);
            report.AppendLine($"reference {ReferenceModel}: humanScale {s:0.0000}, hip width {hipWidth:0.000}, thigh {thighLen:0.000}, shin {shinLen:0.000}");
            report.AppendLine($"hips {hipMid:F3}, left knee {lKnee.position:F3}, left ankle {lFoot.position:F3}, toes {lToes.position:F3}");
            report.AppendLine($"thigh rise {Mathf.Asin((lKnee.position.y - lHip.position.y) / thighLen) * Mathf.Rad2Deg:0.0} deg, " +
                              $"knee bend {Vector3.Angle(lKnee.position - lHip.position, lFoot.position - lKnee.position):0.0} deg, " +
                              $"knees apart {(rKnee.position.x - lKnee.position.x):0.000} m, sole below hips {hipMid.y - (lFoot.position.y - soleDrop):0.000} m");
            report.AppendLine($"hand {lHand.position:F3}, middle knuckle {lMiddle.position:F3}, thumb {lThumb.position:F3}");
            var solved = new StringBuilder();
            foreach (var n in new[] { "Left Upper Leg Front-Back", "Left Upper Leg In-Out", "Left Lower Leg Stretch", "Left Foot Up-Down", "Left Forearm Twist In-Out", "Left Hand Down-Up" })
                solved.Append($"{n} {Get(n):0.000}; ");
            report.AppendLine(solved.ToString());
            bodyPosition = pose.bodyPosition;
            return (float[])pose.muscles.Clone();
        }

        /// <summary>
        /// Sets one muscle (both sides) to a root of <paramref name="f"/> in [-1, 1] at which <paramref name="valid"/>
        /// holds: scans for sign changes, then bisects the first valid one. Leaves the muscle unchanged (and says so)
        /// when there is none.
        /// </summary>
        private static void Root(string muscle, Func<float, float> f, Func<bool> valid, StringBuilder report)
        {
            const int steps = 80;
            float prev = f(-1f);
            float found = float.NaN;
            for (int i = 1; i <= steps && float.IsNaN(found); i++)
            {
                float hi = -1f + 2f * i / steps, lo = hi - 2f / steps;
                float cur = f(hi);
                if (Mathf.Sign(cur) != Mathf.Sign(prev))
                {
                    float a = lo, fa = prev, b = hi;
                    for (int k = 0; k < 40; k++)
                    {
                        float mid = 0.5f * (a + b), fm = f(mid);
                        if (Mathf.Sign(fm) == Mathf.Sign(fa)) { a = mid; fa = fm; }
                        else b = mid;
                    }
                    float r = 0.5f * (a + b);
                    f(r);
                    if (valid()) found = r;
                    else f(hi);
                }
                prev = cur;
            }
            if (float.IsNaN(found))
            {
                report.AppendLine($"WARNING: no valid root for {muscle}; left at the last value scanned");
                return;
            }
            f(found);
            report.AppendLine($"{muscle} = {found:0.0000}");
        }

        private static float[] Solve3(float[,] a, float[] b)
        {
            float det = Det(a);
            var x = new float[3];
            if (Mathf.Abs(det) < 1e-12f) return x;
            for (int c = 0; c < 3; c++)
            {
                var m = (float[,])a.Clone();
                for (int r = 0; r < 3; r++) m[r, c] = b[r];
                x[c] = Det(m) / det;
            }
            return x;
        }

        private static float Det(float[,] m) =>
            m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) -
            m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) +
            m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);

        private static float Wave(float t, int cycles, float phase) => Mathf.Sin(2f * Mathf.PI * (cycles * t / Length + phase));

        private static float[] MusclesAt(float[] rest, float t)
        {
            var m = (float[])rest.Clone();
            foreach (var (muscle, amplitude, cycles, phase) in Motion)
                foreach (var name in IdleClipAuthor.Sides(muscle))
                    m[IdleClipAuthor.Muscle(name)] += amplitude * Wave(t, cycles, phase);
            return m;
        }
    }
}
