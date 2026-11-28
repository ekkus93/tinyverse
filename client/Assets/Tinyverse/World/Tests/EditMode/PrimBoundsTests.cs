using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    public class PrimBoundsTests
    {
        static IEnumerable<PrimShape> AllShapes() => (PrimShape[])System.Enum.GetValues(typeof(PrimShape));

        // The highest vertex of the render mesh under this rotation and scale.
        static float MeshTop(PrimShape shape, Quaternion rot, Vector3 scale)
        {
            float top = float.MinValue;
            foreach (var v in PrimMeshes.Get(shape).vertices)
                top = Mathf.Max(top, (rot * Vector3.Scale(v, scale)).y);
            return top;
        }

        [Test]
        public void MatchesTheMeshForManyRotationsAndScales([ValueSource(nameof(AllShapes))] PrimShape shape)
        {
            var rng = new System.Random(7 + (int)shape);
            float R() => (float)rng.NextDouble();
            for (int i = 0; i < 200; i++)
            {
                var rot = i == 0 ? Quaternion.identity : Quaternion.Euler(R() * 360f, R() * 360f, R() * 360f);
                var scale = i == 0 ? Vector3.one : new Vector3(0.1f + R() * 5f, 0.1f + R() * 5f, 0.1f + R() * 5f);
                if (shape == PrimShape.Plane) scale.y = 1f;
                float exact = PrimBounds.TopAboveCentre(shape, rot, scale);
                float mesh = MeshTop(shape, rot, scale);
                // The round meshes are polygons inside the true surface: the exact top is never lower and only
                // a little higher (32 segments around: cos(pi/32) ≈ 0.995).
                float size = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
                Assert.That(exact, Is.GreaterThanOrEqualTo(mesh - 1e-4f * size), $"{shape} {rot.eulerAngles} {scale}");
                Assert.That(exact - mesh, Is.LessThanOrEqualTo(0.01f * size + 1e-4f), $"{shape} {rot.eulerAngles} {scale}");
            }
        }

        [Test]
        public void ExtentInAnyDirectionMatchesTheMesh([ValueSource(nameof(AllShapes))] PrimShape shape)
        {
            var rng = new System.Random(11 + (int)shape);
            float R() => (float)rng.NextDouble();
            var vertices = PrimMeshes.Get(shape).vertices;
            for (int i = 0; i < 200; i++)
            {
                var rot = Quaternion.Euler(R() * 360f, R() * 360f, R() * 360f);
                var scale = new Vector3(0.1f + R() * 5f, 0.1f + R() * 5f, 0.1f + R() * 5f);
                if (shape == PrimShape.Plane) scale.y = 1f;
                var dir = new Vector3(R() - 0.5f, R() - 0.5f, R() - 0.5f).normalized;
                float mesh = float.MinValue;
                foreach (var v in vertices) mesh = Mathf.Max(mesh, Vector3.Dot(rot * Vector3.Scale(v, scale), dir));
                float exact = PrimBounds.Extent(shape, rot, scale, dir);
                float size = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
                Assert.That(exact, Is.GreaterThanOrEqualTo(mesh - 1e-4f * size), $"{shape} {rot.eulerAngles} {scale} {dir}");
                Assert.That(exact - mesh, Is.LessThanOrEqualTo(0.01f * size + 1e-4f), $"{shape} {rot.eulerAngles} {scale} {dir}");
            }
        }

        [Test]
        public void UprightValues()
        {
            var s = new Vector3(2, 3, 4);
            Assert.That(PrimBounds.TopAboveCentre(PrimShape.Box, Quaternion.identity, s), Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(PrimBounds.TopAboveCentre(PrimShape.Cone, Quaternion.identity, s), Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(PrimBounds.TopAboveCentre(PrimShape.Plane, Quaternion.identity, s), Is.EqualTo(0f).Within(1e-5f));
            // A cone upside down: the base is on top.
            Assert.That(PrimBounds.TopAboveCentre(PrimShape.Cone, Quaternion.Euler(180, 0, 0), s), Is.EqualTo(1.5f).Within(1e-5f));
            // A sphere on its side: still its radius, not the corner of its bounding box.
            Assert.That(PrimBounds.TopAboveCentre(PrimShape.Sphere, Quaternion.Euler(45, 0, 45), Vector3.one), Is.EqualTo(0.5f).Within(1e-5f));
            // A plane stood up on its edge (rotated 90° about X): half its Z size.
            Assert.That(PrimBounds.TopAboveCentre(PrimShape.Plane, Quaternion.Euler(90, 0, 0), new Vector3(2, 1, 4)), Is.EqualTo(2f).Within(1e-4f));
        }
    }
}
