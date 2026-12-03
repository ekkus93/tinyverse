using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Reads a binary glTF 2.0 file (GLB, SPEC 22) into a Unity mesh: the first primitive of the first mesh a scene
    /// node uses (with that node's transform applied, parents included), with its
    /// positions, normals, texture coordinates and triangles, and its base colour image if it has one. Converted to
    /// Unity's left-handed, Y-up space (x is mirrored, so the winding is reversed). The mesh is fitted into a unit cube
    /// centred on the origin, so an object's scale gives its size (SPEC 22.2).
    /// </summary>
    public static class GlbLoader
    {
        /// <summary>The result of a load: the mesh, and the image bytes and their kind if the model has one.</summary>
        public sealed class Result
        {
            public Mesh Mesh;
            public byte[] Image;
        }

        /// <summary>Loads the GLB bytes; null if they are not a usable GLB file.</summary>
        public static Result Load(byte[] glb)
        {
            if (glb == null || glb.Length < 20) return null;
            if (glb[0] != 'g' || glb[1] != 'l' || glb[2] != 'T' || glb[3] != 'F') return null;
            if (ReadU32(glb, 4) != 2) return null;
            int length = (int)ReadU32(glb, 8);
            if (length != glb.Length) return null;

            // Chunk 0 is the JSON, chunk 1 the binary buffer.
            int at = 12;
            string json = null;
            byte[] bin = null;
            while (at + 8 <= glb.Length)
            {
                int chunkLength = (int)ReadU32(glb, at);
                uint type = ReadU32(glb, at + 4);
                int start = at + 8;
                if (chunkLength < 0 || start + chunkLength > glb.Length) return null;
                if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(glb, start, chunkLength); // "JSON"
                else if (type == 0x004E4942) { bin = new byte[chunkLength]; Array.Copy(glb, start, bin, 0, chunkLength); } // "BIN\0"
                at = start + chunkLength;
            }
            if (json == null || bin == null) return null;

            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return null;
            var meshes = List(root, "meshes");
            if (meshes == null || meshes.Count == 0) return null;
            // A model's orientation often lives on its nodes, not in the mesh: use the first node with a mesh, and
            // its world transform.
            int meshIndex = 0;
            var world = Matrix4x4.identity;
            FindMeshNode(root, ref meshIndex, ref world);
            if (meshIndex < 0 || meshIndex >= meshes.Count) return null;
            var mesh0 = meshes[meshIndex] as Dictionary<string, object>;
            var primitives = mesh0 == null ? null : List(mesh0, "primitives");
            var prim = primitives == null || primitives.Count == 0 ? null : primitives[0] as Dictionary<string, object>;
            if (prim == null) return null;
            var attributes = prim.TryGetValue("attributes", out var a) ? a as Dictionary<string, object> : null;
            if (attributes == null || !attributes.ContainsKey("POSITION")) return null;

            var reader = new Reader(root, bin);
            var positions = reader.Vec(Num(attributes["POSITION"]), 3);
            if (positions == null || positions.Length == 0) return null;
            float[] normals = attributes.ContainsKey("NORMAL") ? reader.Vec(Num(attributes["NORMAL"]), 3) : null;
            float[] uvs = attributes.ContainsKey("TEXCOORD_0") ? reader.Vec(Num(attributes["TEXCOORD_0"]), 2) : null;
            int[] indices = prim.ContainsKey("indices") ? reader.Indices(Num(prim["indices"])) : Sequence(positions.Length / 3);
            if (indices == null || indices.Length < 3) return null;

            var result = new Result { Mesh = Build(positions, normals, uvs, indices, world) };
            result.Image = reader.Image(prim);
            return result;
        }

        /// <summary>Finds the first node with a mesh, depth first from the scene's roots, and its world transform.</summary>
        static void FindMeshNode(Dictionary<string, object> root, ref int meshIndex, ref Matrix4x4 world)
        {
            var nodes = List(root, "nodes");
            if (nodes == null || nodes.Count == 0) return;
            List<object> roots = null;
            var scenes = List(root, "scenes");
            if (scenes != null && scenes.Count > 0)
            {
                int scene = root.ContainsKey("scene") ? Num(root["scene"]) : 0;
                if (scene >= 0 && scene < scenes.Count && scenes[scene] is Dictionary<string, object> s) roots = List(s, "nodes");
            }
            if (roots == null)
            {
                // No scene: the roots are the nodes that are nobody's child.
                var isChild = new HashSet<int>();
                foreach (var o in nodes)
                    if (o is Dictionary<string, object> node && List(node, "children") is List<object> kids)
                        foreach (var k in kids) isChild.Add(Num(k));
                roots = new List<object>();
                for (int i = 0; i < nodes.Count; i++) if (!isChild.Contains(i)) roots.Add((double)i);
            }
            foreach (var r in roots)
                if (Visit(nodes, Num(r), Matrix4x4.identity, 0, ref meshIndex, ref world)) return;
        }

        static bool Visit(List<object> nodes, int index, Matrix4x4 parent, int depth, ref int meshIndex, ref Matrix4x4 world)
        {
            if (depth > 64 || index < 0 || index >= nodes.Count || !(nodes[index] is Dictionary<string, object> node)) return false;
            var m = parent * Local(node);
            if (node.ContainsKey("mesh"))
            {
                meshIndex = Num(node["mesh"]);
                world = m;
                return true;
            }
            if (List(node, "children") is List<object> kids)
                foreach (var k in kids)
                    if (Visit(nodes, Num(k), m, depth + 1, ref meshIndex, ref world)) return true;
            return false;
        }

        /// <summary>A node's local transform: its matrix (column-major, like Unity's), or its translation, rotation and scale.</summary>
        static Matrix4x4 Local(Dictionary<string, object> node)
        {
            if (List(node, "matrix") is List<object> mx && mx.Count == 16)
            {
                var m = new Matrix4x4();
                for (int i = 0; i < 16; i++) m[i] = (float)(double)mx[i];
                return m;
            }
            var t = Vector3.zero;
            var r = Quaternion.identity;
            var s = Vector3.one;
            if (List(node, "translation") is List<object> tl && tl.Count == 3) t = new Vector3(F(tl[0]), F(tl[1]), F(tl[2]));
            if (List(node, "rotation") is List<object> rl && rl.Count == 4) r = new Quaternion(F(rl[0]), F(rl[1]), F(rl[2]), F(rl[3]));
            if (List(node, "scale") is List<object> sl && sl.Count == 3) s = new Vector3(F(sl[0]), F(sl[1]), F(sl[2]));
            return Matrix4x4.TRS(t, r, s);
        }

        static float F(object o) => (float)(double)o;

        static Mesh Build(float[] p, float[] n, float[] uv, int[] idx, Matrix4x4 world)
        {
            // The node transform is applied in glTF's own space, before the mirror into Unity's. Normals take the
            // inverse transpose; a transform that mirrors (negative determinant) undoes the winding flip below.
            var normalMatrix = world.inverse.transpose;
            bool nodeMirrors = world.determinant < 0f;
            int count = p.Length / 3;
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            var verts = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                // glTF is right-handed: mirror x for Unity's left-handed space.
                var g = world.MultiplyPoint3x4(new Vector3(p[3 * i], p[3 * i + 1], p[3 * i + 2]));
                var v = new Vector3(-g.x, g.y, g.z);
                verts[i] = v;
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
            // Fit into a unit cube centred on the origin, per axis (SPEC 22.2).
            var size = max - min;
            var centre = (min + max) * 0.5f;
            // An axis thinner than rounding error is flat: stretching it would turn float noise into a full side.
            float flat = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) * 1e-5f;
            for (int i = 0; i < count; i++)
            {
                var v = verts[i] - centre;
                verts[i] = new Vector3(
                    size.x > flat ? v.x / size.x : 0f,
                    size.y > flat ? v.y / size.y : 0f,
                    size.z > flat ? v.z / size.z : 0f);
            }
            var tris = new int[idx.Length];
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                // Mirroring reverses the winding.
                tris[t] = idx[t];
                tris[t + 1] = nodeMirrors ? idx[t + 1] : idx[t + 2];
                tris[t + 2] = nodeMirrors ? idx[t + 2] : idx[t + 1];
            }
            var mesh = new Mesh { name = "GLB" };
            mesh.indexFormat = count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = verts;
            if (n != null && n.Length == p.Length)
            {
                var normals = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    var g = normalMatrix.MultiplyVector(new Vector3(n[3 * i], n[3 * i + 1], n[3 * i + 2])).normalized;
                    normals[i] = new Vector3(-g.x, g.y, g.z);
                }
                mesh.normals = normals;
            }
            if (uv != null && uv.Length / 2 == count)
            {
                var uvs = new Vector2[count];
                for (int i = 0; i < count; i++) uvs[i] = new Vector2(uv[2 * i], 1f - uv[2 * i + 1]); // glTF's origin is the top
                mesh.uv = uvs;
            }
            mesh.triangles = tris;
            if (n == null) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        static int[] Sequence(int count)
        {
            var s = new int[count];
            for (int i = 0; i < count; i++) s[i] = i;
            return s;
        }

        static uint ReadU32(byte[] b, int at) => (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));

        static List<object> List(Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) ? v as List<object> : null;

        static int Num(object o) => (int)(double)o;

        /// <summary>Reads accessors and buffer views out of the binary chunk.</summary>
        sealed class Reader
        {
            readonly Dictionary<string, object> root;
            readonly byte[] bin;

            public Reader(Dictionary<string, object> root, byte[] bin)
            {
                this.root = root;
                this.bin = bin;
            }

            Dictionary<string, object> Item(string list, int index)
            {
                var items = List(root, list);
                return items != null && index >= 0 && index < items.Count ? items[index] as Dictionary<string, object> : null;
            }

            /// <summary>The floats of a float accessor of <paramref name="components"/> per element.</summary>
            public float[] Vec(int accessor, int components)
            {
                var acc = Item("accessors", accessor);
                if (acc == null || Num(acc["componentType"]) != 5126) return null;
                int count = Num(acc["count"]);
                var (data, stride) = View(acc, 4 * components);
                if (data == null) return null;
                var floats = new float[count * components];
                for (int i = 0; i < count; i++)
                    for (int c = 0; c < components; c++)
                        floats[i * components + c] = BitConverter.ToSingle(bin, data + i * stride + 4 * c);
                return floats;
            }

            /// <summary>The indices of an unsigned short or unsigned int accessor.</summary>
            public int[] Indices(int accessor)
            {
                var acc = Item("accessors", accessor);
                if (acc == null) return null;
                int type = Num(acc["componentType"]);
                int size = type == 5123 ? 2 : type == 5125 ? 4 : type == 5121 ? 1 : 0;
                if (size == 0) return null;
                int count = Num(acc["count"]);
                var (data, stride) = View(acc, size);
                if (data == null) return null;
                var result = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int at = data + i * stride;
                    result[i] = size == 1 ? bin[at] : size == 2 ? bin[at] | (bin[at + 1] << 8) : (int)ReadU32(bin, at);
                }
                return result;
            }

            /// <summary>The start offset in the binary chunk and the stride of an accessor's elements.</summary>
            (int, int) View(Dictionary<string, object> acc, int elementSize)
            {
                int viewIndex = acc.ContainsKey("bufferView") ? Num(acc["bufferView"]) : -1;
                var view = viewIndex < 0 ? null : Item("bufferViews", viewIndex);
                if (view == null) return (-1, 0);
                int offset = (acc.ContainsKey("byteOffset") ? Num(acc["byteOffset"]) : 0)
                    + (view.ContainsKey("byteOffset") ? Num(view["byteOffset"]) : 0);
                int stride = view.ContainsKey("byteStride") ? Num(view["byteStride"]) : elementSize;
                int end = offset + (acc.ContainsKey("count") ? Num(acc["count"]) : 0) * stride;
                if (offset < 0 || end > bin.Length) return (-1, 0);
                return (offset, stride);
            }

            /// <summary>The bytes of the base colour image, if the primitive's material has one (embedded in the file).</summary>
            public byte[] Image(Dictionary<string, object> prim)
            {
                if (!prim.TryGetValue("material", out var m)) return null;
                var mat = Item("materials", Num(m));
                var pbr = mat != null && mat.TryGetValue("pbrMetallicRoughness", out var p) ? p as Dictionary<string, object> : null;
                var baseTex = pbr != null && pbr.TryGetValue("baseColorTexture", out var t) ? t as Dictionary<string, object> : null;
                if (baseTex == null) return null;
                var tex = Item("textures", Num(baseTex["index"]));
                if (tex == null || !tex.ContainsKey("source")) return null;
                var image = Item("images", Num(tex["source"]));
                if (image == null || !image.ContainsKey("bufferView")) return null;
                var view = Item("bufferViews", Num(image["bufferView"]));
                if (view == null) return null;
                int offset = view.ContainsKey("byteOffset") ? Num(view["byteOffset"]) : 0;
                int length = Num(view["byteLength"]);
                if (offset < 0 || offset + length > bin.Length) return null;
                var bytes = new byte[length];
                Array.Copy(bin, offset, bytes, 0, length);
                return bytes;
            }
        }
    }
}
