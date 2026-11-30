using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>The generated (modern) avatar assets keep to the budgets for integrated graphics.</summary>
    public class ModernAvatarAssetTests
    {
        private const string Root = "Assets/Tinyverse/Avatar/Resources/Tinyverse/Avatar/Modern";

        private static int Triangles(Mesh m)
        {
            long n = 0;
            for (int s = 0; s < m.subMeshCount; s++) n += m.GetIndexCount(s);
            return (int)(n / 3);
        }

        private static GameObject Model(string name)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{Root}/Models/{name}.fbx");
            Assert.That(go, Is.Not.Null, name);
            return go;
        }

        [Test]
        public void EveryPresetHasItsModelsAndMaterials()
        {
            foreach (var p in HumanCatalog.ModernPresets)
            {
                Assert.That(Resources.Load<GameObject>(HumanCatalog.ModernModelsFolder + p.SkeletonModel), Is.Not.Null, p.Id);
                foreach (var mat in new[] { p.SkinMaterial, p.TopMaterial, p.BottomMaterial })
                    Assert.That(Resources.Load<Material>(HumanCatalog.ModernMaterialsFolder + mat), Is.Not.Null, mat);
                foreach (var h in HumanCatalog.HairStyles)
                {
                    string model = HumanCatalog.ModernHairModel(p, h);
                    Assert.That(Resources.Load<GameObject>(HumanCatalog.ModernModelsFolder + model), Is.Not.Null, model);
                    Assert.That(Resources.Load<Material>(HumanCatalog.ModernMaterialsFolder + model), Is.Not.Null, model + " material");
                }
            }
        }

        [Test]
        public void EveryOutfitHasItsBodyModelAndMaterialsAndKeepsToTheBudget()
        {
            foreach (var p in HumanCatalog.ModernPresets)
            {
                Assert.That(HumanCatalog.OutfitsFor(p).Count, Is.GreaterThanOrEqualTo(3), p.Id + ": the default and at least two more");
                Assert.That(HumanCatalog.OutfitsFor(p)[0].IsDefault, Is.True);
                foreach (var o in HumanCatalog.OutfitsFor(p))
                {
                    var model = Model(o.BodyModel(p));
                    foreach (var mat in new[] { o.TopMaterial(p), o.BottomMaterial(p), o.ShirtMaterial(p) }.Where(m => m != null))
                        Assert.That(Resources.Load<Material>(HumanCatalog.ModernMaterialsFolder + mat), Is.Not.Null, mat);
                    var meshes = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    Assert.That(meshes.Select(m => m.name).OrderBy(n => n), Is.EqualTo(o.HasShirt ? new[] { "Body", "Bottom", "Shirt", "Top" } : new[] { "Body", "Bottom", "Top" }), $"{p.Id} {o.Id}");
                    Assert.That(meshes.All(m => m.sharedMesh.subMeshCount == 1), Is.True, "one material per mesh");
                    int tris = meshes.Sum(m => Triangles(m.sharedMesh));
                    foreach (var h in HumanCatalog.HairStyles)
                    {
                        var hair = Model(HumanCatalog.ModernHairModel(p, h)).GetComponentInChildren<SkinnedMeshRenderer>(true);
                        Assert.That(tris + Triangles(hair.sharedMesh), Is.LessThanOrEqualTo(15000), $"{p.Id} {o.Id} {h.Id}");
                    }
                    var avatar = AssetDatabase.LoadAllAssetsAtPath($"{Root}/Models/{o.BodyModel(p)}.fbx").OfType<UnityEngine.Avatar>().Single();
                    Assert.That(avatar.isHuman && avatar.isValid, Is.True, $"{p.Id} {o.Id}: a humanoid, so the clips retarget");
                }
            }
        }

        /// <summary>
        /// The women's shorts and skirt outfits wear low shoes with bare ankles: nothing of the Bottom mesh (shoes,
        /// shorts, skirt) lies between the top of the shoe and the hem, where the sock shaft of the default boots showed.
        /// </summary>
        [Test]
        public void ShortsAndSkirtOutfitsHaveNoBootShaft()
        {
            foreach (var preset in new[] { HumanCatalog.Feminine, HumanCatalog.FeminineSlim })
                foreach (var outfit in new[] { "shorts", "formal" })
                {
                    var go = Model($"Body_{preset}__{outfit}");
                    var renderer = go.GetComponentsInChildren<SkinnedMeshRenderer>(true).First(r => r.name == "Bottom");
                    float scale = renderer.transform.lossyScale.y;
                    float shoeTop = 0f, hem = float.MaxValue;
                    foreach (var v in renderer.sharedMesh.vertices)
                    {
                        float y = v.y * scale;
                        if (y < 0.3f) shoeTop = Mathf.Max(shoeTop, y);
                        else hem = Mathf.Min(hem, y);
                    }
                    Assert.That(shoeTop, Is.LessThan(0.12f), $"{preset} {outfit}: the shoe reaches {shoeTop:0.000} m");
                    Assert.That(hem, Is.GreaterThan(0.3f), $"{preset} {outfit}: the hem is at {hem:0.000} m");
                }
        }

        /// <summary>An outfit with a shirt has a Shirt mesh and a material of its own whose colour is white (never tinted); the others have neither.</summary>
        [Test]
        public void OutfitsWithAShirtHaveAShirtMeshAndAFixedMaterial()
        {
            int withShirt = 0;
            foreach (var preset in HumanCatalog.ModernPresets)
                foreach (var outfit in HumanCatalog.OutfitsFor(preset))
                {
                    var go = Model(outfit.BodyModel(preset));
                    bool mesh = go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.name == "Shirt");
                    Assert.That(mesh, Is.EqualTo(outfit.HasShirt), $"{preset.Id} {outfit.Id}: Shirt mesh");
                    if (!outfit.HasShirt)
                    {
                        Assert.That(outfit.ShirtMaterial(preset), Is.Null);
                        continue;
                    }
                    withShirt++;
                    var mat = Resources.Load<Material>(HumanCatalog.ModernMaterialsFolder + outfit.ShirtMaterial(preset));
                    Assert.That(mat, Is.Not.Null, outfit.ShirtMaterial(preset));
                    Assert.That(mat.GetColor("_BaseColor"), Is.EqualTo(Color.white));
                    Assert.That(mat.GetTexture("_BaseMap"), Is.Not.Null);
                }
            Assert.That(withShirt, Is.EqualTo(2), "the formal outfit of both masculine bodies");
        }

        /// <summary>
        /// The afro's layered strand cards had normals that varied from card to card and lit as dark blocks and
        /// streaks; its normals point away from the head, so it lights as one smooth shape.
        /// </summary>
        [Test]
        public void AfroHairHasSmoothOutwardNormals()
        {
            foreach (var p in HumanCatalog.ModernPresets)
            {
                var mesh = Model(HumanCatalog.ModernHairModel(p, HumanCatalog.HairStyles.First(h => h.Id == "afro")))
                    .GetComponentInChildren<SkinnedMeshRenderer>(true).sharedMesh;
                var centre = mesh.bounds.center - new Vector3(0f, mesh.bounds.extents.y * 0.3f, 0f);
                var verts = mesh.vertices;
                var normals = mesh.normals;
                // Eyebrows and lashes share the mesh: only the cap, the upper part, counts.
                float sum = 0f;
                int n = 0;
                for (int i = 0; i < verts.Length; i++)
                {
                    if (verts[i].y < centre.y + mesh.bounds.extents.y * 0.1f) continue;
                    sum += Vector3.Dot(normals[i].normalized, (verts[i] - centre).normalized);
                    n++;
                }
                Assert.That(n, Is.GreaterThan(100), p.Id);
                Assert.That(sum / n, Is.GreaterThan(0.85f), $"{p.Id}: mean outwardness of the afro's normals");
            }
        }

        [Test]
        public void OutfitNamesFallBackToTheDefault()
        {
            var feminine = HumanCatalog.FindPreset(HumanCatalog.Feminine);
            var masculine = HumanCatalog.FindPreset(HumanCatalog.Masculine);
            foreach (var name in new string[] { null, "", " ", "casual", "CASUAL", "nonsense", "sweater" })
                Assert.That(HumanCatalog.FindOutfit(name, feminine).IsDefault, Is.True, $"feminine '{name}'");
            Assert.That(HumanCatalog.FindOutfit("shorts", masculine).IsDefault, Is.True, "the masculine bodies have no shorts outfit");
            Assert.That(HumanCatalog.FindOutfit(" Shorts ", feminine).Id, Is.EqualTo("shorts"));
            Assert.That(HumanCatalog.FindOutfit("formal", masculine).Id, Is.EqualTo("formal"));
            Assert.That(HumanCatalog.FindOutfit("formal", null).IsDefault, Is.True, "no body: the default");
            var classic = HumanCatalog.FindPreset(HumanCatalog.Feminine, AvatarStyle.Classic);
            Assert.That(HumanCatalog.OutfitsFor(classic).Count, Is.EqualTo(1), "the classic figures have the one outfit");
        }

        [Test]
        public void DressedAvatarsKeepToTheTriangleBudget()
        {
            foreach (var p in HumanCatalog.ModernPresets)
            {
                var body = Model(p.SkeletonModel);
                var meshes = body.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                Assert.That(meshes.Select(m => m.name).OrderBy(n => n), Is.EqualTo(new[] { "Bottom", "Body", "Top" }.OrderBy(n => n)), p.Id);
                Assert.That(meshes.All(m => m.sharedMesh.subMeshCount == 1), Is.True, "one material per mesh");
                int bodyTris = meshes.Sum(m => Triangles(m.sharedMesh));
                foreach (var h in HumanCatalog.HairStyles)
                {
                    var hair = Model(HumanCatalog.ModernHairModel(p, h)).GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    Assert.That(hair.Length, Is.EqualTo(1), "hair, eyebrows and eyelashes are one mesh");
                    int total = bodyTris + Triangles(hair[0].sharedMesh);
                    Assert.That(total, Is.LessThanOrEqualTo(15000), $"{p.Id} with {h.Id}: {total} triangles");
                }
            }
        }

        [Test]
        public void ModelsImportAsHumanoidsWithFourBoneWeights()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { Root + "/Models" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                bool body = Path.GetFileName(path).StartsWith("Body_");
                Assert.That(importer.skinWeights, Is.EqualTo(ModelImporterSkinWeights.Standard), path);
                Assert.That(importer.materialImportMode, Is.EqualTo(ModelImporterMaterialImportMode.None), path);
                Assert.That(importer.animationType, Is.EqualTo(body ? ModelImporterAnimationType.Human : ModelImporterAnimationType.Generic), path);
                if (body)
                {
                    var avatar = AssetDatabase.LoadAllAssetsAtPath(path).OfType<UnityEngine.Avatar>().Single();
                    Assert.That(avatar.isHuman && avatar.isValid, Is.True, path);
                }
            }
        }

        [Test]
        public void TexturesAndMaterialsKeepToTheBudget()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { Root + "/Textures" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                int limit = Path.GetFileName(path).StartsWith("Skin_") ? 2048 : 1024;
                Assert.That(Mathf.Max(tex.width, tex.height), Is.LessThanOrEqualTo(limit), path);
            }
            var mats = AssetDatabase.FindAssets("t:Material", new[] { Root + "/Materials" })
                .Select(g => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g))).ToList();
            Assert.That(mats.Count, Is.GreaterThanOrEqualTo(HumanCatalog.ModernPresets.Count * (3 + HumanCatalog.HairStyles.Count)));
            foreach (var m in mats)
            {
                Assert.That(m.shader.name, Is.EqualTo("Universal Render Pipeline/Lit"), m.name);
                Assert.That(m.GetTexture("_BaseMap"), Is.Not.Null, m.name);
            }
        }
    }
}
