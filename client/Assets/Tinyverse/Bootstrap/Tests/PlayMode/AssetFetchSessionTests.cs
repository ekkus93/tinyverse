using System.Collections;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A stationary scene of 100 distinct referenced assets (SPEC repairs 5): every valid mesh and image leaves its
    /// fallback without any object being edited, a refused request is retried, and a name the server does not have
    /// stays on its fallback while everything else loads.
    /// </summary>
    public sealed class AssetFetchSessionTests
    {
        const int Meshes = 60, Images = 40;
        const ulong FirstObject = 100, Gone = 200, Flaky = 201;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            TextureAssets.Clear();
            h = new FakeSessionHarness();
            for (int i = 0; i < Meshes; i++)
                h.Server.Objects.Add(WithMesh(FakeServer.Object(FirstObject + (ulong)i, "model", Place(i)), $"mesh-{i}"));
            for (int i = 0; i < Images; i++)
            {
                var o = FakeServer.Object(FirstObject + (ulong)(Meshes + i), "picture", Place(Meshes + i));
                o.Spec.Texture = $"image-{i}";
                h.Server.Objects.Add(o);
            }
            h.Server.Objects.Add(WithMesh(FakeServer.Object(Gone, "missing", Place(200)), "gone"));
            h.Server.Objects.Add(WithMesh(FakeServer.Object(Flaky, "flaky", Place(201)), "flaky"));
            yield return h.Join();
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        static Vector3 Place(int i) => new Vector3(i % 10 * 3f - 14f, 0f, i / 10 * 3f - 9f);

        static P.ObjectInfo WithMesh(P.ObjectInfo o, string mesh)
        {
            o.Spec.Mesh = mesh;
            return o;
        }

        readonly System.Collections.Generic.HashSet<uint> answered = new System.Collections.Generic.HashSet<uint>();
        bool flakyRefused;

        /// <summary>Answers every asset request not yet answered: real bytes, except one refusal and one missing name.</summary>
        void AnswerPending()
        {
            foreach (var request in h.Server.Of(Kind.AssetGet).ToList())
            {
                if (!answered.Add(request.Seq)) continue;
                string name = request.AssetGet.Name;
                if (name == "gone")
                {
                    h.Server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                        Error = new P.Error { Code = P.ErrorCode.NotFound, Message = "no such asset" } });
                }
                else if (name == "flaky" && !flakyRefused)
                {
                    flakyRefused = true;
                    h.Server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                        Error = new P.Error { Code = P.ErrorCode.RateLimited, Message = "slow down" } });
                }
                else
                {
                    byte[] data = name.StartsWith("image-", System.StringComparison.Ordinal)
                        ? MeshSessionTests.Png(4, 4) : MeshSessionTests.Glb();
                    h.Server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                        AssetData = new P.AssetData { Name = name, Data = Google.Protobuf.ByteString.CopyFrom(data) } });
                }
            }
        }

        Mesh Drawn(ulong id) => h.Session.Objects.GetGameObject(id).GetComponent<MeshFilter>().sharedMesh;

        int Requests(string name) => h.Server.Of(Kind.AssetGet).Count(m => m.AssetGet.Name == name);

        [UnityTest]
        public IEnumerator AStationarySceneOfHundredAssetsLoadsWithoutAnyEdit()
        {
            yield return Wait.For(() =>
            {
                AnswerPending();
                for (int i = 0; i < Meshes; i++) if (MeshAssets.Get($"mesh-{i}") == null) return false;
                for (int i = 0; i < Images; i++) if (TextureAssets.Get($"image-{i}") == null) return false;
                return MeshAssets.Get("flaky") != null;
            }, 30f, "every valid asset to load");

            // Every valid object is drawn with its own model, and nothing was sent to change an object.
            for (int i = 0; i < Meshes; i++)
                Assert.AreSame(MeshAssets.Get($"mesh-{i}"), Drawn(FirstObject + (ulong)i), $"mesh-{i}");
            // Every image object is drawn with its own texture, not only cached.
            for (int i = 0; i < Images; i++)
            {
                // The picture lives in the object's shared picture material, not in its property block (B1).
                var drawn = h.Session.Objects.GetGameObject(FirstObject + (ulong)(Meshes + i)).GetComponent<Renderer>().sharedMaterial;
                Assert.AreEqual(1f, drawn.GetFloat("_UseTex"), $"image-{i} is drawn textured");
                Assert.AreSame(TextureAssets.Get($"image-{i}"), drawn.GetTexture("_MainTex"), $"image-{i}");
            }
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectUpdate).Count, "no object was edited");
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectCreate).Count, "no object was created");

            // Each name was asked for once, except the refused one, which was asked for again.
            for (int i = 0; i < Meshes; i++) Assert.AreEqual(1, Requests($"mesh-{i}"), $"mesh-{i} asked once");
            for (int i = 0; i < Images; i++) Assert.AreEqual(1, Requests($"image-{i}"), $"image-{i} asked once");
            Assert.AreEqual(2, Requests("flaky"), "the refused request was retried once");
            Assert.AreEqual(1, Requests("gone"));

            // The missing name is terminal for this generation: its object keeps the fallback, and nothing asks again.
            Assert.IsFalse(MeshAssets.NeedsRequest("gone"));
            Assert.IsNotNull(Drawn(Gone), "the missing model's object keeps its plain shape");
            Assert.AreNotEqual("GLB", Drawn(Gone).name);

            // Frames go on without another request for anything.
            int asked = h.Server.Of(Kind.AssetGet).Count;
            yield return FakeSessionHarness.Frames(30);
            Assert.AreEqual(asked, h.Server.Of(Kind.AssetGet).Count, "no repeated requests while frames run");
        }
    }
}
