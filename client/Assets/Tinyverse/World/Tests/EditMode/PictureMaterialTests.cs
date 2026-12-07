using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// B1: a picture lives in a shared material, never in the per-object block, so objects without one batch.
    /// </summary>
    public class PictureMaterialTests
    {
        GameObject root;
        ObjectRegistry reg;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("PictureTestRoot");
            reg = new ObjectRegistry(root.transform);
        }

        [TearDown]
        public void TearDown()
        {
            reg.Clear();
            Object.DestroyImmediate(root);
            TextureAssets.Clear();
            MeshAssets.Clear();
            Assert.AreEqual(0, PrimMaterials.PictureMaterialCount, "no picture material outlives its objects");
        }

        static PrimData Prim(ulong id, string texture = null, string mesh = null, PrimMaterial material = PrimMaterial.Matte, Color? color = null) => new PrimData
        {
            Id = id, Shape = PrimShape.Box, Material = material, Position = Vector3.zero, Rotation = Quaternion.identity,
            Scale = Vector3.one, Color = color ?? new Color(0.2f, 0.4f, 0.6f, 1f), Solid = true, Texture = texture, Mesh = mesh,
        };

        static byte[] Png(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var bytes = t.EncodeToPNG();
            Object.DestroyImmediate(t);
            return bytes;
        }

        static Renderer R(ObjectRegistry r, ulong id) => r.GetGameObject(id).GetComponent<Renderer>();

        static MaterialPropertyBlock BlockOf(Renderer r)
        {
            var b = new MaterialPropertyBlock();
            r.GetPropertyBlock(b);
            return b;
        }

        [Test]
        public void PlainObjectsShareOneMaterialAndTheirBlocksHoldOnlyInstancedProperties()
        {
            for (ulong i = 1; i <= 5; i++) reg.Upsert(Prim(i, color: new Color(i / 5f, 0.5f, 0.1f, 1)));
            var first = R(reg, 1).sharedMaterial;
            for (ulong i = 1; i <= 5; i++)
            {
                Assert.AreSame(first, R(reg, i).sharedMaterial, "one shared material");
                var block = BlockOf(R(reg, i));
                Assert.IsFalse(block.isEmpty);
                Assert.AreEqual(0f, first.GetFloat(PrimMaterials.UseTexId), "the shared material is not textured");
                // Anything but _PrimColor and _Highlight in a block stops Unity batching the renderer. Probe the ones this code once wrote.
                Assert.IsFalse(block.HasProperty(PrimMaterials.UseTexId), "no _UseTex in the block");
                Assert.IsFalse(block.HasProperty(PrimMaterials.MainTexId), "no _MainTex in the block");
                Assert.IsTrue(block.HasProperty(PrimMaterials.ColorId));
                Assert.IsTrue(block.HasProperty(PrimMaterials.HighlightId));
            }
            Assert.AreEqual(0, PrimMaterials.PictureMaterialCount);
        }

        [Test]
        public void ObjectsWithAPictureDrawWithAMaterialThatHoldsItAndShareItPerPicture()
        {
            TextureAssets.Put("brick", Png(4, 4));
            TextureAssets.Put("wood", Png(8, 8));
            reg.Upsert(Prim(1, "brick"));
            reg.Upsert(Prim(2, "brick", color: Color.red));
            reg.Upsert(Prim(3, "wood"));
            reg.Upsert(Prim(4, "brick", material: PrimMaterial.Metal));
            reg.Upsert(Prim(5));

            var m1 = R(reg, 1).sharedMaterial;
            Assert.AreSame(TextureAssets.Get("brick"), m1.GetTexture(PrimMaterials.MainTexId));
            Assert.AreEqual(1f, m1.GetFloat(PrimMaterials.UseTexId), "texturing is on");
            Assert.AreSame(m1, R(reg, 2).sharedMaterial, "the same picture and kind share a material");
            Assert.AreNotSame(m1, R(reg, 3).sharedMaterial, "another picture, another material");
            Assert.AreSame(TextureAssets.Get("wood"), R(reg, 3).sharedMaterial.GetTexture(PrimMaterials.MainTexId));
            Assert.AreNotSame(m1, R(reg, 4).sharedMaterial, "another kind, another material");
            Assert.AreEqual(PrimMaterials.Get(PrimMaterial.Metal).GetFloat("_Metallic"), R(reg, 4).sharedMaterial.GetFloat("_Metallic"), "the kind's settings are kept");
            Assert.AreSame(PrimMaterials.Get(PrimMaterial.Matte), R(reg, 5).sharedMaterial, "an object without a picture keeps the plain material");
            Assert.AreEqual(3, PrimMaterials.PictureMaterialCount);

            foreach (ulong id in new ulong[] { 1, 2, 3, 4 })
            {
                var b = BlockOf(R(reg, id));
                Assert.IsFalse(b.HasProperty(PrimMaterials.UseTexId));
                Assert.IsFalse(b.HasProperty(PrimMaterials.MainTexId));
            }
            // The tint is still the object's own.
            Assert.AreEqual((Vector4)PrimMaterials.ToShaderColor(Color.red), BlockOf(R(reg, 2)).GetVector(PrimMaterials.ColorId));
        }

        [Test]
        public void ColourAndHighlightStillShowOnAPictureObject()
        {
            TextureAssets.Put("brick", Png(4, 4));
            reg.Upsert(Prim(1, "brick"));
            var material = R(reg, 1).sharedMaterial;
            reg.SetHighlighted(1, true);
            Assert.AreEqual(1f, BlockOf(R(reg, 1)).GetFloat(PrimMaterials.HighlightId));
            reg.Upsert(Prim(1, "brick", color: Color.green));
            var block = BlockOf(R(reg, 1));
            Assert.AreEqual((Vector4)PrimMaterials.ToShaderColor(Color.green), block.GetVector(PrimMaterials.ColorId));
            Assert.AreEqual(1f, block.GetFloat(PrimMaterials.HighlightId), "the colour change keeps the highlight");
            Assert.AreSame(material, R(reg, 1).sharedMaterial, "a colour change keeps the picture material");
        }

        [Test]
        public void ModelsDrawTheirOwnImageWithATwoSidedPictureMaterial()
        {
            var glb = TestGlb.Build(TestGlb.Triangle, uvs: new float[] { 0, 0, 1, 0, 0, 1 }, image: Png(8, 4));
            Assert.IsTrue(MeshAssets.Put("ting", glb));
            reg.Upsert(Prim(1, mesh: "ting"));
            reg.Upsert(Prim(2, mesh: "ting", color: Color.blue));
            var m = R(reg, 1).sharedMaterial;
            Assert.AreSame(MeshAssets.ImageOf("ting"), m.GetTexture(PrimMaterials.MainTexId));
            Assert.AreEqual(1f, m.GetFloat(PrimMaterials.UseTexId));
            Assert.AreEqual(0f, m.GetFloat("_Cull"), "two-sided, as a model is");
            Assert.AreSame(m, R(reg, 2).sharedMaterial);
            Assert.AreEqual(1, PrimMaterials.PictureMaterialCount);
        }

        [Test]
        public void ARelaidPictureReplacesTheOldOneOnEveryObjectUsingIt()
        {
            reg.Upsert(Prim(1, "brick"));
            reg.Upsert(Prim(2, "brick"));
            Assert.AreSame(PrimMaterials.Get(PrimMaterial.Matte), R(reg, 1).sharedMaterial, "not loaded yet: plain");

            TextureAssets.Put("brick", Png(4, 4));
            reg.RefreshTexture("brick");
            var first = R(reg, 1).sharedMaterial;
            var oldImage = TextureAssets.Get("brick");
            Assert.AreSame(oldImage, first.GetTexture(PrimMaterials.MainTexId));
            Assert.AreSame(first, R(reg, 2).sharedMaterial);

            TextureAssets.Put("brick", Png(16, 16)); // replaces and destroys the old texture
            reg.RefreshTexture("brick");
            var second = R(reg, 1).sharedMaterial;
            Assert.AreNotSame(first, second);
            Assert.AreSame(TextureAssets.Get("brick"), second.GetTexture(PrimMaterials.MainTexId));
            Assert.AreSame(second, R(reg, 2).sharedMaterial, "every object follows");
            Assert.IsTrue(first == null, "the old picture material was destroyed");
            Assert.AreEqual(1, PrimMaterials.PictureMaterialCount);
        }

        [Test]
        public void TheMaterialIsDestroyedWhenItsLastObjectGoesOrChangesPicture()
        {
            TextureAssets.Put("brick", Png(4, 4));
            TextureAssets.Put("wood", Png(4, 4));
            reg.Upsert(Prim(1, "brick"));
            reg.Upsert(Prim(2, "brick"));
            var m = R(reg, 1).sharedMaterial;

            reg.Remove(1);
            Assert.IsFalse(m == null, "still used by the other object");
            reg.Upsert(Prim(2, "wood"));
            Assert.IsTrue(m == null, "the last user changed picture");
            Assert.AreEqual(1, PrimMaterials.PictureMaterialCount);
            var w = R(reg, 2).sharedMaterial;
            reg.Upsert(Prim(2));
            Assert.IsTrue(w == null, "the last user dropped its picture");
            Assert.AreSame(PrimMaterials.Get(PrimMaterial.Matte), R(reg, 2).sharedMaterial);
            Assert.AreEqual(0, PrimMaterials.PictureMaterialCount);

            reg.Upsert(Prim(3, "brick"));
            var again = R(reg, 3).sharedMaterial;
            reg.Remove(3);
            Assert.IsTrue(again == null, "removing the last object releases it");
        }
    }
}
