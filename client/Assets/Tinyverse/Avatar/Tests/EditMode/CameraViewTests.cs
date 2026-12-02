using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>SPEC 20: where a view-cube click looks from, the easing, and press-then-hold zooming.</summary>
    public class CameraViewTests
    {
        const float Min = -80f, Max = 85f;

        static (float, float) From(Vector3 d, float yaw = 33f, float pitch = 20f) => CameraView.LookFrom(d, yaw, pitch, Min, Max);

        static void AssertView((float Yaw, float Pitch) got, float yaw, float pitch, string what)
        {
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(got.Yaw, yaw)), Is.LessThan(0.01f), $"{what}: heading {got.Yaw}, wanted {yaw}");
            Assert.That(got.Pitch, Is.EqualTo(pitch).Within(0.01f), $"{what}: tilt");
        }

        [Test]
        public void SideFacesSetTheHeadingAndKeepTheTilt()
        {
            // Looking from the north face means standing north and looking south.
            AssertView(From(Vector3.forward), 180f, 20f, "N");
            AssertView(From(Vector3.right), 270f, 20f, "E");
            AssertView(From(Vector3.back), 0f, 20f, "S: yaw 0 looks north");
            AssertView(From(Vector3.left), 90f, 20f, "W");
        }

        [Test]
        public void EdgesBetweenTwoSidesLookFromBetweenThem()
        {
            AssertView(From(new Vector3(1f, 0f, 1f)), 225f, 20f, "NE");
            AssertView(From(new Vector3(1f, 0f, -1f)), 315f, 20f, "SE");
            AssertView(From(new Vector3(-1f, 0f, -1f)), 45f, 20f, "SW");
            AssertView(From(new Vector3(-1f, 0f, 1f)), 135f, 20f, "NW");
        }

        [Test]
        public void TopTiltsToTheLimitAndKeepsTheHeading()
        {
            AssertView(From(Vector3.up), 33f, Max, "Top");
            AssertView(CameraView.LookFrom(Vector3.up, 33f, 20f, Min, 60f), 33f, 60f, "Top, lower limit");
        }

        [Test]
        public void TopEdgesAndCornersTiltToTheirElevation()
        {
            AssertView(From(new Vector3(0f, 1f, 1f)), 180f, 45f, "Top-N edge");
            AssertView(From(new Vector3(-1f, 1f, 0f)), 90f, 45f, "Top-W edge");
            float corner = Mathf.Atan2(1f, Mathf.Sqrt(2f)) * Mathf.Rad2Deg; // 35.26°
            AssertView(From(new Vector3(1f, 1f, 1f)), 225f, corner, "Top-N-E corner");
            AssertView(From(new Vector3(-1f, 1f, -1f)), 45f, corner, "Top-S-W corner");
        }

        [Test]
        public void TheUndersideIsNeverReached()
        {
            AssertView(From(Vector3.down), 33f, 20f, "bottom: no change");
            AssertView(From(new Vector3(0f, -1f, 1f)), 180f, 20f, "bottom edge: as the side");
            AssertView(From(Vector3.zero), 33f, 20f, "zero");
        }

        [Test]
        public void EasingIsSmoothAndTakesTheShorterTurn()
        {
            Assert.That(CameraView.Ease(0f), Is.EqualTo(0f));
            Assert.That(CameraView.Ease(1f), Is.EqualTo(1f));
            Assert.That(CameraView.Ease(0.5f), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(CameraView.Ease(0.1f), Is.LessThan(0.1f), "starts slowly");
            Assert.That(CameraView.Ease(2f), Is.EqualTo(1f), "clamped");
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(CameraView.EaseYaw(350f, 10f, 0.5f), 0f)), Is.LessThan(0.01f), "through north, not round");
            Assert.That(CameraView.EaseYaw(10f, 350f, 1f), Is.EqualTo(350f).Within(0.01f));
        }

        [Test]
        public void HoldRepeatStepsOnceThenRunsAfterTheDelay()
        {
            var h = new HoldRepeat { Delay = 0.3f };
            Assert.That(h.Tick(0.1f, 5f), Is.EqualTo(0f), "released");
            Assert.That(h.Press(), Is.EqualTo(1f), "a press is one step");
            Assert.That(h.Tick(0.2f, 5f), Is.EqualTo(0f), "within the delay");
            Assert.That(h.Tick(0.2f, 5f), Is.EqualTo(0.5f).Within(1e-5f), "0.1 s past the delay at 5 per second");
            Assert.That(h.Tick(0.2f, 5f), Is.EqualTo(1f).Within(1e-5f));
            h.Release();
            Assert.That(h.IsHeld, Is.False);
            Assert.That(h.Tick(0.2f, 5f), Is.EqualTo(0f), "released again");
            h.Press();
            Assert.That(h.Tick(0.29f, 5f), Is.EqualTo(0f), "the delay starts again on each press");
        }

        [Test]
        public void FollowBehindMovesTowardTheAvatarHeadingAndNoFurther()
        {
            float yaw = CameraView.FollowBehind(0f, 90f, 0.1f, 0.5f);
            Assert.That(yaw, Is.GreaterThan(0f).And.LessThan(90f), "eases, does not jump");
            float settled = 0f;
            for (int i = 0; i < 200; i++) settled = CameraView.FollowBehind(settled, 90f, 0.05f, 0.5f);
            Assert.That(settled, Is.EqualTo(90f).Within(0.01f));
        }

        [Test]
        public void FollowBehindTakesTheShortWayRoundTheSeam()
        {
            float yaw = CameraView.FollowBehind(350f, 10f, 0.05f, 0.5f);
            Assert.That(yaw, Is.GreaterThan(350f).Or.LessThan(10f), "the short way is through 0, not back through 180");
            Assert.That(yaw, Is.Not.InRange(11f, 349f));
        }

        [Test]
        public void FollowBehindWithoutTimeKeepsTheHeading()
        {
            Assert.That(CameraView.FollowBehind(30f, 120f, 0f, 0.5f), Is.EqualTo(120f).Or.EqualTo(30f), "no time: no step");
        }
    }
}
