using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Google.Protobuf;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A stationary scene of 100 distinct referenced assets on the actual Rust server (follow-up A5): the world is a
    /// fresh loopback world, seeded through the server's normal protocol paths (AssetPut and ObjectCreate sent by the
    /// world owner's connection at the server's normal rate limits, which are not raised), and then joined by the
    /// normal client session. Every image and mesh must leave its fallback, with no object ever edited by the client.
    /// The fake-transport tests in AssetFetchSessionTests keep the retry, failure and priority cases.
    /// </summary>
    public sealed class LiveAssetSessionTests
    {
        const int Meshes = 60, Images = 40;
        /// <summary>Every reference must be drawn within this long of the snapshot being complete.</summary>
        const float LoadDeadlineSeconds = 60f;

        ServerFixture server;
        SessionHarness visitor;
        Observer seeder;
        readonly List<ulong> meshObjects = new List<ulong>();
        readonly List<ulong> imageObjects = new List<ulong>();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // Skips (Assert.Ignore) when the server binary is not built.
            server = new ServerFixture("Hundred Assets", template: "empty");
            MeshAssets.Clear();
            TextureAssets.Clear();
            yield return server.Start();
            seeder = new Observer();
            visitor = new SessionHarness();
        }

        [TearDown]
        public void TearDown()
        {
            seeder?.Dispose();
            visitor?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        static byte[] Picture(int i)
        {
            var t = new Texture2D(16, 16, TextureFormat.RGB24, false);
            // Each image has its own colour, so the files differ.
            var c = new Color((i * 37 % 100) / 100f, (i * 59 % 100) / 100f, (i * 17 % 100) / 100f);
            for (int x = 0; x < 16; x++) for (int y = 0; y < 16; y++) t.SetPixel(x, y, x < 8 ? c : Color.white);
            t.Apply();
            byte[] bytes = i % 2 == 0 ? t.EncodeToPNG() : t.EncodeToJPG(95);
            UnityEngine.Object.Destroy(t);
            return bytes;
        }

        IEnumerator Request(P.ClientMessage message, P.ServerMessage.BodyOneofCase expected, string what)
        {
            var task = seeder.Conn.RequestAsync(message);
            yield return Wait.Task(task, 20f, what);
            Assert.AreEqual(expected, task.Result.BodyCase, what + ": " + task.Result);
            lastReply = task.Result;
        }

        P.ServerMessage lastReply;

        static Vector3 Place(int i) => new Vector3(i % 10 * 3f - 14f, 1f, i / 10 * 3f - 9f);

        IEnumerator Seed()
        {
            yield return seeder.Join(server.Url, "Seeder", server.OwnerToken);
            byte[] glb = MeshSessionTests.Glb();
            var names = new List<(string name, byte[] data)>();
            for (int i = 0; i < Meshes; i++) names.Add(($"mesh-{i}", glb));
            for (int i = 0; i < Images; i++) names.Add(($"image-{i}", Picture(i)));

            // AssetPut is limited to one a second after five; the limit is the server's own and is kept.
            float lastSent = -10f;
            for (int n = 0; n < names.Count; n++)
            {
                if (n >= 4) yield return Wait.For(() => Time.realtimeSinceStartup - lastSent >= 1.1f, 5f, "the upload pace");
                lastSent = Time.realtimeSinceStartup;
                yield return Request(new P.ClientMessage { AssetPut = new P.AssetPut { Name = names[n].name, Data = ByteString.CopyFrom(names[n].data) } },
                    P.ServerMessage.BodyOneofCase.Ack, "upload of " + names[n].name);
            }

            // Object creation allows 20 a second; stay under it.
            for (int i = 0; i < Meshes + Images; i++)
            {
                var spec = new P.ObjectSpec
                {
                    Name = i < Meshes ? "model" : "picture", Shape = P.Shape.Box, Position = ProtoConvert.ToProto(Place(i)),
                    Scale = new P.Vec3 { X = 1, Y = 1, Z = 1 }, Color = new P.Color { R = 1, G = 1, B = 1, A = 1 },
                    Material = P.Material.Matte, Solid = false,
                };
                if (i < Meshes) spec.Mesh = $"mesh-{i}"; else spec.Texture = $"image-{i - Meshes}";
                float sent = Time.realtimeSinceStartup;
                yield return Request(new P.ClientMessage { ObjectCreate = new P.ObjectCreate { Spec = spec } },
                    P.ServerMessage.BodyOneofCase.ObjectCreated, "create " + i);
                (i < Meshes ? meshObjects : imageObjects).Add(lastReply.ObjectCreated.Object.Id);
                yield return Wait.For(() => Time.realtimeSinceStartup - sent >= 0.07f, 1f, "the create pace");
            }
            seeder.Dispose();
            // A fresh owner connection stays on to count any ObjectUpdated the server broadcasts while the visitor runs.
            seeder = new Observer();
            yield return seeder.Join(server.Url, "Watcher", server.OwnerToken);
            seeder.Conn.ObjectUpdated += (m, _) => updates++;
        }

        int updates;

        [UnityTest, Timeout(600000)]
        public IEnumerator HundredReferencedAssetsLoadFromTheRealServerWithoutAnyEdit()
        {
            yield return Seed();
            Assert.AreEqual(Meshes, meshObjects.Count);
            Assert.AreEqual(Images, imageObjects.Count);

            // The normal client joins with no token, as any visitor does, and edits nothing from here on.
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
                Assert.AreSame(MeshAssets.Get($"mesh-{i}"), Drawn(meshObjects[i]), $"mesh-{i} is the drawn mesh");
                Assert.AreEqual("GLB", Drawn(meshObjects[i]).name, $"mesh-{i} left its plain shape");
            }
            for (int i = 0; i < Images; i++)
            {
                // The picture lives in the object's shared picture material, not in its property block (B1).
                var drawn = visitor.Session.Objects.GetGameObject(imageObjects[i]).GetComponent<Renderer>().sharedMaterial;
                Assert.AreEqual(1f, drawn.GetFloat("_UseTex"), $"image-{i} is drawn textured");
                Assert.AreSame(TextureAssets.Get($"image-{i}"), drawn.GetTexture("_MainTex"), $"image-{i}");
            }
            // The objects are stationary and unedited: the server sent no update, and the client sent none.
            Assert.AreEqual(Meshes + Images, visitor.Session.Objects.Count, "no object appeared or vanished");
            Assert.AreEqual(0, updates, "the server broadcast no object update: the client edited nothing");
        }
    }
}
