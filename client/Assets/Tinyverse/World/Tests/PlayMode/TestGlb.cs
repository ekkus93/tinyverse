using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Builds small binary glTF (GLB) files for tests, as a model made outside the world would be: one mesh with one
    /// primitive, its positions and optionally normals, texture coordinates and an embedded base colour image.
    /// </summary>
    // A copy of the EditMode helper (that assembly is not referenced from here).
    static class TestGlb
    {
        /// <param name="positions">Three floats per vertex; every three vertices are a triangle.</param>
        /// <param name="normals">Three floats per vertex, or null.</param>
        /// <param name="uvs">Two floats per vertex, or null.</param>
        /// <param name="image">The bytes of the base colour image (stored as they are), or null.</param>
        /// <param name="nodes">Extra top-level JSON members ending in a comma (scenes, nodes), or empty.</param>
        public static byte[] Build(float[] positions, float[] normals = null, float[] uvs = null, byte[] image = null, string nodes = "")
        {
            int count = positions.Length / 3;
            var bin = new MemoryStream();
            var views = new List<string>();
            var accessors = new List<string>();
            var attributes = new List<string>();

            int View(byte[] bytes)
            {
                while (bin.Length % 4 != 0) bin.WriteByte(0);
                views.Add($"{{\"buffer\":0,\"byteOffset\":{bin.Length},\"byteLength\":{bytes.Length}}}");
                bin.Write(bytes, 0, bytes.Length);
                return views.Count - 1;
            }

            void Floats(string attribute, float[] values, string type)
            {
                var b = new MemoryStream();
                var w = new BinaryWriter(b);
                foreach (var f in values) w.Write(f);
                w.Flush();
                int view = View(b.ToArray());
                accessors.Add($"{{\"bufferView\":{view},\"componentType\":5126,\"count\":{count},\"type\":\"{type}\"}}");
                attributes.Add($"\"{attribute}\":{accessors.Count - 1}");
            }

            Floats("POSITION", positions, "VEC3");
            if (normals != null) Floats("NORMAL", normals, "VEC3");
            if (uvs != null) Floats("TEXCOORD_0", uvs, "VEC2");
            string material = "";
            string images = "";
            if (image != null)
            {
                int view = View(image);
                material = ",\"material\":0";
                images = "\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0}}}],"
                    + "\"textures\":[{\"source\":0}],"
                    + $"\"images\":[{{\"bufferView\":{view},\"mimeType\":\"image/png\"}}],";
            }
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            byte[] buffer = bin.ToArray();

            string json = "{\"asset\":{\"version\":\"2.0\"},"
                + $"\"buffers\":[{{\"byteLength\":{buffer.Length}}}],"
                + $"\"bufferViews\":[{string.Join(",", views)}],"
                + $"\"accessors\":[{string.Join(",", accessors)}],"
                + images
                + nodes
                + $"\"meshes\":[{{\"primitives\":[{{\"attributes\":{{{string.Join(",", attributes)}}}{material}}}]}}]}}";
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3, ' '));

            var file = new MemoryStream();
            var fw = new BinaryWriter(file);
            fw.Write(Encoding.ASCII.GetBytes("glTF"));
            fw.Write(2u);
            fw.Write((uint)(12 + 8 + jsonBytes.Length + 8 + buffer.Length));
            fw.Write((uint)jsonBytes.Length);
            fw.Write(0x4E4F534Au); // JSON
            fw.Write(jsonBytes);
            fw.Write((uint)buffer.Length);
            fw.Write(0x004E4942u); // BIN
            fw.Write(buffer);
            fw.Flush();
            return file.ToArray();
        }

        /// <summary>The triangle (0,0,0), (2,0,0), (0,4,0): flat in glTF's XY plane, facing +z (counter-clockwise).</summary>
        public static readonly float[] Triangle = { 0, 0, 0, 2, 0, 0, 0, 4, 0 };
    }
}
