using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    public class GlbLoaderTests
    {
        /// <summary>A GLB file holding one triangle (three positions), as a model made outside the world would.</summary>
        static byte[] Triangle(float[] positions, string nodes = "") => TestGlb.Build(positions, nodes: nodes);

        [Test]
        public void ATriangleLoadsAndIsFittedIntoTheUnitCube()
        {
            var result = GlbLoader.Load(Triangle(new float[] { 0, 0, 0, 2, 0, 0, 0, 4, 0 }));
            Assert.IsNotNull(result);
            Assert.AreEqual(3, result.Mesh.vertexCount);
            Assert.AreEqual(3, result.Mesh.triangles.Length);
            var b = result.Mesh.bounds;
            Assert.That(b.size.x, Is.EqualTo(1f).Within(0.001f));
            Assert.That(b.size.y, Is.EqualTo(1f).Within(0.001f));
            Assert.That(b.center.magnitude, Is.LessThan(1f), "centred on the origin");
            Assert.IsNull(result.Image, "no image in this model");
        }

        [Test]
        public void ANodesTransformIsApplied_ParentsIncluded()
        {
            // A flat triangle in the XY plane, under a parent turned 90 degrees about X: it ends up in the XZ plane.
            string nodes = "\"scene\":0,\"scenes\":[{\"nodes\":[0]}],"
                + "\"nodes\":[{\"children\":[1],\"rotation\":[0.70710678,0,0,0.70710678]},{\"mesh\":0,\"translation\":[5,0,0]}],";
            var result = GlbLoader.Load(Triangle(new float[] { 0, 0, 0, 2, 0, 0, 0, 4, 0 }, nodes));
            Assert.IsNotNull(result);
            var b = result.Mesh.bounds;
            Assert.That(b.size.x, Is.EqualTo(1f).Within(0.001f));
            Assert.That(b.size.y, Is.EqualTo(0f).Within(0.001f), "the triangle's height turned into depth");
            Assert.That(b.size.z, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void TheModelsOwnImageAndTextureCoordinatesAreRead()
        {
            var image = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3 };
            var result = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, uvs: new float[] { 0, 0, 1, 0, 0, 1 }, image: image));
            Assert.IsNotNull(result);
            CollectionAssert.AreEqual(image, result.Image, "the embedded image's bytes, as stored");
            var uv = result.Mesh.uv;
            Assert.AreEqual(3, uv.Length);
            // glTF's texture origin is the top left, Unity's the bottom left: v is flipped.
            Assert.AreEqual(new Vector2(0, 1), uv[0]);
            Assert.AreEqual(new Vector2(1, 1), uv[1]);
            Assert.AreEqual(new Vector2(0, 0), uv[2]);
        }

        [Test]
        public void TheTrianglesFaceTheWayTheModelSays()
        {
            // The triangle faces +z in glTF (counter-clockwise). Mirroring x into Unity's space must not turn it
            // round: the normals Unity works out from the winding agree with the ones the model declares.
            var plain = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle));
            var declared = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, normals: new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }));
            Assert.That(declared.Mesh.normals[0].z, Is.EqualTo(1f).Within(0.001f), "the declared normal");
            foreach (var n in plain.Mesh.normals)
                Assert.That(n.z, Is.EqualTo(1f).Within(0.001f), "worked out from the winding");
        }

        [Test]
        public void ANodeThatMirrorsTheModelKeepsItsTrianglesFacingOut()
        {
            // A node scaled -1 in x is a mirror image (negative determinant). The mirrored triangle still faces +z;
            // without undoing the winding flip it would face -z and show its back.
            string nodes = "\"nodes\":[{\"mesh\":0,\"scale\":[-1,1,1]}],";
            var result = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, nodes: nodes));
            Assert.IsNotNull(result);
            foreach (var n in result.Mesh.normals)
                Assert.That(n.z, Is.EqualTo(1f).Within(0.001f));
            var plain = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle));
            CollectionAssert.AreNotEqual(plain.Mesh.triangles, result.Mesh.triangles, "the winding is the other way round");
            Assert.That(result.Mesh.vertices[1].x, Is.EqualTo(-plain.Mesh.vertices[1].x).Within(0.001f), "the shape is mirrored");
        }

        [Test]
        public void DeclaredNormalsAreTurnedWithTheNode_ByItsInverseTranspose()
        {
            // A slanted normal under a node stretched 2x in y: a normal must lean away from the stretch
            // (inverse transpose), not with it as a point would.
            float s = Mathf.Sqrt(0.5f);
            var normals = new[] { 0, s, s, 0, s, s, 0, s, s };
            string nodes = "\"nodes\":[{\"mesh\":0,\"scale\":[1,2,1]}],";
            var result = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, normals: normals, nodes: nodes));
            Assert.IsNotNull(result);
            var expected = new Vector3(0f, 0.5f, 1f).normalized; // (0, 0.447, 0.894)
            foreach (var n in result.Mesh.normals)
                Assert.That(Vector3.Distance(expected, n), Is.LessThan(0.001f), $"normal {n}");
        }

        [Test]
        public void ANormalIsTurnedWithItsParentNode()
        {
            // The parent turns 90 degrees about x: a normal along +z comes out along -y.
            string nodes = "\"scene\":0,\"scenes\":[{\"nodes\":[0]}],"
                + "\"nodes\":[{\"children\":[1],\"rotation\":[0.70710678,0,0,0.70710678]},{\"mesh\":0}],";
            var result = GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, normals: new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, nodes: nodes));
            Assert.IsNotNull(result);
            foreach (var n in result.Mesh.normals)
                Assert.That(Vector3.Distance(Vector3.down, n), Is.LessThan(0.001f), $"normal {n}");
        }

        [Test]
        public void BytesThatAreNotAGlbAreRefused()
        {
            Assert.IsNull(GlbLoader.Load(null));
            Assert.IsNull(GlbLoader.Load(new byte[] { 1, 2, 3 }));
            var bad = Triangle(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 });
            bad[4] = 1; // version 1
            Assert.IsNull(GlbLoader.Load(bad));
        }

        [Test]
        public void TheJsonReaderReadsNestedValues()
        {
            var map = MiniJson.Parse("{\"a\":[1,2.5,\"x\\\"y\"],\"b\":{\"c\":true,\"d\":null}}") as System.Collections.Generic.Dictionary<string, object>;
            Assert.IsNotNull(map);
            var list = map["a"] as System.Collections.Generic.List<object>;
            Assert.AreEqual(2.5, (double)list[1]);
            Assert.AreEqual("x\"y", list[2]);
            Assert.AreEqual(true, (map["b"] as System.Collections.Generic.Dictionary<string, object>)["c"]);
        }
    }
}
