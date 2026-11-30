using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.UI.Tests
{
    /// <summary>SPEC 20.2: what part of the view cube is under the pointer, and click versus drag.</summary>
    public class ViewCubeGeometryTests
    {
        const float K = 26f; // pixels per cube unit

        static Vector2 OnFace(float yaw, float pitch, int face, float u, float v)
        {
            var view = ViewCubeGeometry.ViewRotation(yaw, pitch);
            var f = ViewCubeGeometry.Faces[face];
            return ViewCubeGeometry.Project(view, f.Normal + f.Right * u + f.Down * v, K);
        }

        static int Face(string label)
        {
            for (int i = 0; i < ViewCubeGeometry.Faces.Length; i++)
                if (ViewCubeGeometry.Faces[i].Label == label) return i;
            throw new System.ArgumentException(label);
        }

        [Test]
        public void TheCentreOfEveryVisibleFacePicksThatFace()
        {
            foreach (float pitch in new[] { -40f, 0f, 15f, 45f, 85f })
            for (float yaw = 0f; yaw < 360f; yaw += 22.5f)
            {
                var view = ViewCubeGeometry.ViewRotation(yaw, pitch);
                for (int f = 0; f < ViewCubeGeometry.Faces.Length; f++)
                {
                    if (ViewCubeGeometry.Facing(view, ViewCubeGeometry.Faces[f].Normal) < 0.2f) continue;
                    var dir = ViewCubeGeometry.DirectionAt(yaw, pitch, K, OnFace(yaw, pitch, f, 0f, 0f));
                    Assert.That(dir, Is.EqualTo(ViewCubeGeometry.Faces[f].Normal), $"face {f} at yaw {yaw}, pitch {pitch}");
                }
            }
        }

        [Test]
        public void AtTheStartingViewTheSouthFaceAndTopAreSeen()
        {
            // Yaw 0 looks north, so the camera is south of the cube: S faces it, N is hidden behind.
            var view = ViewCubeGeometry.ViewRotation(0f, 15f);
            Assert.That(ViewCubeGeometry.Facing(view, Vector3.back), Is.GreaterThan(0.9f), "S");
            Assert.That(ViewCubeGeometry.Facing(view, Vector3.up), Is.GreaterThan(0.2f), "Top");
            Assert.That(ViewCubeGeometry.Facing(view, Vector3.forward), Is.LessThan(0f), "N");
            // Top is drawn above S.
            Assert.That(OnFace(0f, 15f, Face("Top"), 0f, 0f).y, Is.LessThan(OnFace(0f, 15f, Face("S"), 0f, 0f).y));
            // And east is on the right.
            Assert.That(ViewCubeGeometry.Project(view, Vector3.right, K).x, Is.GreaterThan(0f));
        }

        [Test]
        public void RimsPickEdgesAndCornersPickCorners()
        {
            int s = Face("S");
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 15f, K, OnFace(0f, 15f, s, 0f, -0.9f)), Is.EqualTo(new Vector3(0f, 1f, -1f)), "top rim of S: the S-Top edge");
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 15f, K, OnFace(0f, 15f, s, 0.9f, 0f)), Is.EqualTo(new Vector3(1f, 0f, -1f)), "right rim of S: the S-E edge");
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 15f, K, OnFace(0f, 15f, s, -0.9f, -0.9f)), Is.EqualTo(new Vector3(-1f, 1f, -1f)), "top left corner of S");
            int top = Face("Top");
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 40f, K, OnFace(0f, 40f, top, 0f, -0.9f)), Is.EqualTo(new Vector3(0f, 1f, 1f)), "far rim of Top: the Top-N edge");
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 40f, K, OnFace(0f, 40f, top, 0.5f, 0.2f)), Is.EqualTo(Vector3.up), "inside the bands: Top itself");
        }

        [Test]
        public void OffTheCubeIsNothing()
        {
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 15f, K, new Vector2(3f * K, 0f)), Is.Null);
            Assert.That(ViewCubeGeometry.DirectionAt(0f, 15f, K, new Vector2(0f, -3f * K)), Is.Null);
        }

        [Test]
        public void TheCubeFitsItsElementInEveryTurn()
        {
            float size = 92f, k = ViewCubeGeometry.ScaleFor(size);
            foreach (var corner in new[] { new Vector3(1, 1, 1), new Vector3(-1, 1, 1), new Vector3(1, -1, 1), new Vector3(1, 1, -1) })
            for (float yaw = 0f; yaw < 360f; yaw += 15f)
            for (float pitch = -80f; pitch <= 85f; pitch += 15f)
            {
                var p = ViewCubeGeometry.Project(ViewCubeGeometry.ViewRotation(yaw, pitch), corner, k);
                Assert.That(Mathf.Abs(p.x), Is.LessThanOrEqualTo(size / 2f));
                Assert.That(Mathf.Abs(p.y), Is.LessThanOrEqualTo(size / 2f));
            }
        }

        [Test]
        public void DecomposeRebuildsTheMap()
        {
            var rnd = new System.Random(7);
            for (int n = 0; n < 200; n++)
            {
                float m00 = (float)rnd.NextDouble() * 4 - 2, m01 = (float)rnd.NextDouble() * 4 - 2;
                float m10 = (float)rnd.NextDouble() * 4 - 2, m11 = (float)rnd.NextDouble() * 4 - 2;
                var (phi, scale, theta) = ViewCubeGeometry.Decompose(m00, m01, m10, m11);
                // UI Toolkit applies rotate(φ) · scale on the outer element, rotate(θ) on the inner one.
                var m = Matrix4x4.Rotate(Quaternion.Euler(0, 0, phi)) * Matrix4x4.Scale(new Vector3(scale.x, scale.y, 1)) *
                        Matrix4x4.Rotate(Quaternion.Euler(0, 0, theta));
                Assert.That(m.m00, Is.EqualTo(m00).Within(1e-3f));
                Assert.That(m.m01, Is.EqualTo(m01).Within(1e-3f));
                Assert.That(m.m10, Is.EqualTo(m10).Within(1e-3f));
                Assert.That(m.m11, Is.EqualTo(m11).Within(1e-3f));
            }
        }

        [Test]
        public void LabelsReadUprightOnTheFaceSeenHeadOn()
        {
            // From the south, level: the S label's box maps to itself (no turn, no mirror).
            var view = ViewCubeGeometry.ViewRotation(0f, 0f);
            var s = ViewCubeGeometry.Faces[Face("S")];
            var a = ViewCubeGeometry.Project(view, s.Right, 1f);
            var b = ViewCubeGeometry.Project(view, s.Down, 1f);
            Assert.That(a.x, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(b.y, Is.EqualTo(1f).Within(1e-4f));
            // Every face's axes turn the same way as seen from outside, so no label is ever mirrored.
            foreach (var f in ViewCubeGeometry.Faces)
                Assert.That(Vector3.Dot(Vector3.Cross(f.Right, f.Down), f.Normal), Is.EqualTo(Vector3.Dot(Vector3.Cross(s.Right, s.Down), s.Normal)));
        }

        [Test]
        public void TheTopLabelIsNeverUpsideDown()
        {
            int top = Face("Top");
            for (float yaw = 0f; yaw < 360f; yaw += 10f)
            foreach (float pitch in new[] { 15f, 45f, 85f })
            {
                var view = ViewCubeGeometry.ViewRotation(yaw, pitch);
                var (right, down) = ViewCubeGeometry.LabelAxes(view, top);
                var r = ViewCubeGeometry.Project(view, right, 1f);
                var d = ViewCubeGeometry.Project(view, down, 1f);
                Assert.That(d.y, Is.GreaterThan(0f), $"text runs top to bottom at yaw {yaw}, pitch {pitch}");
                Assert.That(r.x * d.y - r.y * d.x, Is.GreaterThan(0f), $"and is not mirrored at yaw {yaw}, pitch {pitch}");
                Assert.That(Vector3.Dot(right, Vector3.up), Is.EqualTo(0f), "on the face");
            }
            var side = ViewCubeGeometry.LabelAxes(ViewCubeGeometry.ViewRotation(180f, 30f), Face("S"));
            Assert.That(side.Down, Is.EqualTo(Vector3.down), "sides keep their own axes: letters stand on the ground");
        }

        [Test]
        public void ASmallMoveIsStillAClick()
        {
            var g = new ViewCubeGesture { Slop = 4f };
            g.Down(new Vector2(10f, 10f));
            Assert.That(g.Move(new Vector2(12f, 11f), new Vector2(2f, 1f)), Is.EqualTo(Vector2.zero));
            Assert.That(g.IsDragging, Is.False);
            Assert.That(g.Up(), Is.True, "a click");
            Assert.That(g.Up(), Is.False, "only once");
        }

        [Test]
        public void ADragIsNotAClick()
        {
            var g = new ViewCubeGesture { Slop = 4f };
            g.Down(new Vector2(10f, 10f));
            Assert.That(g.Move(new Vector2(12f, 10f), new Vector2(2f, 0f)), Is.EqualTo(Vector2.zero));
            Assert.That(g.Move(new Vector2(16f, 10f), new Vector2(4f, 0f)), Is.EqualTo(new Vector2(6f, 0f)), "the whole way from the press");
            Assert.That(g.IsDragging, Is.True);
            Assert.That(g.Move(new Vector2(17f, 12f), new Vector2(1f, 2f)), Is.EqualTo(new Vector2(1f, 2f)));
            // Coming back to the start does not make it a click again.
            g.Move(new Vector2(10f, 10f), new Vector2(-7f, -2f));
            Assert.That(g.Up(), Is.False);
        }

        [Test]
        public void ACancelledPressIsNeither()
        {
            var g = new ViewCubeGesture();
            g.Down(Vector2.zero);
            g.Cancel();
            Assert.That(g.Up(), Is.False);
            Assert.That(g.Move(new Vector2(20f, 0f), new Vector2(20f, 0f)), Is.EqualTo(Vector2.zero), "no drag without a press");
        }
    }
}
