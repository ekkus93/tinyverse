using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Google.Protobuf;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Mesh assets (SPEC 22) in a session on a fake server: an object that names a mesh makes the session ask for it
    /// once, shows the model when it arrives, and keeps its plain shape, with a warning, when it cannot be had.
    /// </summary>
    public sealed class MeshSessionTests
    {
        const ulong Statue = 40, Copy = 41;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            TextureAssets.Clear();
            h = new FakeSessionHarness();
            h.Server.Objects.Add(WithMesh(FakeServer.Object(Statue, "statue", new Vector3(2, 0, 3)), "pieta"));
            h.Server.Objects.Add(WithMesh(FakeServer.Object(Copy, "copy", new Vector3(-2, 0, 3)), "pieta"));
            yield return h.Join();
            yield return FakeSessionHarness.Frames(2);
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        internal static byte[] Png(int w, int hgt)
        {
            var t = new Texture2D(w, hgt, TextureFormat.RGBA32, false);
            var bytes = t.EncodeToPNG();
            Object.Destroy(t);
            return bytes;
        }

        static P.ObjectInfo WithMesh(P.ObjectInfo o, string mesh)
        {
            o.Spec.Mesh = mesh;
            return o;
        }

        Mesh Drawn(ulong id) => h.Session.Objects.GetGameObject(id).GetComponent<MeshFilter>().sharedMesh;

        /// <summary>The asset requests sent so far for <paramref name="name"/>.</summary>
        int Requests(string name) => h.Server.Of(Kind.AssetGet).Count(m => m.AssetGet.Name == name);

        IEnumerator FirstRequest(string name, System.Action<P.ClientMessage> got)
        {
            yield return Wait.For(() => Requests(name) >= 1, 5f, $"a request for {name}");
            got(h.Server.Of(Kind.AssetGet).First(m => m.AssetGet.Name == name));
        }

        /// <summary>A GLB file with one triangle, the smallest model the loader accepts.</summary>
        internal static byte[] Glb()
        {
            var bin = new MemoryStream();
            var w = new BinaryWriter(bin);
            foreach (var f in new float[] { 0, 0, 0, 2, 0, 0, 0, 4, 0 }) w.Write(f);
            w.Flush();
            byte[] buffer = bin.ToArray();
            string json = "{\"asset\":{\"version\":\"2.0\"},"
                + $"\"buffers\":[{{\"byteLength\":{buffer.Length}}}],"
                + $"\"bufferViews\":[{{\"buffer\":0,\"byteOffset\":0,\"byteLength\":{buffer.Length}}}],"
                + "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"}],"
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

        void Reply(P.ClientMessage request, byte[] data) =>
            h.Server.Send(new P.ServerMessage
            {
                ReplyTo = request.Seq,
                AssetData = new P.AssetData { Name = request.AssetGet.Name, Data = ByteString.CopyFrom(data) },
            });

        [UnityTest]
        public IEnumerator AMeshIsFetchedOnce_AndEveryObjectThatNamesItShowsItWhenItArrives()
        {
            P.ClientMessage request = null;
            yield return FirstRequest("pieta", m => request = m);
            Assert.AreEqual(1, Requests("pieta"), "two objects, one request");
            var box = Drawn(Statue);
            Assert.IsNotNull(box, "the plain shape stands in while the mesh is on its way");
            Assert.AreNotEqual("GLB", box.name);

            Reply(request, Glb());
            yield return Wait.For(() => MeshAssets.Get("pieta") != null, 5f, "the mesh to load");
            yield return FakeSessionHarness.Frames(1);
            var mesh = MeshAssets.Get("pieta");
            Assert.AreSame(mesh, Drawn(Statue), "the statue is drawn with the model");
            Assert.AreSame(mesh, Drawn(Copy), "and so is the other object that names it");
            Assert.AreEqual(1, Requests("pieta"), "not asked for again");
        }

        [UnityTest]
        public IEnumerator AMeshThatCannotBeRead_LeavesThePlainShape_WithoutRetryingThisGeneration()
        {
            P.ClientMessage request = null;
            yield return FirstRequest("pieta", m => request = m);
            var box = Drawn(Statue);
            LogAssert.Expect(LogType.Warning, new Regex(@"mesh pieta could not be read"));
            Reply(request, new byte[] { 1, 2, 3 });
            yield return FakeSessionHarness.Frames(30);
            Assert.IsNull(MeshAssets.Get("pieta"));
            Assert.AreSame(box, Drawn(Statue), "still the plain shape");

            // Another reference keeps fallback; the invalid asset is terminal until a new Welcome.
            var later = WithMesh(FakeServer.Object(42, "later", new Vector3(0, 0, 5)), "pieta");
            h.Server.Send(new P.ServerMessage { ObjectCreated = new P.ObjectCreated { Object = later, ByAvatarId = 9 } });
            yield return FakeSessionHarness.Frames(30);
            Assert.AreEqual(1, Requests("pieta"), "no repeated parsing or request loop");
        }

        [UnityTest]
        public IEnumerator AMeshTheServerRefuses_LeavesThePlainShape_WithAWarning()
        {
            P.ClientMessage request = null;
            yield return FirstRequest("pieta", m => request = m);
            var box = Drawn(Statue);
            LogAssert.Expect(LogType.Warning, new Regex(@"mesh pieta not fetched"));
            h.Server.Send(new P.ServerMessage
            {
                ReplyTo = request.Seq,
                Error = new P.Error { Code = P.ErrorCode.NotFound, Message = "no asset pieta" },
            });
            yield return FakeSessionHarness.Frames(30);
            Assert.IsNull(MeshAssets.Get("pieta"));
            Assert.AreSame(box, Drawn(Statue), "still the plain shape");
            Assert.IsFalse(MeshAssets.NeedsRequest("pieta"), "a missing asset is terminal until the next Welcome");
        }

        [UnityTest]
        public IEnumerator LeavingTheWorldForgetsItsMeshesAndImages()
        {
            // Another world may use the same names for other assets: nothing of this one is kept.
            P.ClientMessage request = null;
            yield return FirstRequest("pieta", m => request = m);
            Reply(request, Glb());
            var painted = FakeServer.Object(43, "painting", new Vector3(0, 1, 6));
            painted.Spec.Texture = "starry";
            h.Server.Send(new P.ServerMessage { ObjectCreated = new P.ObjectCreated { Object = painted, ByAvatarId = 9 } });
            yield return FirstRequest("starry", m => request = m);
            Reply(request, Png(4, 4));
            yield return Wait.For(() => MeshAssets.Get("pieta") != null && TextureAssets.Get("starry") != null, 5f, "both assets");

            h.Session.Dispose();
            Assert.IsNull(MeshAssets.Get("pieta"), "the mesh is forgotten");
            Assert.IsNull(TextureAssets.Get("starry"), "the image is forgotten");
            Assert.IsTrue(MeshAssets.NeedsRequest("pieta"), "the next world is asked for its own");
            Assert.IsTrue(TextureAssets.NeedsRequest("starry"));
        }
        [UnityTest]
        public IEnumerator ACyclicLegacyModelKeepsFallbackAndLaterEventsStillArrive()
        {
            P.ClientMessage request = null;
            yield return FirstRequest("pieta", m => request = m);
            var box = Drawn(Statue);
            string file = Path.GetFullPath(Path.Combine(Application.dataPath,
                "../../server/crates/tv-server/tests/fixtures/repairs/cyclic-node.glb"));
            LogAssert.Expect(LogType.Warning, new Regex(@"mesh pieta could not be read"));
            Reply(request, File.ReadAllBytes(file));
            yield return FakeSessionHarness.Frames(10);
            Assert.IsNull(MeshAssets.Get("pieta"));
            Assert.AreSame(box, Drawn(Statue));
            var later = FakeServer.Object(4242, "event after bad model", new Vector3(0, 0, 5));
            h.Server.Send(new P.ServerMessage { ObjectCreated = new P.ObjectCreated { Object = later, ByAvatarId = 9 } });
            yield return Wait.For(() => h.Session.Objects.GetGameObject(4242) != null, 5f,
                "a later world event to be processed");
            Assert.AreEqual(1, Requests("pieta"), "one diagnostic, no retry loop");
        }

        [UnityTest]
        public IEnumerator ARateLimitedMeshRecoversWithoutAnotherObjectEdit()
        {
            P.ClientMessage request = null;
            yield return FirstRequest("pieta", m => request = m);
            h.Server.Send(new P.ServerMessage { ReplyTo = request.Seq,
                Error = new P.Error { Code = P.ErrorCode.RateLimited, Message = "try again" } });
            yield return Wait.For(() => Requests("pieta") == 2, 5f, "the paced retry");
            Reply(h.Server.Of(Kind.AssetGet).Last(m => m.AssetGet.Name == "pieta"), Glb());
            yield return Wait.For(() => MeshAssets.Get("pieta") != null, 5f, "the retried mesh");
            Assert.AreSame(MeshAssets.Get("pieta"), Drawn(Statue));
            Assert.AreSame(MeshAssets.Get("pieta"), Drawn(Copy));
            Assert.AreEqual(2, Requests("pieta"));
        }

        [UnityTest]
        public IEnumerator ANewWelcomeReloadsSharedNamesAndIgnoresThePreviousReply()
        {
            P.ClientMessage oldRequest = null;
            yield return FirstRequest("pieta", m => oldRequest = m);
            Reply(oldRequest, Glb());
            yield return Wait.For(() => MeshAssets.Get("pieta") != null, 5f, "the first world's model");
            var oldMesh = MeshAssets.Get("pieta");
            float oldVertex = oldMesh.vertices[2].x;
            Assert.IsTrue(TextureAssets.Put("picture", Png(4, 4)));
            var oldImage = TextureAssets.Get("picture");
            h.Server.Welcome = () => { var w = FakeServer.DefaultWelcome(); w.World.Name = "Next world"; return w; };
            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.WelcomeCount == 2 && Requests("pieta") == 2, 10f, "the new generation");
            yield return FakeSessionHarness.Frames(2);
            Assert.IsNull(MeshAssets.Get("pieta"));
            Assert.IsNull(TextureAssets.Get("picture"));
            Assert.IsTrue(oldMesh == null && oldImage == null, "previous native resources were released");
            Reply(oldRequest, Glb());
            yield return FakeSessionHarness.Frames(5);
            Assert.IsNull(MeshAssets.Get("pieta"), "the old seq cannot refill the new world's cache");
            var fresh = Glb();
            System.BitConverter.GetBytes(1f).CopyTo(fresh, fresh.Length - 12);
            Reply(h.Server.Of(Kind.AssetGet).Last(m => m.AssetGet.Name == "pieta"), fresh);
            yield return Wait.For(() => MeshAssets.Get("pieta") != null, 5f, "the new world's model");
            // Per-axis unit fitting preserves this interior vertex change, unlike changing the outer bounds.
            float vertex = MeshAssets.Get("pieta").vertices[2].x;
            Assert.That(vertex, Is.Not.EqualTo(oldVertex));
            Assert.That(vertex, Is.EqualTo(0f).Within(0.001f));
        }

    }
}
