using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// The clips a human figure plays, in mixer order. <see cref="SwimIdle"/> and <see cref="SwimForward"/> play
    /// the same clip assets as <see cref="Hover"/> and <see cref="FlyForward"/> (the animation library's swimming
    /// clips), drawn at the depth they were authored at instead of lifted clear of the avatar's position.
    /// </summary>
    public enum HumanClip
    {
        Idle,
        Walk,
        Jog,
        Sprint,
        Hover,
        FlyForward,
        Fall,
        SwimIdle,
        SwimForward,
        /// <summary>Sitting on a seat: our own clip (Editor/SitClipAuthor.cs), hips at the seat point.</summary>
        Sit,
    }

    /// <summary>What a human figure should be doing: a weight per clip (summing to 1) and the playback rates.</summary>
    public struct HumanAnimationTargets
    {
        public const int ClipCount = 10;

        public float Idle, Walk, Jog, Sprint, Hover, FlyForward, Fall, SwimIdle, SwimForward, Sit;

        /// <summary>Playback rate of each stride clip (1 = as authored), so feet roughly match the ground speed.</summary>
        public float WalkRate, JogRate, SprintRate, FlyRate, SwimRate;

        /// <summary>
        /// How much longer the walk's steps are than authored (1 = as authored): a brisk walk takes longer steps, not
        /// only quicker ones. Applied by <see cref="HumanAnimationPlayer"/> to the walk clip's foot goals.
        /// </summary>
        public float WalkStride;

        public float this[HumanClip clip]
        {
            get
            {
                switch (clip)
                {
                    case HumanClip.Idle: return Idle;
                    case HumanClip.Walk: return Walk;
                    case HumanClip.Jog: return Jog;
                    case HumanClip.Sprint: return Sprint;
                    case HumanClip.Hover: return Hover;
                    case HumanClip.FlyForward: return FlyForward;
                    case HumanClip.SwimIdle: return SwimIdle;
                    case HumanClip.SwimForward: return SwimForward;
                    case HumanClip.Sit: return Sit;
                    default: return Fall;
                }
            }
        }

        /// <summary>The weight of the two swimming clips together.</summary>
        public float Swim => SwimIdle + SwimForward;

        /// <summary>Targets that play <paramref name="clip"/> alone, at its authored rate.</summary>
        public static HumanAnimationTargets Only(HumanClip clip)
        {
            var t = new HumanAnimationTargets { WalkRate = 1f, JogRate = 1f, SprintRate = 1f, FlyRate = 1f, SwimRate = 1f, WalkStride = 1f };
            switch (clip)
            {
                case HumanClip.Idle: t.Idle = 1f; break;
                case HumanClip.Walk: t.Walk = 1f; break;
                case HumanClip.Jog: t.Jog = 1f; break;
                case HumanClip.Sprint: t.Sprint = 1f; break;
                case HumanClip.Hover: t.Hover = 1f; break;
                case HumanClip.FlyForward: t.FlyForward = 1f; break;
                case HumanClip.SwimIdle: t.SwimIdle = 1f; break;
                case HumanClip.SwimForward: t.SwimForward = 1f; break;
                case HumanClip.Sit: t.Sit = 1f; break;
                default: t.Fall = 1f; break;
            }
            return t;
        }

        /// <summary>The clip with the largest weight.</summary>
        public HumanClip Dominant
        {
            get
            {
                var best = HumanClip.Idle;
                float w = -1f;
                for (int i = 0; i < ClipCount; i++)
                {
                    float v = this[(HumanClip)i];
                    if (v > w) { w = v; best = (HumanClip)i; }
                }
                return best;
            }
        }

        public override string ToString() =>
            $"idle {Idle:0.00} walk {Walk:0.00}@{WalkRate:0.00}x{WalkStride:0.00} jog {Jog:0.00}@{JogRate:0.00} sprint {Sprint:0.00}@{SprintRate:0.00} " +
            $"hover {Hover:0.00} fly {FlyForward:0.00} fall {Fall:0.00} swim {SwimIdle:0.00}/{SwimForward:0.00}@{SwimRate:0.00} sit {Sit:0.00}";
    }

    /// <summary>
    /// Chooses the animation from an avatar's state. Ground movement blends idle → walk → jog → sprint by
    /// horizontal speed, each clip played at a rate that keeps the planted foot at the ground speed for the body's
    /// size. With the server's limits (SPEC 16), walking (2 m/s) is the walk cycle with lengthened steps, running
    /// (6 m/s) the jog clip played as a run, near its authored pace; the sprint is only for faster worlds. Flying
    /// blends hovering and flying forward by speed; falling has its own clip; in open water (see
    /// <see cref="AvatarWater"/>) an avatar that is not flying treads water or swims forward by speed. A seated
    /// avatar (on a seat, or with the hint "sit") sits, whatever else it reports. Works the same for the local
    /// avatar and for remote ones (from their replicated velocity, hint and seat).
    /// </summary>
    public static class HumanAnimationLogic
    {
        /// <summary>
        /// Ground speeds (m/s per unit of <see cref="Animator.humanScale"/>) at which each clip, played as authored,
        /// keeps its planted foot still: measured on every body (StrideTests), the same for all within 2 %.
        /// </summary>
        public const float WalkClipSpeed = 0.90f, JogClipSpeed = 5.70f, SprintClipSpeed = 8.55f;

        /// <summary>Ground speeds (m/s) at which each clip is fully weighted.</summary>
        public const float WalkPoint = 0.9f, JogPoint = 3.4f, SprintPoint = 8.0f;

        /// <summary>Ground speeds (m/s) up to which walking and jogging stay alone, before blending into the next.</summary>
        public const float WalkTop = 2.6f, JogTop = 6.6f;

        /// <summary>
        /// Step lengthening of the walk: as authored up to <see cref="StrideFrom"/> m/s, <see cref="MaxStride"/> times
        /// as long from <see cref="StrideTo"/> m/s (the default walk speed); people walk faster with longer steps as
        /// well as quicker ones.
        /// </summary>
        public const float StrideFrom = 1.2f, StrideTo = 2.0f, MaxStride = 1.4f;

        /// <summary>
        /// How much of the walk's step lengthening the planted foot really travels (measured by StrideTests): the
        /// leg IK reaches the lengthened goals not quite fully, the bent knee takes up the rest.
        /// </summary>
        public const float StrideEffect = 0.88f;

        /// <summary>Below this horizontal speed (m/s) an avatar stands.</summary>
        public const float StandSpeed = 0.15f;

        /// <summary>The walk's step lengthening at <paramref name="speed"/> m/s.</summary>
        public static float WalkStrideAt(float speed) =>
            Mathf.Lerp(1f, MaxStride, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(StrideFrom, StrideTo, speed)));

        /// <summary>
        /// The animation for <paramref name="hint"/> and <paramref name="velocity"/>. <paramref name="inWater"/>: the
        /// avatar is in open water, so unless it flies it swims (the hint "swim" means the same).
        /// <paramref name="seated"/>: it sits on a seat (the hint "sit" means the same), which wins over everything.
        /// <paramref name="bodyScale"/>: the figure's <see cref="Animator.humanScale"/>; bigger bodies take longer
        /// steps, so their clips play slower for the same speed.
        /// </summary>
        public static HumanAnimationTargets Choose(string hint, Vector3 velocity, bool inWater = false, bool seated = false, float bodyScale = 1f)
        {
            var t = new HumanAnimationTargets { WalkRate = 1f, JogRate = 1f, SprintRate = 1f, FlyRate = 1f, SwimRate = 1f, WalkStride = 1f };
            if (seated || hint == AvatarAnimations.Sit)
            {
                t.Sit = 1f;
                return t;
            }
            float speed = new Vector2(velocity.x, velocity.z).magnitude;
            if (float.IsNaN(speed) || float.IsInfinity(speed)) speed = 0f;
            hint = string.IsNullOrEmpty(hint) ? AvatarAnimations.Idle : hint;
            if (hint == AvatarAnimations.Fly)
            {
                float forward = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f, 4f, speed));
                t.FlyForward = forward;
                t.Hover = 1f - forward;
                t.FlyRate = Mathf.Clamp(0.7f + speed / 16f, 0.7f, 1.6f);
                return t;
            }
            if (inWater || hint == AvatarAnimations.Swim)
            {
                float forward = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.2f, 1.2f, speed));
                t.SwimForward = forward;
                t.SwimIdle = 1f - forward;
                t.SwimRate = Mathf.Clamp(0.6f + speed / 5f, 0.6f, 1.3f);
                return t;
            }
            if (hint == AvatarAnimations.Fall)
            {
                t.Fall = 1f;
                return t;
            }

            // Idle, walk, run and anything unknown: by ground speed.
            float scale = bodyScale > 0.1f && !float.IsNaN(bodyScale) && !float.IsInfinity(bodyScale) ? bodyScale : 1f;
            t.WalkStride = WalkStrideAt(speed);
            float stride = 1f + StrideEffect * (t.WalkStride - 1f);
            t.WalkRate = Mathf.Clamp(Mathf.Max(speed, WalkPoint * 0.6f) / (WalkClipSpeed * scale * stride), 0.6f, 2.4f);
            t.JogRate = Mathf.Clamp(speed / (JogClipSpeed * scale), 0.6f, 1.4f);
            t.SprintRate = Mathf.Clamp(speed / (SprintClipSpeed * scale), 0.75f, 1.35f);
            if (speed < StandSpeed)
            {
                t.Idle = 1f;
            }
            else if (speed < WalkPoint)
            {
                float k = Mathf.InverseLerp(StandSpeed, WalkPoint, speed);
                t.Idle = 1f - k;
                t.Walk = k;
            }
            else if (speed <= WalkTop)
            {
                t.Walk = 1f;
            }
            else if (speed < JogPoint)
            {
                float k = Mathf.InverseLerp(WalkTop, JogPoint, speed);
                t.Walk = 1f - k;
                t.Jog = k;
            }
            else if (speed <= JogTop)
            {
                t.Jog = 1f;
            }
            else if (speed < SprintPoint)
            {
                float k = Mathf.InverseLerp(JogTop, SprintPoint, speed);
                t.Jog = 1f - k;
                t.Sprint = k;
            }
            else
            {
                t.Sprint = 1f;
            }
            return t;
        }
    }

    /// <summary>
    /// Lengthens the walk clip's steps: moves each foot's IK goal away from the body along the direction of travel by
    /// <see cref="Stride"/> (so the planted foot moves back that much faster), lowers the body where the feet are far
    /// apart so the legs still reach (as a walker's hips dip between steps), and solves the leg IK on the result.
    /// </summary>
    public struct WalkStrideJob : IAnimationJob
    {
        /// <summary>Step length factor; 1 leaves the clip as authored.</summary>
        public float Stride;

        /// <summary>Leg length the dip is worked out for, in units of the body's human scale.</summary>
        public const float LegLength = 1.0f;

        /// <summary>Share of the geometric dip applied (the clip's legs are not quite straight at full stride).</summary>
        public const float DipShare = 0.7f;

        public void ProcessRootMotion(AnimationStream stream) { }

        public void ProcessAnimation(AnimationStream stream)
        {
            if (!stream.isHumanStream || Mathf.Abs(Stride - 1f) < 1e-4f) return;
            var h = stream.AsHuman();
            float s = Mathf.Max(0.1f, h.humanScale);
            var body = h.bodyLocalPosition;
            float dip = 0f;
            for (int i = 0; i < 2; i++)
            {
                var goal = i == 0 ? AvatarIKGoal.LeftFoot : AvatarIKGoal.RightFoot;
                var p = h.GetGoalLocalPosition(goal);
                float dz = (p.z - body.z) / s;
                dip = Mathf.Max(dip, (Stride * Stride - 1f) * dz * dz / (2f * LegLength));
                p.z = body.z + (p.z - body.z) * Stride;
                h.SetGoalLocalPosition(goal, p);
                h.SetGoalWeightPosition(goal, 1f);
                h.SetGoalWeightRotation(goal, 1f);
            }
            body.y -= dip * DipShare * s;
            h.bodyLocalPosition = body;
            h.SolveIK();
        }
    }

    /// <summary>
    /// Plays the human clips on a humanoid <see cref="Animator"/> through a manually evaluated playable graph:
    /// weights ease toward the targets, the stride clips share one phase so blended feet stay in step. Going into
    /// and out of the water is blended more slowly and evenly (<see cref="SwimBlendRate"/>), since the swimming
    /// body is drawn much lower (<see cref="SwimDrop"/>). Flying forward is drawn low, skimming the avatar's
    /// position, so the change between it and the upright clips is blended evenly too (<see cref="FlyBlendRate"/>):
    /// the body glides down and up instead of dropping half a metre at once.
    /// </summary>
    public sealed class HumanAnimationPlayer : IDisposable
    {
        /// <summary>
        /// The root height offsets of the Hover and FlyForward clip assets (<see cref="AnimationClipSettings"/>
        /// level, written by Editor/FlightClipLevels.cs, checked against the clips by FlightClipTests), in the
        /// humanoid's normalised units: a negative offset raises the body by that many human scales.
        /// </summary>
        public const float HoverClipLevel = -1.4423474f, FlyForwardClipLevel = -0.5854251f;

        /// <summary>Length of the walk clip, seconds: one cycle, two steps (checked against the asset by StrideTests).</summary>
        public const float WalkClipLength = 1.3333334f;

        /// <summary>How fast the share of the swimming clips changes, per second (a change takes 1 / this).</summary>
        public const float SwimBlendRate = 1.6f;

        /// <summary>How fast the share of the flying-forward clip changes, per second (a change takes 1 / this).</summary>
        public const float FlyBlendRate = 2.5f;

        private static AnimationClip[] clips;

        private PlayableGraph graph;
        private AnimationMixerPlayable mixer;
        private AnimationScriptPlayable stride;
        private WalkStrideJob strideJob = new WalkStrideJob { Stride = 1f };
        private readonly AnimationClipPlayable[] playables = new AnimationClipPlayable[HumanAnimationTargets.ClipCount];
        private readonly float[] eased = new float[HumanAnimationTargets.ClipCount];
        private readonly float[] weights = new float[HumanAnimationTargets.ClipCount];
        private readonly float[] times = new float[HumanAnimationTargets.ClipCount];
        private float stridePhase;
        private float swimShare;
        private float flyShare;
        private bool first = true;

        /// <summary>The mixer weights applied last frame (summing to 1), by <see cref="HumanClip"/>.</summary>
        public IReadOnlyList<float> Weights => weights;

        /// <summary>The share of the swimming clips last frame, 0..1.</summary>
        public float SwimShare => swimShare;

        /// <summary>The weight of the sitting clip last frame, 0..1.</summary>
        public float SitShare => weights[(int)HumanClip.Sit];

        /// <summary>
        /// How far the figure must be moved up (negative: down) so the swimming clips are drawn at the depth they
        /// were authored at, in human scales: undoes the lift of the flying clips they share assets with.
        /// </summary>
        public float SwimDrop => weights[(int)HumanClip.SwimIdle] * HoverClipLevel + weights[(int)HumanClip.SwimForward] * FlyForwardClipLevel;

        /// <summary>The targets of the last update.</summary>
        public HumanAnimationTargets Targets { get; private set; }

        public bool IsValid => graph.IsValid();

        /// <summary>Loads the clips once. False if any is missing.</summary>
        public static bool ClipsAvailable => LoadClips() != null;

        /// <summary>The clip asset a mixer input plays.</summary>
        public static string AssetName(HumanClip clip) =>
            clip == HumanClip.SwimIdle ? nameof(HumanClip.Hover) : clip == HumanClip.SwimForward ? nameof(HumanClip.FlyForward) : clip.ToString();

        private static AnimationClip[] LoadClips()
        {
            if (clips != null) return clips;
            var loaded = new AnimationClip[HumanAnimationTargets.ClipCount];
            for (int i = 0; i < loaded.Length; i++)
            {
                loaded[i] = Resources.Load<AnimationClip>(HumanCatalog.AnimationsFolder + AssetName((HumanClip)i));
                if (loaded[i] == null)
                {
                    Debug.LogWarning($"[Avatar] animation clip {AssetName((HumanClip)i)} missing");
                    return null;
                }
            }
            return clips = loaded;
        }

        public HumanAnimationPlayer(Animator animator, string name)
        {
            var c = LoadClips();
            if (animator == null || c == null) return;
            graph = PlayableGraph.Create("Avatar " + name);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(graph, "Pose", animator);
            mixer = AnimationMixerPlayable.Create(graph, c.Length);
            for (int i = 0; i < c.Length; i++)
            {
                playables[i] = AnimationClipPlayable.Create(graph, c[i]);
                // Foot IK on every clip, the sitting one too: the mixer applies IK whenever any input asks for it,
                // so leaving it off for one clip would pose a seated body differently depending on what it did
                // before. The sitting clip's goals are where its own pose puts the feet.
                playables[i].SetApplyFootIK(true);
                playables[i].SetSpeed(0); // times are set by hand each frame
                if (i == (int)HumanClip.Walk)
                {
                    // The walk goes through the step lengthening on its way into the mixer.
                    stride = AnimationScriptPlayable.Create(graph, strideJob, 1);
                    graph.Connect(playables[i], 0, stride, 0);
                    stride.SetInputWeight(0, 1f);
                    graph.Connect(stride, 0, mixer, i);
                }
                else
                {
                    graph.Connect(playables[i], 0, mixer, i);
                }
            }
            output.SetSourcePlayable(mixer);
            graph.Play();
        }

        private static bool IsSwim(int i) => i == (int)HumanClip.SwimIdle || i == (int)HumanClip.SwimForward;

        /// <summary>Eases toward <paramref name="targets"/>, advances the clips by <paramref name="dt"/> and poses the skeleton.</summary>
        public void Update(in HumanAnimationTargets targets, float dt)
        {
            if (!graph.IsValid()) return;
            Targets = targets;
            dt = Mathf.Max(0f, dt);
            float strideTarget = targets.WalkStride > 0.5f ? targets.WalkStride : 1f;
            if (Mathf.Abs(strideJob.Stride - strideTarget) > 1e-4f)
            {
                strideJob.Stride = strideTarget;
                stride.SetJobData(strideJob);
            }
            float k = first ? 1f : dt > 0f ? 1f - Mathf.Exp(-7f * dt) : 0f;
            // The swimming clips' share moves at an even rate; within each group (on land or in the air, and in
            // the water) the clips ease as usual.
            float swimTarget = Mathf.Clamp01(targets.Swim);
            swimShare = first ? swimTarget : Mathf.MoveTowards(swimShare, swimTarget, SwimBlendRate * dt);
            // Out of the water, flying forward's share moves at an even rate as well; the other clips ease as usual
            // and share the rest.
            float flyTarget = swimTarget < 1f - 1e-6f ? Mathf.Clamp01(targets.FlyForward / (1f - swimTarget)) : 0f;
            flyShare = first ? flyTarget : Mathf.MoveTowards(flyShare, flyTarget, FlyBlendRate * dt);
            first = false;
            float land = 0f, water = 0f;
            for (int i = 0; i < eased.Length; i++)
            {
                eased[i] = Mathf.Lerp(eased[i], targets[(HumanClip)i], k);
                if (IsSwim(i)) water += eased[i];
                else if (i != (int)HumanClip.FlyForward) land += eased[i];
            }
            for (int i = 0; i < weights.Length; i++)
            {
                if (IsSwim(i))
                    weights[i] = swimShare * (water > 1e-6f ? eased[i] / water : i == (int)HumanClip.SwimIdle ? 1f : 0f);
                else if (i == (int)HumanClip.FlyForward)
                    weights[i] = (1f - swimShare) * flyShare;
                else
                    weights[i] = (1f - swimShare) * (1f - flyShare) * (land > 1e-6f ? eased[i] / land : i == (int)HumanClip.Hover ? 1f : 0f);
                mixer.SetInputWeight(i, weights[i]);
            }

            // Stride clips share a normalised phase; its rate is the weighted mean of their cycle rates.
            float strideWeight = eased[(int)HumanClip.Walk] + eased[(int)HumanClip.Jog] + eased[(int)HumanClip.Sprint];
            if (strideWeight > 1e-4f)
            {
                float cycles = (eased[(int)HumanClip.Walk] * targets.WalkRate / clips[(int)HumanClip.Walk].length +
                                eased[(int)HumanClip.Jog] * targets.JogRate / clips[(int)HumanClip.Jog].length +
                                eased[(int)HumanClip.Sprint] * targets.SprintRate / clips[(int)HumanClip.Sprint].length) / strideWeight;
                stridePhase = Mathf.Repeat(stridePhase + dt * cycles, 1f);
            }
            Advance(HumanClip.Idle, dt);
            Advance(HumanClip.Hover, dt);
            Advance(HumanClip.FlyForward, dt * targets.FlyRate);
            Advance(HumanClip.Fall, dt);
            Advance(HumanClip.SwimIdle, dt);
            Advance(HumanClip.SwimForward, dt * targets.SwimRate);
            Advance(HumanClip.Sit, dt);
            for (var s = HumanClip.Walk; s <= HumanClip.Sprint; s++)
                times[(int)s] = stridePhase * clips[(int)s].length;
            for (int i = 0; i < playables.Length; i++) playables[i].SetTime(times[i]);
            graph.Evaluate(0f);
        }

        private void Advance(HumanClip clip, float dt)
        {
            int i = (int)clip;
            times[i] = Mathf.Repeat(times[i] + dt, clips[i].length);
        }

        public void Dispose()
        {
            if (graph.IsValid()) graph.Destroy();
        }
    }
}
