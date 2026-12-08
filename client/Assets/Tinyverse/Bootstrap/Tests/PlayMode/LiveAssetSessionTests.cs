using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Google.Protobuf;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A stationary scene of 100 distinct referenced assets on the actual Rust server (follow-up A5, K7): the world is
    /// a fresh loopback world, seeded through the server's normal protocol paths (AssetPut and ObjectCreate) by several
    /// builder connections at once, each kept under the server's normal per-connection rate limits, which are not
    /// raised. The normal client session then joins with those same limits. Every mesh name has its own model (its own
    /// vertex count and positions) and every image its own colour, so each object must show the content of the name it
    /// references, not merely some loaded asset; no object is ever edited by the client.
    /// The fake-transport tests in AssetFetchSessionTests keep the retry, failure and priority cases.
    /// </summary>
    public sealed class LiveAssetSessionTests
    {
        const int Meshes = 60, Images = 40;
        /// <summary>Every reference must be drawn within this long of the snapshot being complete.</summary>
        const float LoadDeadlineSeconds = 60f;

        /// <summary>
        /// The server limits AssetPut per connection (a token bucket of five, refilled at one a second), and a second
        /// connection of the same user replaces the first, so seeding spreads the uploads over this many builder users.
        /// With the watcher and the visitor that is 14 of the world's 16 places, even if a seeder's place has not been
        /// given back yet when they join.
        /// </summary>
        const int Seeders = 12;
        const int AssetPutBurst = 5;
        const float AssetPutPace = 1.1f;
        const float SeedDeadlineSeconds = 60f;

        ServerFixture server;
        SessionHarness visitor;
        Observer watcher;
        readonly List<Observer> seeders = new List<Observer>();
        readonly List<string> seederTokens = new List<string>();
        readonly ulong[] meshObjects = new ulong[Meshes];
        readonly ulong[] imageObjects = new ulong[Images];

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // Skips (Assert.Ignore) when the server binary is not built.
            server = new ServerFixture("Hundred Assets", template: "empty");
            // Builder users for seeding, made the way a host makes them, before the server starts.
            for (int k = 0; k < Seeders; k++)
            {
                string output = server.Tool("token", "create", "--name", $"Seeder {k}", "--role", "builder", server.WorldDir);
                // The output has a line "token:   <hex>"; the token is shown only once, so it is read from here.
                seederTokens.Add(output.Split('\n', '\r').Select(l => l.Trim())
                    .First(l => l.StartsWith("token:")).Substring("token:".Length).Trim());
            }
            MeshAssets.Clear();
            TextureAssets.Clear();
            yield return server.Start();
            visitor = new SessionHarness();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var s in seeders) s.Dispose();
            seeders.Clear();
            watcher?.Dispose();
            visitor?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        // ---- content: each name its own ----

        static Color PictureColour(int i) => new Color((i * 37 % 100) / 100f, (i * 59 % 100) / 100f, (i * 17 % 100) / 100f);

        static byte[] Picture(int i)
        {
            var t = new Texture2D(16, 16, TextureFormat.RGB24, false);
            // Each image has its own colour on its left half (any two differ by at least 0.15 in some channel).
            var c = PictureColour(i);
            for (int x = 0; x < 16; x++) for (int y = 0; y < 16; y++) t.SetPixel(x, y, x < 8 ? c : Color.white);
            t.Apply();
            byte[] bytes = i % 2 == 0 ? t.EncodeToPNG() : t.EncodeToJPG(95);
            UnityEngine.Object.Destroy(t);
            return bytes;
        }

        /// <summary>
        /// The model of mesh-<paramref name="i"/>, in glTF's space: a row of i + 1 triangles (so 3(i + 1) vertices, a
        /// count no other name has), each a little taller and deeper than the last, with heights that depend on i.
        /// </summary>
        static Vector3[] ModelPositions(int i)
        {
            var p = new Vector3[3 * (i + 1)];
            for (int k = 0; k <= i; k++)
            {
                p[3 * k] = new Vector3(k, 0f, 0f);
                p[3 * k + 1] = new Vector3(k + 1f, 0f, 0.1f * k);
                p[3 * k + 2] = new Vector3(k + 0.5f, 1f + 0.37f * ((k * 7 + i * 3) % 11), 0.05f * i);
            }
            return p;
        }

        /// <summary>
        /// What the client must draw for mesh-<paramref name="i"/> (SPEC 22.2): x mirrored into Unity's left-handed
        /// space, then each axis fitted into a unit cube centred on the origin. Worked out here, not by the loader.
        /// </summary>
        static Vector3[] ExpectedVertices(int i)
        {
            var p = ModelPositions(i).Select(v => new Vector3(-v.x, v.y, v.z)).ToArray();
            Vector3 min = p[0], max = p[0];
            foreach (var v in p) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
            Vector3 size = max - min, centre = (min + max) * 0.5f;
            return p.Select(v => new Vector3(
                size.x > 0f ? (v.x - centre.x) / size.x : 0f,
                size.y > 0f ? (v.y - centre.y) / size.y : 0f,
                size.z > 0f ? (v.z - centre.z) / size.z : 0f)).ToArray();
        }

        /// <summary>A GLB of one primitive with POSITION only (whole triangles, no indices).</summary>
        static byte[] Model(int i)
        {
            var positions = ModelPositions(i);
            var bin = new MemoryStream();
            var w = new BinaryWriter(bin);
            foreach (var v in positions) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
            w.Flush();
            byte[] buffer = bin.ToArray();
            Vector3 min = positions[0], max = positions[0];
            foreach (var v in positions) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
            string F(float f) => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            string json = "{\"asset\":{\"version\":\"2.0\"},"
                + $"\"buffers\":[{{\"byteLength\":{buffer.Length}}}],"
                + $"\"bufferViews\":[{{\"buffer\":0,\"byteOffset\":0,\"byteLength\":{buffer.Length}}}],"
                + $"\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":{positions.Length},\"type\":\"VEC3\","
                + $"\"min\":[{F(min.x)},{F(min.y)},{F(min.z)}],\"max\":[{F(max.x)},{F(max.y)},{F(max.z)}]}}],"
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

        static Vector3 Place(int i) => new Vector3(i % 10 * 3f - 14f, 1f, i / 10 * 3f - 9f);

        // ---- seeding: several builders at once, each within its own limits ----

        /// <summary>One request of one seeder; uploads are paced to that seeder's AssetPut bucket.</summary>
        sealed class Job
        {
            public P.ClientMessage Message;
            public P.ServerMessage.BodyOneofCase Expected;
            public string What;
            public Action<P.ServerMessage> OnReply;
            public bool Upload => Message.BodyCase == P.ClientMessage.BodyOneofCase.AssetPut;
        }

        sealed class Lane
        {
            public Observer Conn;
            public readonly Queue<Job> Jobs = new Queue<Job>();
            public Job Current;
            public Task<P.ServerMessage> Pending;
            public int Uploads;
            public float LastUpload = -10f;
        }

        IEnumerator Seed()
        {
            float started = Time.realtimeSinceStartup;
            var lanes = new List<Lane>();
            for (int k = 0; k < Seeders; k++)
            {
                var o = new Observer();
                seeders.Add(o);
                lanes.Add(new Lane { Conn = o });
            }
            // Join all at once: each Join only waits for its own Welcome, so start them together.
            var joins = lanes.Select((l, k) => l.Conn.Join(server.Url, $"Seeder {k}", seederTokens[k])).ToList();
            yield return RunTogether(joins);

            // Asset j and the object that names it go through lane j % Seeders: the upload first, then the create.
            var creates = new List<Job>();
            for (int j = 0; j < Meshes + Images; j++)
            {
                bool mesh = j < Meshes;
                int n = mesh ? j : j - Meshes;
                string name = mesh ? $"mesh-{n}" : $"image-{n}";
                byte[] data = mesh ? Model(n) : Picture(n);
                var spec = new P.ObjectSpec
                {
                    Name = mesh ? "model" : "picture", Shape = P.Shape.Box, Position = ProtoConvert.ToProto(Place(j)),
                    Scale = new P.Vec3 { X = 1, Y = 1, Z = 1 }, Color = new P.Color { R = 1, G = 1, B = 1, A = 1 },
                    Material = P.Material.Matte, Solid = false,
                };
                if (mesh) spec.Mesh = name; else spec.Texture = name;
                var lane = lanes[j % Seeders];
                lane.Jobs.Enqueue(new Job
                {
                    Message = new P.ClientMessage { AssetPut = new P.AssetPut { Name = name, Data = ByteString.CopyFrom(data) } },
                    Expected = P.ServerMessage.BodyOneofCase.Ack, What = "upload of " + name,
                });
                creates.Add(new Job
                {
                    Message = new P.ClientMessage { ObjectCreate = new P.ObjectCreate { Spec = spec } },
                    Expected = P.ServerMessage.BodyOneofCase.ObjectCreated, What = "create of the object naming " + name,
                    OnReply = r => { if (mesh) meshObjects[n] = r.ObjectCreated.Object.Id; else imageObjects[n] = r.ObjectCreated.Object.Id; },
                });
            }
            // Creates follow every upload of their lane. ObjectCreate allows a burst of 60 a connection: no pacing.
            for (int j = 0; j < creates.Count; j++) lanes[j % Seeders].Jobs.Enqueue(creates[j]);

            float deadline = Time.realtimeSinceStartup + SeedDeadlineSeconds;
            while (lanes.Any(l => l.Jobs.Count > 0 || l.Pending != null))
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("seeding did not finish within " + SeedDeadlineSeconds + "s");
                float now = Time.realtimeSinceStartup;
                foreach (var l in lanes)
                {
                    if (l.Pending != null)
                    {
                        if (!l.Pending.IsCompleted) continue;
                        if (l.Pending.IsFaulted) throw l.Pending.Exception.InnerException ?? l.Pending.Exception;
                        var reply = l.Pending.Result;
                        Assert.AreEqual(l.Current.Expected, reply.BodyCase, l.Current.What + ": " + reply);
                        l.Current.OnReply?.Invoke(reply);
                        l.Pending = null;
                    }
                    if (l.Jobs.Count == 0) continue;
                    var next = l.Jobs.Peek();
                    // The server's own limit, kept: five uploads at once on a connection, then one a second.
                    if (next.Upload && l.Uploads >= AssetPutBurst && now - l.LastUpload < AssetPutPace) continue;
                    l.Jobs.Dequeue();
                    if (next.Upload) { l.Uploads++; l.LastUpload = now; }
                    l.Current = next;
                    l.Pending = l.Conn.Conn.RequestAsync(next.Message);
                }
                yield return null;
            }
            foreach (var s in seeders) s.Dispose();
            seeders.Clear();
            Debug.Log($"[LiveAssetSessionTests] seeded 100 assets and objects through {Seeders} builders in {Time.realtimeSinceStartup - started:F1}s");

            // An owner connection stays on to count any ObjectUpdated the server broadcasts while the visitor runs.
            watcher = new Observer();
            yield return watcher.Join(server.Url, "Watcher", server.OwnerToken);
            watcher.Conn.ObjectUpdated += (m, _) => updates++;
        }

        /// <summary>Steps several coroutines on the same frames until all have finished.</summary>
        static IEnumerator RunTogether(List<IEnumerator> routines)
        {
            var stacks = routines.Select(r => new Stack<IEnumerator>(new[] { r })).ToList();
            while (stacks.Any(s => s.Count > 0))
            {
                foreach (var s in stacks)
                {
                    while (s.Count > 0)
                    {
                        var top = s.Peek();
                        if (!top.MoveNext()) { s.Pop(); continue; }
                        if (top.Current is IEnumerator inner) { s.Push(inner); continue; }
                        break; // null or anything else: wait a frame
                    }
                }
                yield return null;
            }
        }

        int updates;

        [UnityTest, Timeout(600000)]
        public IEnumerator HundredReferencedAssetsLoadFromTheRealServerWithoutAnyEdit()
        {
            yield return Seed();
            Assert.IsTrue(meshObjects.All(id => id != 0), "every mesh object was created");
            Assert.IsTrue(imageObjects.All(id => id != 0), "every image object was created");

            // The normal client joins with no token, as any visitor does, with the server's normal limits, and edits
            // nothing from here on.
            yield return visitor.Join(server.Url, "Visitor");
            float joined = Time.realtimeSinceStartup;
            var all = visitor.Session.Objects.All.ToList();
            var meshNames = new HashSet<string>(all.Select(o => o.Mesh).Where(s => !string.IsNullOrEmpty(s)));
            var imageNames = new HashSet<string>(all.Select(o => o.Texture).Where(s => !string.IsNullOrEmpty(s)));
            Assert.AreEqual(Meshes, meshNames.Count, "the snapshot holds the intended mesh references");
            Assert.AreEqual(Images, imageNames.Count, "the snapshot holds the intended image references");
            Assert.AreEqual(100, meshNames.Count + imageNames.Count);

            Mesh Drawn(ulong id) => visitor.Session.Objects.GetGameObject(id).GetComponent<MeshFilter>().sharedMesh;
            bool AllLoaded()
            {
                for (int i = 0; i < Meshes; i++) if (MeshAssets.Get($"mesh-{i}") == null) return false;
                for (int i = 0; i < Images; i++) if (TextureAssets.Get($"image-{i}") == null) return false;
                return true;
            }
            yield return Wait.For(AllLoaded, LoadDeadlineSeconds, $"all 100 assets to load within {LoadDeadlineSeconds}s");
            Debug.Log($"[LiveAssetSessionTests] 100 assets loaded {Time.realtimeSinceStartup - joined:F1}s after the snapshot");
            // Bindings are applied on the frame after the load: give them one.
            yield return null;

            for (int i = 0; i < Meshes; i++)
            {
                var drawn = Drawn(meshObjects[i]);
                var expected = ExpectedVertices(i);
                Assert.AreSame(MeshAssets.Get($"mesh-{i}"), drawn,
                    $"mesh-{i} is the drawn mesh (drawn: {drawn.vertexCount} vertices; mesh-{i}'s model has {expected.Length})");
                Assert.AreEqual("GLB", drawn.name, $"mesh-{i} left its plain shape");
                // The drawn mesh is mesh-i's own model: its vertex count is unique to the name, and every vertex is
                // where that model puts it.
                var got = drawn.vertices;
                Assert.AreEqual(expected.Length, got.Length, $"mesh-{i} is drawn with its own model's vertex count");
                for (int v = 0; v < expected.Length; v++)
                    Assert.Less((expected[v] - got[v]).magnitude, 1e-4f, $"mesh-{i} vertex {v}: expected {expected[v]:F4}, drawn {got[v]:F4}");
            }
            for (int i = 0; i < Images; i++)
            {
                // The picture lives in the object's shared picture material, not in its property block (B1).
                var material = visitor.Session.Objects.GetGameObject(imageObjects[i]).GetComponent<Renderer>().sharedMaterial;
                Assert.AreEqual(1f, material.GetFloat("_UseTex"), $"image-{i} is drawn textured");
                var texture = material.GetTexture("_MainTex") as Texture2D;
                Assert.AreSame(TextureAssets.Get($"image-{i}"), texture, $"image-{i}");
                // And it is image-i's own picture: its left half is image-i's colour (JPEG within 0.05).
                Color want = PictureColour(i), got = texture.GetPixel(3, 8);
                Assert.Less(Mathf.Max(Mathf.Abs(want.r - got.r), Mathf.Abs(want.g - got.g), Mathf.Abs(want.b - got.b)), 0.05f,
                    $"image-{i} is drawn with its own picture: expected {want}, drawn {got}");
            }
            // The objects are stationary and unedited: the server sent no update, and the client sent none.
            Assert.AreEqual(Meshes + Images, visitor.Session.Objects.Count, "no object appeared or vanished");
            Assert.AreEqual(0, updates, "the server broadcast no object update: the client edited nothing");
        }
    }
}
