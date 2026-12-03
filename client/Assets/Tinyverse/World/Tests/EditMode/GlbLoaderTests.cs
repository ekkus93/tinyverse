using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    public class GlbLoaderTests
    {
        /// <summary>A GLB file holding one triangle (three positions), as a model made outside the world would.</summary>
        static byte[] Triangle(float[] positions, string nodes = "")
        {
            var bin = new MemoryStream();
            var w = new BinaryWriter(bin);
            foreach (var f in positions) w.Write(f);
            w.Flush();
            byte[] buffer = bin.ToArray();
            string json = "{\"asset\":{\"version\":\"2.0\"},"
                + $"\"buffers\":[{{\"byteLength\":{buffer.Length}}}],"
                + $"\"bufferViews\":[{{\"buffer\":0,\"byteOffset\":0,\"byteLength\":{buffer.Length}}}],"
                + $"\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"}}],"
                + nodes
                + "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]}";
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3, ' '));
            var file = new MemoryStream();
            var fw = new BinaryWriter(file);
            fw.Write(Encoding.ASCII.GetBytes("glTF"));
            fw.Write(2u);
            fw.Write((uint)(12 + 8 + jsonBytes.Length + 8 + buffer.Length));
            fw.Write((uint)jsonBytes.Length);
            fw.Write(0x4E4F534Au);
            fw.Write(jsonBytes);
            fw.Write((uint)buffer.Length);
            fw.Write(0x004E4942u);
            fw.Write(buffer);
            fw.Flush();
            return file.ToArray();
        }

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
