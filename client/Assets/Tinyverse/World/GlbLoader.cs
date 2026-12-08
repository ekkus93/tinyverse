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

        /// <summary>A rule of the supported subset that a file breaks; the message names the rule.</summary>
        sealed class Refusal : Exception
        {
            public Refusal(string message) : base(message) { }
        }

        /// <summary>A test seam: called once the mesh is built, so a test can make a late failure and check cleanup.</summary>
        internal static Action TestFault;

        /// <summary>Loads the GLB bytes; null if they are not a usable GLB file.</summary>
        public static Result Load(byte[] glb) => Load(glb, out _);

        /// <summary>
        /// Loads the GLB bytes; null if they are not a usable GLB file, with the rule that failed in
        /// <paramref name="reason"/> (SPEC review fixes 2.4). Any exception releases what was built so far.
        /// </summary>
        public static Result Load(byte[] glb, out string reason)
        {
            reason = null;
            var partial = new Result();
            try
            {
                var result = LoadCore(glb, partial);
                if (result == null) reason = "the file is not a usable GLB";
                return result;
            }
            catch (Refusal e) { reason = e.Message; }
            catch (FormatException e) { reason = e.Message; }
            catch (Exception e) { reason = e.GetType().Name + ": " + e.Message; }
            if (partial.Mesh != null) Discard(partial.Mesh);
            return null;
        }

        static void Discard(UnityEngine.Object o)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        static Refusal Fail(string message) => new Refusal("the GLB is refused: " + message);

        static Result LoadCore(byte[] glb, Result partial)
        {
            if (glb == null || glb.Length < 28 || glb.Length > 1024 * 1024) throw Fail("it is too short, or over 1 MiB");
            if (glb[0] != 'g' || glb[1] != 'l' || glb[2] != 'T' || glb[3] != 'F') throw Fail("it lacks the glTF magic word");
            if (ReadU32(glb, 4) != 2) throw Fail("it is not glTF version 2");
            int length = (int)ReadU32(glb, 8);
            if (length != glb.Length) throw Fail("its length field does not match the file size");

            // Chunk 0 is the JSON, chunk 1 the binary buffer.
            int at = 12;
            string json = null;
            byte[] bin = null;
            for (int chunk = 0; chunk < 2; chunk++)
            {
                string name = chunk == 0 ? "JSON" : "BIN";
                if (at > glb.Length - 8) throw Fail("the " + name + " chunk is missing");
                int chunkLength = checked((int)ReadU32(glb, at));
                uint type = ReadU32(glb, at + 4);
                int start = at + 8;
                if (type != (chunk == 0 ? 0x4E4F534Au : 0x004E4942u)) throw Fail("the " + name + " chunk is missing or out of order");
                if (chunkLength % 4 != 0) throw Fail("the " + name + " chunk length " + chunkLength + " is not a multiple of 4");
                if (chunkLength > glb.Length - start) throw Fail("the " + name + " chunk runs past the end");
                if (chunk == 0) json = new UTF8Encoding(false, true).GetString(glb, start, chunkLength);
                else { bin = new byte[chunkLength]; Array.Copy(glb, start, bin, 0, chunkLength); }
                at = start + chunkLength;
            }
            if (at != glb.Length || json == null || bin == null) throw Fail("there is data after the BIN chunk");
            Dictionary<string, object> root;
            try { root = MiniJson.Parse(json) as Dictionary<string, object>; }
            catch (FormatException e) { throw Fail("invalid GLB JSON: " + e.Message); }
            if (root == null || !(root["asset"] is Dictionary<string, object> asset) ||
                !(asset["version"] is string version) || version != "2.0") throw Fail("asset.version is not 2.0");
            var buffers = List(root, "buffers");
            if (buffers == null || buffers.Count != 1 || !(buffers[0] is Dictionary<string, object> buffer) ||
                buffer.ContainsKey("uri")) throw Fail("the file needs exactly one buffer, held in the BIN chunk (no uri)");
            int used = Num(buffer["byteLength"]);
            if (used > bin.Length || bin.Length - used > 3)
                throw Fail("the buffer's byteLength " + used + " does not match the BIN chunk (" + bin.Length + " bytes)");
            ValidateGraph(root);
            var meshes = List(root, "meshes");
            if (meshes == null || meshes.Count == 0) throw Fail("meshes is missing or empty");
            // A model's orientation often lives on its nodes, not in the mesh: use the first node with a mesh, and
            // its world transform.
            int meshIndex = 0;
            var world = Matrix4x4.identity;
            FindMeshNode(root, ref meshIndex, ref world);
            if (meshIndex < 0 || meshIndex >= meshes.Count) throw Fail("meshes[" + meshIndex + "] does not exist");
            var mesh0 = meshes[meshIndex] as Dictionary<string, object>;
            var primitives = mesh0 == null ? null : List(mesh0, "primitives");
            var prim = primitives == null || primitives.Count == 0 ? null : primitives[0] as Dictionary<string, object>;
            if (prim == null) throw Fail("the mesh has no primitives");
            var attributes = prim.TryGetValue("attributes", out var a) ? a as Dictionary<string, object> : null;
            if (attributes == null || !attributes.ContainsKey("POSITION")) throw Fail("the primitive has no POSITION attribute");

            if (prim.ContainsKey("mode") && Num(prim["mode"]) != 4)
                throw Fail("the primitive's mode is " + Num(prim["mode"]) + ", not triangles (4)");
            var reader = new Reader(root, bin, used);
            var positions = reader.Vec(Num(attributes["POSITION"]), 3);
            float[] normals = attributes.ContainsKey("NORMAL") ? reader.Vec(Num(attributes["NORMAL"]), 3) : null;
            float[] uvs = attributes.ContainsKey("TEXCOORD_0") ? reader.Vec(Num(attributes["TEXCOORD_0"]), 2) : null;
            int vertices = positions.Length / 3;
            if (normals != null && normals.Length != positions.Length) throw Fail("NORMAL does not have one entry per vertex (" + vertices + ")");
            if (uvs != null && uvs.Length / 2 != vertices) throw Fail("TEXCOORD_0 does not have one entry per vertex (" + vertices + ")");
            int[] indices;
            if (prim.ContainsKey("indices"))
            {
                indices = reader.Indices(Num(prim["indices"]));
                if (indices.Length % 3 != 0) throw Fail("the index count " + indices.Length + " is not a multiple of 3");
            }
            else
            {
                if (vertices < 3 || vertices % 3 != 0) throw Fail(vertices + " vertices without indices are not whole triangles");
                indices = Sequence(vertices);
            }
            foreach (int index in indices)
                if (index < 0 || index >= vertices)
                    throw Fail("triangle index " + index + " is past the last vertex (" + vertices + " vertices)");

            byte[] image = reader.Image(prim); // Validate before creating a native mesh.
            partial.Mesh = Build(positions, normals, uvs, indices, world);
            TestFault?.Invoke();
            partial.Image = image;
            return partial;
        }

        static void ValidateGraph(Dictionary<string, object> root)
        {
            if (!root.ContainsKey("nodes")) return;
            var nodes = List(root, "nodes");
            if (nodes == null) throw Fail("nodes is not an array");
            if (nodes.Count > 4096) throw Fail("the GLB has " + nodes.Count + " nodes, over the 4096 nodes limit");
            var parents = new int[nodes.Count];
            for (int n = 0; n < nodes.Count; n++) parents[n] = -1;
            for (int n = 0; n < nodes.Count; n++)
            {
                if (!(nodes[n] is Dictionary<string, object> node)) throw Fail("node " + n + " is not an object");
                foreach (var key in new[] { "matrix", "translation", "rotation", "scale" })
                {
                    if (!node.ContainsKey(key)) continue;
                    var v = List(node, key);
                    int expected = key == "matrix" ? 16 : key == "rotation" ? 4 : 3;
                    if (v == null) throw Fail("node " + n + ": " + key + " is not an array");
                    if (v.Count != expected) throw Fail("node " + n + ": " + key + " needs " + expected + " numbers, has " + v.Count);
                    foreach (var f in v)
                        if (!(f is double d) || float.IsNaN((float)d) || float.IsInfinity((float)d))
                            throw Fail("node " + n + ": " + key + " has a value that is not a finite number");
                }
                if (node.ContainsKey("matrix") && (node.ContainsKey("translation") ||
                    node.ContainsKey("rotation") || node.ContainsKey("scale")))
                    throw Fail("node " + n + " has both a matrix and a translation, rotation or scale");
                if (node.ContainsKey("mesh"))
                {
                    var models = List(root, "meshes");
                    int m = Num(node["mesh"]);
                    if (models == null || m >= models.Count || !(models[m] is Dictionary<string, object>))
                        throw Fail("node " + n + ": meshes[" + m + "] does not exist or is not an object");
                }
                if (!node.ContainsKey("children")) continue;
                var kids = List(node, "children");
                if (kids == null) throw Fail("node " + n + ": children is not an array");
                foreach (var child in kids)
                {
                    int i = Num(child);
                    if (i >= nodes.Count) throw Fail("node " + n + " has child " + i + ", which does not exist");
                    if (parents[i] >= 0) throw Fail("node " + i + " is listed as a child more than once");
                    parents[i] = n;
                }
            }
            var seen = new bool[nodes.Count];
            var work = new Stack<(int index, int depth)>();
            for (int i = 0; i < nodes.Count; i++) if (parents[i] < 0) work.Push((i, 1));
            int visits = 0;
            while (work.Count > 0)
            {
                var (i, depth) = work.Pop();
                if (depth > 64) throw Fail("the node graph is deeper than 64 levels at node " + i);
                if (seen[i] || ++visits > 4096) throw Fail("node " + i + " is its own ancestor");
                seen[i] = true;
                var node = (Dictionary<string, object>)nodes[i];
                if (List(node, "children") is List<object> kids)
                    foreach (var child in kids) work.Push((Num(child), depth + 1));
            }
            if (visits != nodes.Count)
            {
                // Everything not reached from a root hangs below a cycle: walking up long enough lands on it.
                int start = 0;
                while (seen[start]) start++;
                int onCycle = start;
                for (int step = 0; step < nodes.Count; step++) onCycle = parents[onCycle] >= 0 ? parents[onCycle] : onCycle;
                throw Fail("node " + onCycle + " is its own ancestor");
            }
            if (root.ContainsKey("scenes"))
            {
                var scenes = List(root, "scenes");
                int i = root.ContainsKey("scene") ? Num(root["scene"]) : 0;
                if (scenes == null || i >= scenes.Count || !(scenes[i] is Dictionary<string, object> scene))
                    throw Fail("scenes[" + i + "] does not exist or is not an object");
                var roots = List(scene, "nodes");
                if (roots == null) throw Fail("the scene has no nodes array");
                var unique = new HashSet<int>();
                foreach (var r in roots)
                {
                    int n = Num(r);
                    if (n >= nodes.Count) throw Fail("the scene lists node " + n + ", which does not exist");
                    if (!unique.Add(n)) throw Fail("the scene lists node " + n + " more than once");
                    if (parents[n] >= 0) throw Fail("scene node " + n + " is not a root: it is a child of node " + parents[n]);
                }
            }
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

        static float F(object o)
        {
            if (!(o is double d)) throw new FormatException("expected a number");
            float f = (float)d;
            if (float.IsNaN(f) || float.IsInfinity(f)) throw new FormatException("non-finite coordinate");
            return f;
        }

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
                if (!Finite(v.x) || !Finite(v.y) || !Finite(v.z)) throw new FormatException("non-finite transformed position");
                verts[i] = v;
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
            // Fit into a unit cube centred on the origin, per axis (SPEC 22.2).
            var size = max - min;
            var centre = min * 0.5f + max * 0.5f;
            if (!Finite(size.x) || !Finite(size.y) || !Finite(size.z)) throw new FormatException("model bounds overflow");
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
            try
            {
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
            catch
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
                else UnityEngine.Object.DestroyImmediate(mesh);
                throw;
            }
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

        static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        static int Num(object o)
        {
            if (!(o is double d) || double.IsNaN(d) || double.IsInfinity(d) || d < 0 || d > int.MaxValue || d != Math.Truncate(d))
                throw new FormatException("expected a nonnegative integer");
            return (int)d;
        }

        /// <summary>Reads image dimensions without asking Unity to allocate the decoded pixels.</summary>
        public static bool ImageDimensions(byte[] bytes, out int width, out int height) =>
            ImageDimensions(bytes, out width, out height, out _);

        /// <summary>
        /// Reads a PNG or JPEG size from its header, or says why it cannot. The JPEG rule is the server's
        /// (SPEC review fixes 2.1, <c>assets.rs</c>): a segment length below 2 or past the end of the data refuses the
        /// file; a start-of-frame under 8 bytes is never skipped; the first frame gives the size, and 0 refuses it.
        /// </summary>
        public static bool ImageDimensions(byte[] bytes, out int width, out int height, out string reason)
        {
            width = height = 0;
            reason = null;
            if (bytes == null) { reason = "there is no image"; return false; }
            if (bytes.Length >= 8 && bytes[0] == 137 && Encoding.ASCII.GetString(bytes, 1, 7) == "PNG\r\n\x1a\n")
            {
                if (bytes.Length < 24 || Encoding.ASCII.GetString(bytes, 12, 4) != "IHDR")
                {
                    reason = "the PNG has no header";
                    return false;
                }
                uint W(int i) => ((uint)bytes[i] << 24) | ((uint)bytes[i + 1] << 16) | ((uint)bytes[i + 2] << 8) | bytes[i + 3];
                width = W(16) > int.MaxValue ? int.MaxValue : (int)W(16);
                height = W(20) > int.MaxValue ? int.MaxValue : (int)W(20);
                return true;
            }
            if (bytes.Length < 2 || bytes[0] != 255 || bytes[1] != 216) { reason = "the image is not a PNG or a JPEG"; return false; }
            int at = 2;
            while (true)
            {
                if (at + 2 > bytes.Length || bytes[at] != 255) { reason = "the JPEG has no frame header"; return false; }
                int marker = bytes[at + 1];
                if (marker == 255) { at++; continue; }
                if (marker == 216 || marker == 1 || (marker >= 208 && marker <= 215)) { at += 2; continue; }
                if (at + 4 > bytes.Length) { reason = "the JPEG is cut short"; return false; }
                int size = (bytes[at + 2] << 8) | bytes[at + 3];
                if (size < 2 || at + 2 + size > bytes.Length)
                {
                    reason = "the JPEG segment at byte " + at + " has length " + size + ", which is invalid or runs past the end";
                    return false;
                }
                if (marker >= 192 && marker <= 194)
                {
                    if (size < 8)
                    {
                        reason = "the JPEG frame header at byte " + at + " is " + size + " bytes, under 8";
                        return false;
                    }
                    height = (bytes[at + 5] << 8) | bytes[at + 6];
                    width = (bytes[at + 7] << 8) | bytes[at + 8];
                    if (width == 0 || height == 0)
                    {
                        width = height = 0;
                        reason = "the JPEG has a size of 0";
                        return false;
                    }
                    return true;
                }
                at += size + 2;
            }
        }

        /// <summary>Reads accessors and buffer views out of the binary chunk.</summary>
        sealed class Reader
        {
            readonly Dictionary<string, object> root;
            readonly byte[] bin;
            readonly int length;

            public Reader(Dictionary<string, object> root, byte[] bin, int length)
            {
                this.root = root;
                this.bin = bin;
                this.length = length;
            }

            Dictionary<string, object> Item(string list, int index)
            {
                var items = List(root, list);
                return items != null && index >= 0 && index < items.Count ? items[index] as Dictionary<string, object> : null;
            }

            Dictionary<string, object> Need(string list, int index) =>
                Item(list, index) ?? throw Fail(list + "[" + index + "] does not exist or is not an object");

            /// <summary>The floats of a float accessor of <paramref name="components"/> per element.</summary>
            public float[] Vec(int accessor, int components)
            {
                var acc = Need("accessors", accessor);
                if (Num(acc["componentType"]) != 5126) throw Fail("accessors[" + accessor + "] has componentType " + Num(acc["componentType"]) + ", not a supported one");
                string want = components == 3 ? "VEC3" : "VEC2";
                if (!(acc["type"] is string kind) || kind != want) throw Fail("accessors[" + accessor + "] has a type other than " + want);
                int count = Num(acc["count"]);
                var (data, stride) = View(accessor, acc, components, 4);
                var floats = new float[count * components];
                for (int i = 0; i < count; i++)
                    for (int c = 0; c < components; c++)
                    {
                        float value = BitConverter.ToSingle(bin, data + i * stride + 4 * c);
                        if (!Finite(value)) throw Fail("accessors[" + accessor + "] has a coordinate that is not finite");
                        floats[i * components + c] = value;
                    }
                return floats;
            }

            /// <summary>The indices of an unsigned byte, short or int accessor.</summary>
            public int[] Indices(int accessor)
            {
                var acc = Need("accessors", accessor);
                if (!(acc["type"] is string kind) || kind != "SCALAR") throw Fail("accessors[" + accessor + "] has a type other than SCALAR");
                int type = Num(acc["componentType"]);
                int size = type == 5123 ? 2 : type == 5125 ? 4 : type == 5121 ? 1 : 0;
                if (size == 0) throw Fail("accessors[" + accessor + "] has componentType " + type + ", not a supported one");
                int count = Num(acc["count"]);
                var (data, stride) = View(accessor, acc, 1, size);
                var result = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int at = data + i * stride;
                    result[i] = size == 1 ? bin[at] : size == 2 ? bin[at] | (bin[at + 1] << 8) : (int)ReadU32(bin, at);
                }
                return result;
            }

            /// <summary>
            /// The start offset in the binary chunk and the stride of an accessor's elements. The caller has checked
            /// the component type and passes its size and the number of components, so nothing is guessed here.
            /// </summary>
            (int, int) View(int accessor, Dictionary<string, object> acc, int components, int componentSize)
            {
                string name = "accessors[" + accessor + "]";
                if (acc.ContainsKey("sparse") || (acc.TryGetValue("normalized", out var normalised) &&
                    (!(normalised is bool value) || value))) throw Fail(name + " is sparse or normalized, which is not supported");
                int elementSize = components * componentSize;
                int count = Num(acc["count"]);
                if (count == 0) throw Fail(name + " has a count of 0");
                if (!acc.ContainsKey("bufferView")) throw Fail(name + " has no bufferView");
                int viewIndex = Num(acc["bufferView"]);
                var view = Item("bufferViews", viewIndex) ?? throw Fail("bufferViews[" + viewIndex + "] does not exist or is not an object");
                if (Num(view["buffer"]) != 0) throw Fail("bufferViews[" + viewIndex + "] is not in buffer 0");
                int baseOffset = view.ContainsKey("byteOffset") ? Num(view["byteOffset"]) : 0;
                int viewLength = Num(view["byteLength"]);
                if (viewLength == 0) throw Fail("bufferViews[" + viewIndex + "] is empty");
                if ((long)baseOffset + viewLength > length) throw Fail("bufferViews[" + viewIndex + "] runs past its buffer");
                int local = acc.ContainsKey("byteOffset") ? Num(acc["byteOffset"]) : 0;
                int stride = view.ContainsKey("byteStride") ? Num(view["byteStride"]) : elementSize;
                if (stride < elementSize || stride > 252 || stride % componentSize != 0)
                    throw Fail(name + " has byteStride " + stride + ": it must be " + elementSize + " to 252 and a multiple of " + componentSize);
                long start = (long)baseOffset + local;
                if (start % componentSize != 0) throw Fail(name + " starts at byte " + start + ", not a multiple of " + componentSize);
                long end = start + (long)(count - 1) * stride + elementSize;
                if (end > (long)baseOffset + viewLength) throw Fail(name + " runs past its buffer view");
                return ((int)start, stride);
            }

            /// <summary>The bytes of the base colour image, if the primitive's material has one (embedded in the file).</summary>
            public byte[] Image(Dictionary<string, object> prim)
            {
                if (!prim.TryGetValue("material", out var m)) return null;
                var mat = Need("materials", Num(m));
                var pbr = mat.TryGetValue("pbrMetallicRoughness", out var p) ? p as Dictionary<string, object> : null;
                var baseTex = pbr != null && pbr.TryGetValue("baseColorTexture", out var t) ? t as Dictionary<string, object> : null;
                if (baseTex == null) return null;
                var tex = Need("textures", Num(baseTex["index"]));
                if (!tex.ContainsKey("source")) throw Fail("the base colour texture has no source");
                int source = Num(tex["source"]);
                var image = Need("images", source);
                if (!image.ContainsKey("bufferView")) throw Fail("image " + source + " has no bufferView (only embedded images are supported)");
                int viewIndex = Num(image["bufferView"]);
                var view = Need("bufferViews", viewIndex);
                int offset = view.ContainsKey("byteOffset") ? Num(view["byteOffset"]) : 0;
                int length = Num(view["byteLength"]);
                if (Num(view["buffer"]) != 0) throw Fail("bufferViews[" + viewIndex + "] is not in buffer 0");
                if (length == 0) throw Fail("bufferViews[" + viewIndex + "] is empty");
                if ((long)offset + length > this.length) throw Fail("bufferViews[" + viewIndex + "] runs past its buffer");
                var bytes = new byte[length];
                Array.Copy(bin, offset, bytes, 0, length);
                // The server refuses a model whose image it cannot measure, so an unreadable one is refused here too.
                if (!ImageDimensions(bytes, out int width, out int height, out string why)) throw Fail("image " + source + ": " + why);
                if (width <= 0 || height <= 0) throw Fail("image " + source + " has a size of 0");
                if (width > 1024 || height > 1024)
                    throw Fail("image " + source + " is " + width + " x " + height + ", over the 1024 px limit");
                return bytes;
            }
        }
    }
}
