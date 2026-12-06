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
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            var image = t.EncodeToPNG();
            Object.DestroyImmediate(t);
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
        static byte[] RewriteJson(byte[] glb, System.Func<string, string> change)
        {
            int size = System.BitConverter.ToInt32(glb, 12);
            string json = change(System.Text.Encoding.UTF8.GetString(glb, 20, size));
            byte[] text = System.Text.Encoding.UTF8.GetBytes(json);
            int padded = (text.Length + 3) & ~3;
            var file = new System.IO.MemoryStream();
            var writer = new System.IO.BinaryWriter(file);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("glTF"));
            writer.Write(2u);
            writer.Write((uint)(glb.Length - size + padded));
            writer.Write((uint)padded);
            writer.Write(0x4e4f534au);
            writer.Write(text);
            for (int i = text.Length; i < padded; i++) writer.Write((byte)' ');
            writer.Write(glb, 20 + size, glb.Length - 20 - size);
            return file.ToArray();
        }

        static string FixturePath(string name) => System.IO.Path.GetFullPath(System.IO.Path.Combine(
            Application.dataPath, "../../server/crates/tv-server/tests/fixtures/repairs", name));

        [Test]
        public void ReviewedCyclesAndMissingViewsFailCleanly()
        {
            foreach (string name in new[] { "cyclic-node.glb", "missing-view.glb" })
                Assert.IsNull(GlbLoader.Load(System.IO.File.ReadAllBytes(FixturePath(name))), name);
        }

        [Test]
        public void NodeDepthAndWorkAreBounded()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string chain = string.Join(",", System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, 66),
                i => i == 65 ? "{\"mesh\":0}" : "{\"children\":[" + (i + 1) + "]}"));
            string many = string.Join(",", System.Linq.Enumerable.Repeat("{}", 4097));
            foreach (string nodes in new[] { chain, many, "{\"children\":[1]},{\"children\":[0]}",
                "{\"children\":[1,1]},{\"mesh\":0}", "{\"children\":[999]}" })
                Assert.IsNull(GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, nodes: "\"nodes\":[" + nodes + "],")));
            string nested = new string('[', 66) + "0" + new string(']', 66);
            Assert.Throws<System.FormatException>(() => MiniJson.Parse(nested));
            Assert.Less(clock.ElapsedMilliseconds, 2000, "the refusals take bounded work");
        }

        [TestCase("\"count\":3", "\"count\":2147483647")]
        [TestCase("\"count\":3", "\"count\":-1")]
        [TestCase("\"count\":3", "\"count\":0")]
        [TestCase("\"componentType\":5126", "\"componentType\":5123")]
        [TestCase("\"type\":\"VEC3\"", "\"type\":\"VEC2\"")]
        [TestCase("\"byteOffset\":0", "\"byteOffset\":2147483647")]
        [TestCase("\"byteLength\":36", "\"byteLength\":12")]
        [TestCase("\"byteLength\":36", "\"byteLength\":36,\"byteStride\":4")]
        [TestCase("\"byteLength\":36", "\"byteLength\":36,\"byteStride\":0")]
        public void AccessorBoundariesAreCheckedBeforeAllocation(string from, string to)
        {
            var bytes = RewriteJson(TestGlb.Build(TestGlb.Triangle), j => j.Replace(from, to));
            Assert.IsNull(GlbLoader.Load(bytes));
        }

        [Test]
        public void InvalidReferencesCoordinatesAndModesFailCleanly()
        {
            foreach (string nodes in new[] { "\"nodes\":[{\"mesh\":0}],\"scene\":9,\"scenes\":[{\"nodes\":[0]}],",
                "\"nodes\":[{\"mesh\":0,\"scale\":[1,\"x\",1]}],",
                "\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0,0]}]," })
                Assert.IsNull(GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, nodes: nodes)));
            Assert.IsNull(GlbLoader.Load(TestGlb.Build(new float[] { float.NaN, 0, 0, 2, 0, 0, 0, 4, 0 })));
            Assert.IsNull(GlbLoader.Load(RewriteJson(TestGlb.Build(TestGlb.Triangle),
                j => j.Replace("\"attributes\":{\"POSITION\":0}", "\"attributes\":{\"POSITION\":0},\"mode\":5"))));
            Assert.IsNull(GlbLoader.Load(TestGlb.Build(new float[] { 0, 0, 0, 1, 0, 0 })));
            Assert.IsNull(GlbLoader.Load(RewriteJson(TestGlb.Build(TestGlb.Triangle), j =>
                j.Replace("\"count\":3,\"type\":\"VEC3\"}", "\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":0,\"byteOffset\":12,\"componentType\":5125,\"count\":3,\"type\":\"SCALAR\"}")
                 .Replace("\"attributes\":{\"POSITION\":0}", "\"attributes\":{\"POSITION\":0},\"indices\":1"))));
        }

        [Test]
        public void EmbeddedImageDimensionsAreCheckedBeforeDecoding()
        {
            var image = new byte[24];
            var signature = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
            System.Array.Copy(signature, image, 8);
            System.Array.Copy(System.Text.Encoding.ASCII.GetBytes("IHDR"), 0, image, 12, 4);
            image[18] = 8; // width 2048, big endian
            image[23] = 1;
            Assert.IsNull(GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, image: image)));
        }

        static byte[] PngHeader(int width, int height)
        {
            var image = new byte[24];
            System.Array.Copy(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, image, 8);
            System.Array.Copy(System.Text.Encoding.ASCII.GetBytes("IHDR"), 0, image, 12, 4);
            image[16] = (byte)(width >> 24); image[17] = (byte)(width >> 16); image[18] = (byte)(width >> 8); image[19] = (byte)width;
            image[20] = (byte)(height >> 24); image[21] = (byte)(height >> 16); image[22] = (byte)(height >> 8); image[23] = (byte)height;
            return image;
        }

        [Test]
        public void ARefusalNamesTheRuleThatFailed()
        {
            // A cycle, an accessor that runs past its view, and an oversized image (SPEC review fixes 2.4).
            Assert.IsNull(GlbLoader.Load(TestGlb.Build(TestGlb.Triangle,
                nodes: "\"nodes\":[{\"children\":[1]},{\"children\":[0]}],"), out string cycle));
            StringAssert.Contains("is its own ancestor", cycle);
            Assert.IsNull(GlbLoader.Load(RewriteJson(TestGlb.Build(TestGlb.Triangle),
                j => j.Replace("\"byteOffset\":0,\"byteLength\":36", "\"byteOffset\":0,\"byteLength\":12")), out string overrun));
            StringAssert.Contains("accessors[0] runs past its buffer view", overrun);
            Assert.IsNull(GlbLoader.Load(TestGlb.Build(TestGlb.Triangle, image: PngHeader(2048, 1)), out string big));
            StringAssert.Contains("image 0 is 2048 x 1, over the 1024 px limit", big);
            Assert.IsNull(GlbLoader.Load(new byte[40], out string junk));
            StringAssert.Contains("GLB", junk);
        }

        [Test]
        public void TheJpegFrameHeaderIsReadAsTheServerReadsIt()
        {
            // SPEC review fixes 2.1: a 6-byte SOF0 is refused, not skipped to the 4000 x 4000 frame after it.
            var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 6, 8, 0, 1, 0, 0xFF, 0xC0, 0, 11, 8, 0x0F, 0xA0, 0x0F, 0xA0, 1, 1, 0x11, 0 };
            Assert.IsFalse(GlbLoader.ImageDimensions(jpeg, out int w, out int h, out string why));
            StringAssert.Contains("frame header", why);
            Assert.AreEqual(0, w * h);
            var ok = new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8, 0, 20, 0, 30, 1, 1, 0x11, 0 };
            Assert.IsTrue(GlbLoader.ImageDimensions(ok, out w, out h));
            Assert.AreEqual((30, 20), (w, h));
            var zero = new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8, 0, 0, 0, 30, 1, 1, 0x11, 0 };
            Assert.IsFalse(GlbLoader.ImageDimensions(zero, out _, out _));
        }

        [Test]
        public void AnyExceptionAfterTheMeshIsBuiltReleasesIt()
        {
            int before = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            GlbLoader.TestFault = () => throw new System.InvalidOperationException("late failure");
            try
            {
                Assert.IsNull(GlbLoader.Load(TestGlb.Build(TestGlb.Triangle), out string reason));
                StringAssert.Contains("late failure", reason);
            }
            finally { GlbLoader.TestFault = null; }
            Assert.AreEqual(before, Resources.FindObjectsOfTypeAll<Mesh>().Length, "the built mesh was destroyed");
        }

        [Test]
        public void EveryCommittedGalleryModelStillLoads()
        {
            string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "../../tools/gallery/meshes"));
            var files = System.IO.Directory.GetFiles(dir, "*.glb");
            Assert.AreEqual(5, files.Length);
            foreach (string file in files)
            {
                var result = GlbLoader.Load(System.IO.File.ReadAllBytes(file));
                Assert.IsNotNull(result, file);
                Object.DestroyImmediate(result.Mesh);
            }
        }

    }
}
