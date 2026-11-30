using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>The pure rules of worn items (SPEC 19.5): bones, default places and the fit on top.</summary>
    public class AttachmentRulesTests
    {
        static void Near(Vector3 a, Vector3 b) => Assert.That((a - b).magnitude, Is.LessThan(1e-4f), $"{a} vs {b}");

        [Test]
        public void PointNumbersAreTheProtocolsAttachPoints()
        {
            Assert.AreEqual(1, (int)AttachPoint.Head);
            Assert.AreEqual(2, (int)AttachPoint.LeftHand);
            Assert.AreEqual(3, (int)AttachPoint.RightHand);
            Assert.AreEqual(4, (int)AttachPoint.Back);
            Assert.AreEqual(5, (int)AttachPoint.Chest);
        }

        [Test]
        public void EachPointMapsToItsBone()
        {
            Assert.AreEqual(HumanBodyBones.Head, AttachmentRules.BoneCandidates(AttachPoint.Head)[0]);
            Assert.AreEqual(HumanBodyBones.LeftHand, AttachmentRules.BoneCandidates(AttachPoint.LeftHand)[0]);
            Assert.AreEqual(HumanBodyBones.RightHand, AttachmentRules.BoneCandidates(AttachPoint.RightHand)[0]);
            Assert.AreEqual(HumanBodyBones.UpperChest, AttachmentRules.BoneCandidates(AttachPoint.Chest)[0]);
            Assert.AreEqual(HumanBodyBones.Spine, AttachmentRules.BoneCandidates(AttachPoint.Back)[0]);
            Assert.IsEmpty(AttachmentRules.BoneCandidates(AttachPoint.None));
        }

        [Test]
        public void ARigWithoutAnUpperChestUsesTheChestThenTheSpine()
        {
            Assert.AreEqual(HumanBodyBones.Chest, AttachmentRules.PickBone(AttachPoint.Chest, b => b != HumanBodyBones.UpperChest));
            Assert.AreEqual(HumanBodyBones.Spine, AttachmentRules.PickBone(AttachPoint.Chest, b => b == HumanBodyBones.Spine));
            Assert.IsNull(AttachmentRules.PickBone(AttachPoint.Head, b => false));
        }

        [Test]
        public void DefaultPlacesSitWhereTheNamesSay()
        {
            Assert.That(AttachmentRules.DefaultOffset(AttachPoint.Head).y, Is.GreaterThan(0f), "a hat is above the head bone");
            Assert.That(AttachmentRules.DefaultOffset(AttachPoint.Back).z, Is.LessThan(0f), "the back is behind");
            Assert.That(AttachmentRules.DefaultOffset(AttachPoint.Chest).z, Is.GreaterThan(0f), "the chest is in front");
            Assert.That(AttachmentRules.DefaultOffset(AttachPoint.LeftHand).x, Is.LessThan(0f), "left is -x");
            Assert.That(AttachmentRules.DefaultOffset(AttachPoint.RightHand).x, Is.GreaterThan(0f));
            foreach (var p in AttachmentRules.All)
            {
                Assert.That(AttachmentRules.DefaultOffset(p).magnitude, Is.LessThan(0.5f), p + " stays near its bone");
                Assert.AreEqual(Quaternion.identity, AttachmentRules.DefaultRotation(p));
            }
            Near(Vector3.zero, AttachmentRules.DefaultOffset(AttachPoint.None));
        }

        [Test]
        public void TheIdentityFitIsTheDefaultPlace()
        {
            foreach (var p in AttachmentRules.All)
            {
                var place = AttachmentRules.Compose(AttachmentRules.DefaultPlace(p), AttachmentPlace.Identity);
                Near(AttachmentRules.DefaultOffset(p), place.Position);
                Assert.That(Quaternion.Angle(Quaternion.identity, place.Rotation), Is.LessThan(1e-3f));
                Near(Vector3.one, place.Scale);
            }
        }

        [Test]
        public void AnUnsetFitReadsAsNoOffsetNoRotationAndScaleOne()
        {
            var place = AttachmentRules.Compose(AttachmentRules.DefaultPlace(AttachPoint.Head),
                new AttachmentPlace(Vector3.zero, new Quaternion(0, 0, 0, 0), Vector3.zero));
            Near(AttachmentRules.DefaultOffset(AttachPoint.Head), place.Position);
            Assert.That(Quaternion.Angle(Quaternion.identity, place.Rotation), Is.LessThan(1e-3f));
            Near(Vector3.one, place.Scale);
        }

        [Test]
        public void TheFitIsAppliedOnTopOfTheDefault()
        {
            var fit = new AttachmentPlace(new Vector3(0.1f, 0.2f, -0.3f), Quaternion.Euler(0f, 90f, 0f), new Vector3(2f, 1f, 0.5f));
            var place = AttachmentRules.Compose(AttachmentRules.DefaultPlace(AttachPoint.Chest), fit);
            Near(AttachmentRules.DefaultOffset(AttachPoint.Chest) + fit.Position, place.Position);
            Assert.That(Quaternion.Angle(fit.Rotation, place.Rotation), Is.LessThan(1e-3f));
            Near(fit.Scale, place.Scale);
        }

        [Test]
        public void ARotatedDefaultTurnsTheFitOffset()
        {
            var def = new AttachmentPlace(new Vector3(0f, 1f, 0f), Quaternion.Euler(0f, 90f, 0f), Vector3.one);
            var place = AttachmentRules.Compose(def, new AttachmentPlace(new Vector3(0f, 0f, 1f), Quaternion.identity, Vector3.one));
            Near(new Vector3(1f, 1f, 0f), place.Position); // +z turned 90 degrees about y is +x
        }

        [Test]
        public void ABoneLocalPlaceUndoesTheBonesRestRotationAndScale()
        {
            // A bone turned 90 degrees about y at rest, in a rig 100 times too big.
            var boneToAvatar = Quaternion.Euler(0f, -90f, 0f);
            var place = new AttachmentPlace(new Vector3(0f, 0f, 1f), Quaternion.identity, Vector3.one);
            var local = AttachmentRules.ToBoneLocal(place, boneToAvatar, 100f);
            // The same offset seen from the bone: 1 m forward is 0.01 bone units, turned back by the bone's rotation.
            Near(boneToAvatar * new Vector3(0f, 0f, 0.01f), local.Position);
            Near(Vector3.one * 0.01f, local.Scale);
            // Put back under the bone, the world rotation is the avatar's again.
            var boneRot = Quaternion.Euler(0f, 90f, 0f);
            Assert.That(Quaternion.Angle(Quaternion.identity, boneRot * local.Rotation), Is.LessThan(1e-3f));
        }

        [Test]
        public void TheFallbackAnchorsFollowTheHeight()
        {
            Assert.That(AttachmentRules.FallbackAnchor(AttachPoint.Head, 1.8f).y, Is.GreaterThan(AttachmentRules.FallbackAnchor(AttachPoint.Chest, 1.8f).y));
            Assert.That(AttachmentRules.FallbackAnchor(AttachPoint.Head, 2f).y, Is.GreaterThan(AttachmentRules.FallbackAnchor(AttachPoint.Head, 1.8f).y));
        }
    }
}
