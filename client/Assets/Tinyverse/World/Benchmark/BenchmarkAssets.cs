using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Pictures and models for the mixed benchmark variant (B2), generated in code: small checker PNGs and cube models
    /// in binary glTF with an embedded image, put into <see cref="TextureAssets"/> and <see cref="MeshAssets"/> under
    /// the names <c>bench-pic-N</c> and <c>bench-model-N</c>.
    /// </summary>
    public static class BenchmarkAssets
    {
        public const int Pictures = 6, Models = 4;

        public static string PictureName(int k) => "bench-pic-" + (k % Pictures);
        public static string ModelName(int k) => "bench-model-" + (k % Models);

        static byte[] Checker(Color a, Color b, int size = 64)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    t.SetPixel(x, y, (x < size / 2) == (y < size / 2) ? a : b);
            t.Apply();
            var bytes = t.EncodeToPNG();
            Object.Destroy(t);
            return bytes;
        }

        /// <summary>Puts the pictures and models in the asset caches; false when one is refused.</summary>
        public static bool Install()
        {
            bool ok = true;
            for (int k = 0; k < Pictures; k++)
            {
                var h = k / (float)Pictures;
                ok &= TextureAssets.Put(PictureName(k), Checker(Color.HSVToRGB(h, 0.8f, 1f), Color.HSVToRGB((h + 0.5f) % 1f, 0.8f, 0.5f)));
            }
            var (pos, nor, uv) = Cube();
            for (int k = 0; k < Models; k++)
            {
                var h = (k + 0.25f) / Models;
                ok &= MeshAssets.Put(ModelName(k), BuildGlb(pos, nor, uv, Checker(Color.HSVToRGB(h, 0.7f, 0.9f), Color.HSVToRGB((h + 0.4f) % 1f, 0.7f, 0.4f))));
            }
            return ok;
        }

        // A unit cube (side 1, centred) as 12 triangles with normals and texture coordinates.
        static (float[], float[], float[]) Cube()
        {
            var p = new List<float>(); var n = new List<float>(); var u = new List<float>();
            var faces = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (var f in faces)
            {
                var a = Vector3.Cross(f, Mathf.Abs(f.y) > 0.5f ? Vector3.right : Vector3.up).normalized;
                var b = Vector3.Cross(f, a);
                Vector3 V(float s, float t) => f * 0.5f + a * s * 0.5f + b * t * 0.5f;
                var quad = new[] { V(-1, -1), V(1, -1), V(1, 1), V(-1, -1), V(1, 1), V(-1, 1) };
                var quv = new[] { (0f, 0f), (1f, 0f), (1f, 1f), (0f, 0f), (1f, 1f), (0f, 1f) };
                for (int i = 0; i < 6; i++)
                {
                    p.Add(quad[i].x); p.Add(quad[i].y); p.Add(quad[i].z);
                    n.Add(f.x); n.Add(f.y); n.Add(f.z);
                    u.Add(quv[i].Item1); u.Add(quv[i].Item2);
                }
            }
            return (p.ToArray(), n.ToArray(), u.ToArray());
        }

        // One mesh, one primitive, an embedded base colour image (the shape of the World tests' GLB fixtures).
        static byte[] BuildGlb(float[] positions, float[] normals, float[] uvs, byte[] image)
        {
            int count = positions.Length / 3;
            var bin = new MemoryStream();
            var views = new List<string>();
            var accessors = new List<string>();
            var attributes = new List<string>();
            int View(byte[] bytes)
            {
                while (bin.Length % 4 != 0) bin.WriteByte(0);
                views.Add("{\"buffer\":0,\"byteOffset\":" + bin.Length + ",\"byteLength\":" + bytes.Length + "}");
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
                accessors.Add("{\"bufferView\":" + view + ",\"componentType\":5126,\"count\":" + count + ",\"type\":\"" + type + "\"}");
                attributes.Add("\"" + attribute + "\":" + (accessors.Count - 1));
            }
            Floats("POSITION", positions, "VEC3");
            Floats("NORMAL", normals, "VEC3");
            Floats("TEXCOORD_0", uvs, "VEC2");
            int imageView = View(image);
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            byte[] buffer = bin.ToArray();
            string json = "{\"asset\":{\"version\":\"2.0\"},"
                + "\"buffers\":[{\"byteLength\":" + buffer.Length + "}],"
                + "\"bufferViews\":[" + string.Join(",", views) + "],"
                + "\"accessors\":[" + string.Join(",", accessors) + "],"
                + "\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0}}}],\"textures\":[{\"source\":0}],"
                + "\"images\":[{\"bufferView\":" + imageView + ",\"mimeType\":\"image/png\"}],"
                + "\"meshes\":[{\"primitives\":[{\"attributes\":{" + string.Join(",", attributes) + "},\"material\":0}]}]}";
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
    }
}
