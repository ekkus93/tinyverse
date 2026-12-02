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
    }
}
