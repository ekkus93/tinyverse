using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>Choosing the sitting pose, carrying the seat through interpolation, and the sitting clip asset.</summary>
    public class SitLogicTests
    {
        [Test]
        public void TheSitHintOrASeatChooseTheSittingClip()
        {
            Assert.That(HumanAnimationLogic.Choose(AvatarAnimations.Sit, Vector3.zero).Dominant, Is.EqualTo(HumanClip.Sit));
            Assert.That(HumanAnimationLogic.Choose(AvatarAnimations.Sit, Vector3.zero).Sit, Is.EqualTo(1f));
            // Seated wins over what else is reported: a stale walk hint, flying, open water.
            Assert.That(HumanAnimationLogic.Choose("walk", new Vector3(0f, 0f, 3f), seated: true).Dominant, Is.EqualTo(HumanClip.Sit));
            Assert.That(HumanAnimationLogic.Choose("fly", Vector3.zero, seated: true).Dominant, Is.EqualTo(HumanClip.Sit));
            Assert.That(HumanAnimationLogic.Choose("idle", Vector3.zero, inWater: true, seated: true).Dominant, Is.EqualTo(HumanClip.Sit));
            Assert.That(HumanAnimationLogic.Choose("idle", Vector3.zero).Sit, Is.EqualTo(0f), "standing does not sit");
            Assert.That(HumanAnimationTargets.Only(HumanClip.Sit).Sit, Is.EqualTo(1f));
        }

        [Test]
        public void AnAvatarIsSeatedBySeatOrHint()
        {
            var p = new AvatarPose(Vector3.zero, 0f);
            Assert.That(p.IsSeated, Is.False);
            Assert.That(p.SeatedOn, Is.EqualTo(0UL));
            p.SeatedOn = 12;
            Assert.That(p.IsSeated, Is.True, "on a seat");
            var agent = new AvatarPose(Vector3.zero, 0f, animation: AvatarAnimations.Sit);
            Assert.That(agent.IsSeated, Is.True, "an agent that reports sitting is drawn sitting");
        }

        [Test]
        public void InterpolationSwitchesTheSeatAtTheMidpoint()
        {
            var walking = new AvatarPose(new Vector3(0f, 0f, 0f), 0f, new Vector3(0f, 0f, 2f), MoveKind.Walk, AvatarAnimations.Walk);
            var seated = new AvatarPose(new Vector3(0f, 0.45f, 1f), 180f, Vector3.zero, MoveKind.Walk, AvatarAnimations.Sit) { SeatedOn = 9 };
            Assert.That(PoseInterpolation.Interpolate(walking, seated, 0.4f).SeatedOn, Is.EqualTo(0UL));
            var late = PoseInterpolation.Interpolate(walking, seated, 0.6f);
            Assert.That(late.SeatedOn, Is.EqualTo(9UL));
            Assert.That(late.IsSeated, Is.True);
            Assert.That(PoseInterpolation.Interpolate(seated, walking, 0.6f).SeatedOn, Is.EqualTo(0UL), "and back when standing up");
        }

        [Test]
        public void TheSittingClipIsAHumanoidLoopWithoutRootMotion()
        {
            var clip = Resources.Load<AnimationClip>(HumanCatalog.AnimationsFolder + HumanAnimationPlayer.AssetName(HumanClip.Sit));
            Assert.That(clip, Is.Not.Null, "Animations/Sit.anim (Editor/SitClipAuthor.cs writes it)");
            Assert.That(clip.humanMotion, Is.True);
            Assert.That(clip.isLooping, Is.True);
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            Assert.That(settings.level, Is.EqualTo(0f));
            Assert.That(settings.stopTime, Is.EqualTo(12f).Within(1e-3f));
            // The body does not move in the loop: the hips stay on the seat.
            foreach (var axis in new[] { "RootT.x", "RootT.y", "RootT.z" })
            {
                var curve = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), axis));
                Assert.That(curve, Is.Not.Null, axis);
                float v0 = curve.Evaluate(0f);
                for (float t = 0f; t <= 12f; t += 0.5f) Assert.That(curve.Evaluate(t), Is.EqualTo(v0).Within(1e-5f), $"{axis} at {t}");
            }
            // It breathes: the chest moves, and the loop meets itself.
            var chest = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), "Chest Front-Back"));
            Assert.That(chest, Is.Not.Null);
            Assert.That(Mathf.Abs(chest.Evaluate(1f) - chest.Evaluate(0f)), Is.GreaterThan(1e-3f), "not a statue");
            Assert.That(chest.Evaluate(12f), Is.EqualTo(chest.Evaluate(0f)).Within(1e-4f), "no seam");
        }

        [Test]
        public void EveryPresetHasASeatFit()
        {
            foreach (var p in HumanCatalog.ModernPresets)
            {
                var (clearance, drop) = HumanFigure.SeatFitFor(p);
                Assert.That(clearance, Is.InRange(0.06f, 0.13f), p.Id);
                Assert.That(drop, Is.InRange(0f, 0.06f), p.Id);
            }
            foreach (var p in HumanCatalog.ClassicPresets)
                Assert.That(HumanFigure.SeatFitFor(p).clearance, Is.InRange(0.06f, 0.13f), "classic " + p.Id);
        }

        [Test]
        public void SeatedFeetReachAFloorNearbyAndHangOverOneFarBelow()
        {
            Assert.That(HumanFigure.LegShift(0f), Is.EqualTo(0f));
            Assert.That(HumanFigure.LegShift(0.05f), Is.EqualTo(0.05f).Within(1e-6f), "a few centimetres: down to the floor");
            Assert.That(HumanFigure.LegShift(-0.12f), Is.EqualTo(-0.12f).Within(1e-6f), "through the floor: raised onto it");
            Assert.That(HumanFigure.LegShift(HumanFigure.FootReach), Is.EqualTo(HumanFigure.FootReach).Within(1e-6f));
            Assert.That(HumanFigure.LegShift(HumanFigure.FootReachLimit), Is.EqualTo(0f), "too far: the feet hang");
            Assert.That(HumanFigure.LegShift(0.5f), Is.EqualTo(0f), "a bar stool");
            // Between reach and the limit the reach fades out, without a jump at either end.
            float last = HumanFigure.FootReach;
            for (float g = HumanFigure.FootReach; g <= HumanFigure.FootReachLimit; g += 0.005f)
            {
                float v = HumanFigure.LegShift(g);
                Assert.That(v, Is.LessThanOrEqualTo(last + 1e-6f), $"at {g}");
                Assert.That(last - v, Is.LessThan(0.01f), $"at {g}");
                last = v;
            }
        }

        [Test]
        public void IdleArmsAreTurnedInLittleForEveryPreset()
        {
            foreach (var p in HumanCatalog.ModernPresets.Concat(HumanCatalog.ClassicPresets))
                Assert.That(HumanFigure.IdleArmInFor(p), Is.InRange(-8f, 8f), $"{p.Style} {p.Id}");
        }
    }
}
