using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Building.Tests
{
    /// <summary>Handles picked by distance on the screen, for a finger (SPEC_ANDROID 5).</summary>
    public class GizmoScreenPickTests
    {
        // A pinhole camera at (5, 5, -8) looking at the origin; 500 px per metre at depth 1, the screen centre at (500, 500).
        static readonly Vector3 camPos = new Vector3(5, 5, -8);
        static readonly Vector3 camForward = (-camPos).normalized;
        static readonly Vector3 camRight = Vector3.Cross(Vector3.up, camForward).normalized;
        static readonly Vector3 camUp = Vector3.Cross(camForward, camRight);

        static Vector3 Project(Vector3 w)
        {
            var d = w - camPos;
            float z = Vector3.Dot(d, camForward);
            return new Vector3(500f + 500f * Vector3.Dot(d, camRight) / z, 500f + 500f * Vector3.Dot(d, camUp) / z, z);
        }

        static Vector2 Screen(Vector3 w) => Project(w);

        static readonly Vector3 center = Vector3.zero;
        const float size = 2f;
        const float radius = 48f;

        static BuildHandle Pick(BuildTool tool, Vector2 at, float r = radius, bool hideY = false, Quaternion? axes = null) =>
            GizmoGeometry.PickScreen(tool, center, axes ?? Quaternion.identity, size, Project, at, r, hideY);

        [Test]
        public void AFingerNearAnArrowPicksItWithoutHittingItExactly()
        {
            var tip = Screen(new Vector3(0.7f * size, 0, 0));
            Assert.That(Pick(BuildTool.Move, tip), Is.EqualTo(BuildHandle.MoveX));
            Assert.That(Pick(BuildTool.Move, tip + new Vector2(0, -30f)), Is.EqualTo(BuildHandle.MoveX), "30 px off the shaft");
            var up = Screen(new Vector3(0, 0.7f * size, 0));
            Assert.That(Pick(BuildTool.Move, up + new Vector2(-25f, 0)), Is.EqualTo(BuildHandle.MoveY));
        }

        [Test]
        public void ADistantFingerPicksNothing()
        {
            var tip = Screen(new Vector3(0.7f * size, 0, 0));
            Assert.That(Pick(BuildTool.Move, tip + new Vector2(0, -80f)), Is.EqualTo(BuildHandle.None));
            Assert.That(Pick(BuildTool.Rotate, new Vector2(10f, 900f)), Is.EqualTo(BuildHandle.None));
            Assert.That(Pick(BuildTool.Scale, new Vector2(10f, 900f)), Is.EqualTo(BuildHandle.None));
        }

        [Test]
        public void TheRadiusScalesWithTheDensity()
        {
            var tip = Screen(new Vector3(0.7f * size, 0, 0));
            var finger = tip + new Vector2(0, -70f);
            Assert.That(Pick(BuildTool.Move, finger, 48f), Is.EqualTo(BuildHandle.None), "48 px, a 1x screen");
            Assert.That(Pick(BuildTool.Move, finger, 48f * 2.5f), Is.EqualTo(BuildHandle.MoveX), "120 px, a 400 dpi screen");
        }

        [Test]
        public void TheNearerOfTwoArrowsWins()
        {
            // Near both arrows' neighbourhood, the arrow nearer the finger is picked.
            var x = Screen(new Vector3(0.6f * size, 0, 0));
            var y = Screen(new Vector3(0, 0.6f * size, 0));
            Assert.That(Pick(BuildTool.Move, x + new Vector2(0, 5f)), Is.EqualTo(BuildHandle.MoveX));
            Assert.That(Pick(BuildTool.Move, y + new Vector2(5f, 0)), Is.EqualTo(BuildHandle.MoveY));
        }

        // Orthographic views straight along an axis, 100 px per metre: the plane square facing the view is a clean square
        // and the others are edge-on.
        static Vector3 FromAbove(Vector3 w) => new Vector3(500f + 100f * w.x, 500f + 100f * w.z, 10f - w.y);
        static Vector3 FromFront(Vector3 w) => new Vector3(500f + 100f * w.x, 500f + 100f * w.y, 10f + w.z);
        static Vector3 FromSide(Vector3 w) => new Vector3(500f + 100f * w.z, 500f + 100f * w.y, 10f + w.x);

        static BuildHandle PickIn(System.Func<Vector3, Vector3> view, BuildTool tool, Vector3 world) =>
            GizmoGeometry.PickScreen(tool, center, Quaternion.identity, size, view, view(world), radius);

        [Test]
        public void InsideAPlaneSquareThePlaneIsPicked()
        {
            // Each square spans 0.25 to 0.5 of the size along its two axes.
            float m = 0.375f * size;
            Assert.That(PickIn(FromFront, BuildTool.Move, new Vector3(m, m, 0)), Is.EqualTo(BuildHandle.MoveXY));
            Assert.That(PickIn(FromAbove, BuildTool.Move, new Vector3(m, 0, m)), Is.EqualTo(BuildHandle.MoveXZ));
            Assert.That(PickIn(FromSide, BuildTool.Move, new Vector3(0, m, m)), Is.EqualTo(BuildHandle.MoveYZ));
        }

        [Test]
        public void OutsideEveryPlaneSquareAndAxisNothingIsPicked()
        {
            Assert.That(PickIn(FromFront, BuildTool.Move, new Vector3(0.9f * size, 0.9f * size, 0)), Is.EqualTo(BuildHandle.None));
        }

        [Test]
        public void AnArrowRightUnderTheFingerBeatsTheNearbyPlaneSquare()
        {
            var onArrow = Screen(new Vector3(0.45f * size, 0.01f, 0));
            Assert.That(Pick(BuildTool.Move, onArrow), Is.EqualTo(BuildHandle.MoveX));
        }

        [Test]
        public void ARingIsPickedByItsOutlineOnTheScreen()
        {
            // From above the Y ring is a circle of 200 px radius, and the other two are lines through its centre.
            float d = size * 0.7071f;
            var onRing = new Vector3(d, 0, d);
            Assert.That(PickIn(FromAbove, BuildTool.Rotate, onRing), Is.EqualTo(BuildHandle.RotateY));
            var outside = FromAbove(new Vector3(d, 0, d) * 1.1f); // 20 px outside the outline
            Assert.That(GizmoGeometry.PickScreen(BuildTool.Rotate, center, Quaternion.identity, size, FromAbove, outside, radius), Is.EqualTo(BuildHandle.RotateY));
            var far = FromAbove(new Vector3(d, 0, d) * 1.6f);
            Assert.That(GizmoGeometry.PickScreen(BuildTool.Rotate, center, Quaternion.identity, size, FromAbove, far, radius), Is.EqualTo(BuildHandle.None));
        }

        [Test]
        public void ScaleAxesAndTheUniformHandleAtTheCentre()
        {
            Assert.That(Pick(BuildTool.Scale, Screen(center)), Is.EqualTo(BuildHandle.ScaleUniform));
            var tip = Screen(new Vector3(GizmoGeometry.ScaleHandleDistance * size, 0, 0));
            Assert.That(Pick(BuildTool.Scale, tip + new Vector2(10f, 25f)), Is.EqualTo(BuildHandle.ScaleX));
            var y = Screen(new Vector3(0, GizmoGeometry.ScaleHandleDistance * size, 0));
            Assert.That(Pick(BuildTool.Scale, y), Is.EqualTo(BuildHandle.ScaleY));
            Assert.That(Pick(BuildTool.Scale, y, radius, true), Is.Not.EqualTo(BuildHandle.ScaleY), "a flat plane has no height handle");
        }

        [Test]
        public void ScaleAxesFollowTheObjectsRotation()
        {
            var rot = Quaternion.Euler(0, 0, 90f); // its x axis points up
            var tip = Screen(new Vector3(0, GizmoGeometry.ScaleHandleDistance * size, 0));
            Assert.That(Pick(BuildTool.Scale, tip, radius, false, rot), Is.EqualTo(BuildHandle.ScaleX));
        }

        [Test]
        public void HandlesBehindTheCameraAreNotPickable()
        {
            Vector3 Behind(Vector3 w) => new Vector3(w.x, w.y, -1f);
            foreach (var tool in new[] { BuildTool.Move, BuildTool.Rotate, BuildTool.Scale })
                Assert.That(GizmoGeometry.PickScreen(tool, center, Quaternion.identity, size, Behind, Vector2.zero, 1000f),
                    Is.EqualTo(BuildHandle.None), tool.ToString());
        }

        [Test]
        public void PointSegmentDistance()
        {
            Assert.That(GizmoGeometry.PointSegmentDistance(new Vector2(5, 3), new Vector2(0, 0), new Vector2(10, 0)), Is.EqualTo(3f).Within(1e-4f));
            Assert.That(GizmoGeometry.PointSegmentDistance(new Vector2(-4, 3), new Vector2(0, 0), new Vector2(10, 0)), Is.EqualTo(5f).Within(1e-4f));
            Assert.That(GizmoGeometry.PointSegmentDistance(new Vector2(1, 1), new Vector2(2, 2), new Vector2(2, 2)), Is.EqualTo(Mathf.Sqrt(2f)).Within(1e-4f));
        }
    }
}
