using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>
    /// Walking and running (SPEC 16) on every body of both styles: at the default walk speed (2 m/s) the figure plays
    /// the walk cycle, at the default run speed (6 m/s) a run (the jog clip), and the planted foot stays put on the
    /// ground while the avatar moves. Measured end to end on a remote avatar fed states as the server sends them, so it
    /// holds for other people and agents as well as for the own avatar (same figure, same choice).
    /// </summary>
    public class StrideTests
    {
        private AvatarTestScene scene;
        private AvatarStyle styleBefore;

        [SetUp]
        public void SetUp()
        {
            scene = new AvatarTestScene();
            styleBefore = HumanCatalog.Style;
        }

        [TearDown]
        public void TearDown()
        {
            scene.Dispose();
            HumanCatalog.Style = styleBefore;
        }

        private static IEnumerable<BodyPreset> AllPresets() => HumanCatalog.ModernPresets.Concat(HumanCatalog.ClassicPresets);

        /// <summary>What a foot does over a stretch of movement.</summary>
        private struct Gait
        {
            /// <summary>Mean speed of a foot along the direction of travel while it is on the ground, m/s (0: no slide).</summary>
            public float Slip;

            /// <summary>Share of frames with a foot on the ground (a walk always has one; a run has flight phases).</summary>
            public float Contact;

            /// <summary>Lowest point of the soles relative to the ground, metres.</summary>
            public float Lowest;
        }

        /// <summary>
        /// Moves a remote avatar of <paramref name="preset"/> along +Z at <paramref name="speed"/> the way the server
        /// reports a moving avatar (15 states a second, with velocity and hint) and measures its feet: a foot is on
        /// the ground while its lowest bone (foot or toes) is within 2 cm of the lowest that foot gets.
        /// </summary>
        private IEnumerator Move(BodyPreset preset, float speed, string hint, System.Action<Gait, HumanFigure> result)
        {
            HumanCatalog.Style = preset.Style;
            var remote = scene.Remote(40, "Strider");
            var look = AvatarLook.Default;
            look.BodyPreset = preset.Id;
            remote.SetLook(look);
            double t0 = Time.timeAsDouble;
            remote.ServerTime = () => Time.timeAsDouble - t0;
            var v = new Vector3(0f, 0f, speed);
            int sent = 0;
            // States arrive as time goes on (the buffer keeps only the newest few), a little ahead of the render time.
            void Send()
            {
                for (; sent / 15.0 <= Time.timeAsDouble - t0 + 0.1; sent++)
                {
                    double t = sent / 15.0;
                    remote.PushState(t, new AvatarPose(v * (float)t, 0f, v, speed > 2.5f ? MoveKind.Run : MoveKind.Walk, hint));
                }
            }
            Send();
            var f = ((HumanAvatarVisual)remote.Visual).Figure;
            Assert.That(f, Is.Not.Null, preset.Id);
            var bones = new[] { HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightFoot, HumanBodyBones.RightToes }
                .Select(b => f.Animator.GetBoneTransform(b)).ToArray();
            // Settle in for a second, then sample three seconds (several cycles of either clip).
            while (Time.timeAsDouble - t0 < 1.2)
            {
                Send();
                yield return null;
            }
            var samples = new List<(Vector3[] p, float dt)>();
            var travelFrom = remote.transform.position;
            double timeFrom = Time.timeAsDouble;
            while (Time.timeAsDouble - t0 < 4.2)
            {
                Send();
                yield return null;
                samples.Add((bones.Select(b => b.position).ToArray(), Time.deltaTime));
            }
            float travel = (remote.transform.position - travelFrom).z / (float)(Time.timeAsDouble - timeFrom);
            float sole = f.Animator.leftFeetBottomHeight;
            float floorL = samples.Min(s => Mathf.Min(s.p[0].y, s.p[1].y));
            float floorR = samples.Min(s => Mathf.Min(s.p[2].y, s.p[3].y));
            float sum = 0f;
            int n = 0, contact = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                bool any = false;
                for (int side = 0; side < 2; side++)
                {
                    float floor = side == 0 ? floorL : floorR;
                    for (int b = 0; b < 2; b++)
                    {
                        var now = samples[i].p[side * 2 + b];
                        var before = samples[i - 1].p[side * 2 + b];
                        if (now.y > floor + 0.02f || before.y > floor + 0.02f) continue;
                        sum += (now.z - before.z) / samples[i].dt;
                        n++;
                        any = true;
                    }
                }
                if (any) contact++;
            }
            var gait = new Gait
            {
                Slip = n > 0 ? sum / n : float.NaN,
                Contact = contact / (float)(samples.Count - 1),
                Lowest = Mathf.Min(floorL, floorR) - sole,
            };
            Debug.Log($"[StrideTests] {preset.Style} {preset.Id} (human scale {f.Animator.humanScale:0.000}) at {speed:0.0} m/s: " +
                      $"travel {travel:0.00} m/s, slip {gait.Slip:+0.00;-0.00} m/s, contact {gait.Contact:0.00}, lowest {gait.Lowest:+0.000;-0.000} m; {f.Player.Targets}");
            Assert.That(travel, Is.EqualTo(speed).Within(0.05f * speed), "the avatar moves at the speed it reports");
            result(gait, f);
            Object.Destroy(remote.gameObject);
            yield return null;
        }

        [UnityTest]
        public IEnumerator TheDefaultWalkIsAWalkWithoutSlidingFeet()
        {
            var problems = new List<string>();
            foreach (var preset in AllPresets())
            {
                yield return Move(preset, 2f, AvatarAnimations.Walk, (g, f) =>
                {
                    string what = $"{preset.Style} {preset.Id}";
                    var w = f.Player.Weights;
                    if (w[(int)HumanClip.Walk] < 0.99f) problems.Add($"{what}: walk weight {w[(int)HumanClip.Walk]:0.00}, not the walk cycle ({f.Player.Targets})");
                    if (Mathf.Abs(g.Slip) > 0.1f) problems.Add($"{what}: the planted foot slides at {g.Slip:0.00} m/s");
                    if (g.Contact < 0.9f) problems.Add($"{what}: a foot on the ground only {g.Contact:P0} of the time; a walk has no flight phase");
                });
            }
            Assert.That(problems, Is.Empty);
        }

        [UnityTest]
        public IEnumerator TheDefaultRunIsARunWithoutSlidingFeet()
        {
            var problems = new List<string>();
            foreach (var preset in AllPresets())
            {
                yield return Move(preset, 6f, AvatarAnimations.Run, (g, f) =>
                {
                    string what = $"{preset.Style} {preset.Id}";
                    var w = f.Player.Weights;
                    if (w[(int)HumanClip.Jog] < 0.99f) problems.Add($"{what}: jog weight {w[(int)HumanClip.Jog]:0.00} ({f.Player.Targets})");
                    float rate = f.Player.Targets.JogRate;
                    if (rate < 0.9f || rate > 1.25f) problems.Add($"{what}: the run plays at {rate:0.00} times its pace");
                    if (Mathf.Abs(g.Slip) > 0.15f) problems.Add($"{what}: the planted foot slides at {g.Slip:0.00} m/s");
                    if (g.Contact > 0.6f) problems.Add($"{what}: a foot on the ground {g.Contact:P0} of the time; a run has flight phases");
                });
            }
            Assert.That(problems, Is.Empty);
        }

        [UnityTest]
        public IEnumerator TheFeetDoNotSlideAtAnyWalkingPace()
        {
            var problems = new List<string>();
            foreach (var preset in AllPresets())
            {
                foreach (float speed in new[] { 1.2f, 1.6f, 2f, 2.6f })
                {
                    yield return Move(preset, speed, AvatarAnimations.Walk, (g, f) =>
                    {
                        if (Mathf.Abs(g.Slip) > 0.12f) problems.Add($"{preset.Style} {preset.Id} at {speed} m/s: slides at {g.Slip:0.00} m/s");
                    });
                }
            }
            Assert.That(problems, Is.Empty);
        }

        [Test]
        public void WalkClipLengthIsTheAssets()
        {
            var clip = Resources.Load<AnimationClip>(HumanCatalog.AnimationsFolder + "Walk");
            Assert.That(clip, Is.Not.Null);
            Assert.That(clip.length, Is.EqualTo(HumanAnimationPlayer.WalkClipLength).Within(1e-4f));
        }
    }
}
