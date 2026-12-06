using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>The cache of mesh assets (SPEC 22): what is asked for, loaded, kept and forgotten.</summary>
    public class MeshAssetsTests
    {
        [SetUp]
        [TearDown]
        public void Forget() => MeshAssets.Clear();

        static byte[] Glb(byte[] image = null) =>
            TestGlb.Build(TestGlb.Triangle, uvs: image == null ? null : new float[] { 0, 0, 1, 0, 0, 1 }, image: image);

        static byte[] Png(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var bytes = t.EncodeToPNG();
            Object.DestroyImmediate(t);
            return bytes;
        }

        [Test]
        public void AMeshIsAskedForOnce_AndAgainAfterAFailedFetch()
        {
            Assert.IsTrue(MeshAssets.NeedsRequest("statue"));
            Assert.IsFalse(MeshAssets.NeedsRequest("statue"), "already asked for");
            Assert.IsFalse(MeshAssets.NeedsRequest(""), "no name, nothing to ask for");
            Assert.IsFalse(MeshAssets.NeedsRequest(null));
            MeshAssets.Failed("statue");
            Assert.IsTrue(MeshAssets.NeedsRequest("statue"), "a failed fetch may be tried again");
        }

        [Test]
        public void ALoadedMeshIsKeptByName_AndLoadedSaysSo()
        {
            string got = null;
            System.Action<string> handler = n => got = n;
            MeshAssets.Loaded += handler;
            try
            {
                Assert.IsTrue(MeshAssets.NeedsRequest("statue"));
                Assert.IsTrue(MeshAssets.Put("statue", Glb()));
            }
            finally
            {
                MeshAssets.Loaded -= handler;
            }
            Assert.AreEqual("statue", got);
            var mesh = MeshAssets.Get("statue");
            Assert.IsNotNull(mesh);
            Assert.AreEqual(3, mesh.vertexCount);
            Assert.IsNull(MeshAssets.Get("vase"), "a mesh that was not loaded");
            Assert.IsNull(MeshAssets.Get(""));
            Assert.IsNull(MeshAssets.ImageOf("statue"), "this model has no image of its own");
            Assert.IsFalse(MeshAssets.NeedsRequest("statue"), "loaded, so not asked for again");
        }

        [Test]
        public void BytesThatAreNotAGlbAreRefused_AndMayBeAskedForAgain()
        {
            bool raised = false;
            System.Action<string> handler = _ => raised = true;
            MeshAssets.Loaded += handler;
            try
            {
                Assert.IsTrue(MeshAssets.NeedsRequest("bad"));
                Assert.IsFalse(MeshAssets.Put("bad", new byte[] { 1, 2, 3 }));
            }
            finally
            {
                MeshAssets.Loaded -= handler;
            }
            Assert.IsFalse(raised, "nothing loaded, nothing to redraw");
            Assert.IsNull(MeshAssets.Get("bad"));
            Assert.IsTrue(MeshAssets.NeedsRequest("bad"), "may be tried again");
        }

        [Test]
        public void TheModelsOwnImageBecomesATexture()
        {
            Assert.IsTrue(MeshAssets.Put("ting", Glb(Png(8, 4))));
            var image = MeshAssets.ImageOf("ting");
            Assert.IsNotNull(image);
            Assert.AreEqual(8, image.width);
            Assert.AreEqual(4, image.height);
            Assert.IsNull(MeshAssets.ImageOf("owl"), "no such mesh");
        }

        [Test]
        public void AnImageThatCannotBeDecodedLeavesTheMeshWithoutOne()
        {
            // A header that measures 2 x 2 but holds no pixels: the server and the loader admit it, the decoder cannot read it.
            var header = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 2, 0, 0, 0, 2 };
            Assert.IsTrue(MeshAssets.Put("owl", Glb(header)), "the mesh itself is fine");
            Assert.IsNotNull(MeshAssets.Get("owl"));
            Assert.IsNull(MeshAssets.ImageOf("owl"));
        }

        [Test]
        public void ClearForgetsEverything()
        {
            MeshAssets.Put("ting", Glb(Png(2, 2)));
            MeshAssets.NeedsRequest("vase");
            MeshAssets.Clear();
            Assert.IsNull(MeshAssets.Get("ting"));
            Assert.IsNull(MeshAssets.ImageOf("ting"));
            Assert.IsTrue(MeshAssets.NeedsRequest("vase"), "the request was forgotten too");
        }
        [Test]
        public void ReplacingAMeshReleasesItsOldMeshAndImage()
        {
            Assert.IsTrue(MeshAssets.Put("statue", Glb(Png(2, 2))));
            var oldMesh = MeshAssets.Get("statue");
            var oldImage = MeshAssets.ImageOf("statue");
            Assert.IsTrue(MeshAssets.Put("statue", Glb()));
            Assert.IsTrue(oldMesh == null, "old native mesh released");
            Assert.IsTrue(oldImage == null, "old native image released");
            Assert.IsNotNull(MeshAssets.Get("statue"));
            Assert.IsNull(MeshAssets.ImageOf("statue"));
            var mesh = MeshAssets.Get("statue");
            Assert.IsFalse(MeshAssets.Put("statue", new byte[] { 1, 2, 3 }));
            Assert.AreSame(mesh, MeshAssets.Get("statue"), "failed replacement keeps the working mesh");
        }

        [Test]
        public void APermanentMeshFailureLastsUntilTheNextGeneration()
        {
            MeshAssets.FailedPermanently("bad");
            Assert.IsFalse(MeshAssets.NeedsRequest("bad"));
            MeshAssets.Clear();
            Assert.IsTrue(MeshAssets.NeedsRequest("bad"));
        }


        [Test]
        public void AnyExceptionWhileMakingTheImageReleasesWhatWasBuilt()
        {
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            MeshAssets.TestFault = () => throw new System.InvalidOperationException("late failure");
            try
            {
                Assert.IsTrue(MeshAssets.NeedsRequest("statue"));
                Assert.IsFalse(MeshAssets.Put("statue", Glb(), out string reason));
                StringAssert.Contains("late failure", reason);
            }
            finally { MeshAssets.TestFault = null; }
            Assert.AreEqual(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Length, "the loaded mesh was destroyed");
            Assert.IsNull(MeshAssets.Get("statue"));
            Assert.IsTrue(MeshAssets.NeedsRequest("statue"), "a later fetch may try again");
        }
    }
}
