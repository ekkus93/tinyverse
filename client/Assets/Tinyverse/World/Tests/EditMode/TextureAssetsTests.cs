using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    public class TextureAssetsTests
    {
        [TearDown]
        public void Forget() => TextureAssets.Clear();

        static byte[] Png(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var bytes = t.EncodeToPNG();
            Object.DestroyImmediate(t);
            return bytes;
        }

        [Test]
        public void APngAssetLoadsAndIsKeptByName()
        {
            Assert.IsTrue(TextureAssets.Put("brick", Png(16, 8)));
            var t = TextureAssets.Get("brick");
            Assert.IsNotNull(t);
            Assert.AreEqual(16, t.width);
            Assert.AreEqual(8, t.height);
            Assert.IsNull(TextureAssets.Get("wood"), "an asset that was not loaded has no image");
        }

        [Test]
        public void AnAssetIsRequestedOnce()
        {
            Assert.IsTrue(TextureAssets.NeedsRequest("stone"));
            Assert.IsFalse(TextureAssets.NeedsRequest("stone"), "already asked for");
            Assert.IsFalse(TextureAssets.NeedsRequest(""), "no name, nothing to ask for");
            TextureAssets.Put("stone", Png(4, 4));
            Assert.IsFalse(TextureAssets.NeedsRequest("stone"), "loaded");
        }

        [Test]
        public void BytesThatAreNotAnImageAreRefusedAndMayBeAskedForAgain()
        {
            Assert.IsTrue(TextureAssets.NeedsRequest("bad"));
            Assert.IsFalse(TextureAssets.Put("bad", new byte[] { 1, 2, 3 }));
            Assert.IsNull(TextureAssets.Get("bad"));
            Assert.IsTrue(TextureAssets.NeedsRequest("bad"), "a failed fetch may be tried again");
        }

        [Test]
        public void LoadedRaisesTheNameOfTheAsset()
        {
            string got = null;
            System.Action<string> handler = n => got = n;
            TextureAssets.Loaded += handler;
            TextureAssets.Put("door", Png(2, 2));
            TextureAssets.Loaded -= handler;
            Assert.AreEqual("door", got);
        }
        [Test]
        public void ReplacingAnImageReleasesThePreviousTextureAndRefusalsKeepTheNewOne()
        {
            Assert.IsTrue(TextureAssets.Put("picture", Png(4, 4)));
            var previous = TextureAssets.Get("picture");
            Assert.IsTrue(TextureAssets.Put("picture", Png(8, 8)));
            var current = TextureAssets.Get("picture");
            Assert.IsTrue(previous == null, "the replaced native texture was destroyed");
            Assert.AreEqual(8, current.width);
            Assert.IsFalse(TextureAssets.Put("picture", new byte[] { 1, 2, 3 }));
            Assert.AreSame(current, TextureAssets.Get("picture"));
        }

        [Test]
        public void APermanentImageFailureLastsUntilTheNextGeneration()
        {
            TextureAssets.FailedPermanently("bad");
            Assert.IsFalse(TextureAssets.NeedsRequest("bad"));
            TextureAssets.Clear();
            Assert.IsTrue(TextureAssets.NeedsRequest("bad"));
        }


        [Test]
        public void ABigPictureIsRefusedBeforeItIsDecoded()
        {
            // SPEC review fixes 2.1: the same 1024 px limit as the server and as images inside models.
            Assert.IsFalse(TextureAssets.Put("huge", Png(2048, 16)), "wider than 1024");
            Assert.IsNull(TextureAssets.Get("huge"));
            Assert.IsFalse(TextureAssets.Put("tall", Png(16, 1025)));
            Assert.IsTrue(TextureAssets.Put("edge", Png(1024, 8)), "exactly 1024 is allowed");
        }

        [Test]
        public void AJpegWithAShortFrameHeaderIsRefused()
        {
            var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 6, 8, 0, 1, 0, 0xFF, 0xC0, 0, 11, 8, 0, 16, 0, 16, 1, 1, 0x11, 0 };
            Assert.IsFalse(TextureAssets.Put("short", jpeg));
        }
    }
}
