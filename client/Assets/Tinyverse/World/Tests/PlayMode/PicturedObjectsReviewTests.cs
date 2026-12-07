using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Review picture of objects with and without a picture (B1): plain objects of each material kind, the same with a
    /// texture, a model with its embedded image, and a highlighted picture object. Runs only with a graphics device and
    /// when <c>TINYVERSE_REVIEW_DIR</c> names the folder to write <c>pictures.png</c> to (see TouchScreenshotTests).
    /// Also reads pixels back: a textured object shows its image, an untextured one its colour, and the tint multiplies.
    /// </summary>
    public class PicturedObjectsReviewTests
    {
        const int Width = 1280, Height = 720;
        static readonly PrimMaterial[] Kinds = { PrimMaterial.Matte, PrimMaterial.Glossy, PrimMaterial.Metal, PrimMaterial.Glass, PrimMaterial.Emissive };

        static byte[] Checker(Color a, Color b)
        {
            var t = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    t.SetPixel(x, y, (x < 32) == (y < 32) ? a : b);
            t.Apply();
            var bytes = t.EncodeToPNG();
            Object.DestroyImmediate(t);
            return bytes;
        }

        static PrimData Box(ulong id, PrimMaterial kind, Vector3 pos, Color color, string texture = null, string mesh = null, float size = 1.6f) => new PrimData
        {
            Id = id, Shape = PrimShape.Box, Material = kind, Position = pos, Rotation = Quaternion.identity,
            Scale = Vector3.one * size, Color = color, Solid = true, Texture = texture, Mesh = mesh,
        };

        static Color Hex(string hex) => ColorUtility.TryParseHtmlString(hex, out var c) ? c : Color.magenta;

        [UnityTest]
        public IEnumerator RenderPicturedObjects()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_REVIEW_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_REVIEW_DIR to render review pictures");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Directory.CreateDirectory(dir);

            TextureAssets.Clear();
            MeshAssets.Clear();
            var root = new GameObject("PicturedWorld");
            var env = new WorldEnvironment(root.transform);
            env.Apply(new EnvironmentSettings { GroundSize = 128, TimeOfDay = 15, Ground = "grass", BoundsMin = new Vector3(-64, 0, -64), BoundsMax = new Vector3(64, 64, 64) });
            var reg = new ObjectRegistry(root.transform);
            var camGo = new GameObject("PicturedCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 45f;
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            var outTex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            try
            {
                Assert.IsTrue(TextureAssets.Put("checker", Checker(Hex("#ff8000"), Hex("#2040c0"))));
                // A quad with a green and magenta image of its own, as a photographed model has.
                var quad = new float[] { -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, -1, 0, 1, 1, 0, -1, 1, 0 };
                var normals = new float[] { 0, 0, -1, 0, 0, -1, 0, 0, -1, 0, 0, -1, 0, 0, -1, 0, 0, -1 };
                var uvs = new float[] { 0, 0, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1 };
                Assert.IsTrue(MeshAssets.Put("quad", TestGlb.Build(quad, normals, uvs, Checker(Hex("#20c040"), Hex("#d020d0")))));
                Assert.IsNotNull(MeshAssets.ImageOf("quad"));

                ulong id = 1;
                var red = Hex("#e03020");
                float x0 = -4.8f, dx = 2.4f;
                for (int i = 0; i < Kinds.Length; i++)
                {
                    // Row 1: plain objects of each kind. Row 2: the same with the checker image, white tint.
                    reg.Upsert(Box(id++, Kinds[i], new Vector3(x0 + i * dx, 0.9f, 0), red));
                    reg.Upsert(Box(100 + (ulong)i, Kinds[i], new Vector3(x0 + i * dx, 2.9f, 0), Color.white, "checker"));
                }
                // Row 3: a model with its embedded image, a red-tinted picture, a highlighted picture, a highlighted plain object.
                reg.Upsert(Box(200, PrimMaterial.Matte, new Vector3(x0, 5.2f, 0), Color.white, mesh: "quad", size: 2f));
                reg.Upsert(Box(201, PrimMaterial.Matte, new Vector3(x0 + dx, 5.0f, 0), Color.red, "checker"));
                reg.Upsert(Box(202, PrimMaterial.Matte, new Vector3(x0 + 2 * dx, 5.0f, 0), Color.white, "checker"));
                reg.SetHighlighted(202, true);
                reg.Upsert(Box(203, PrimMaterial.Matte, new Vector3(x0 + 3 * dx, 5.0f, 0), red));
                reg.SetHighlighted(203, true);
                camGo.transform.position = new Vector3(0, 3.6f, -13);
                camGo.transform.LookAt(new Vector3(0, 3.1f, 0));
                yield return null;
                yield return null;

                cam.Render();
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                outTex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                RenderTexture.active = prev;
                outTex.Apply();
                File.WriteAllBytes(Path.Combine(dir, "pictures.png"), outTex.EncodeToPNG());

                Color At(ulong obj, float dxm, float dym)
                {
                    var p = cam.WorldToScreenPoint(reg.GetGameObject(obj).transform.position + new Vector3(dxm, dym, -0.8f));
                    return outTex.GetPixel(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y));
                }
                string Hexs(Color c) => "#" + ColorUtility.ToHtmlStringRGB(c);

                // The plain matte box shows its colour; red dominates.
                var plain = At(1, 0, 0);
                Debug.Log($"[PicturedReview] plain matte {Hexs(plain)} (colour {Hexs(red)})");
                Assert.Greater(plain.r, 2f * plain.g, "an untextured object shows its colour");
                Assert.Greater(plain.r, 2f * plain.b);

                // The textured matte box shows the checker: an orange and a blue quadrant, and not the plain red.
                var q = new[] { At(100, -0.4f, -0.4f), At(100, 0.4f, -0.4f), At(100, -0.4f, 0.4f), At(100, 0.4f, 0.4f) };
                Debug.Log($"[PicturedReview] textured matte quadrants {Hexs(q[0])} {Hexs(q[1])} {Hexs(q[2])} {Hexs(q[3])} (image #ff8000 and #2040c0)");
                bool orange = false, blue = false;
                foreach (var c in q)
                {
                    if (c.r > 2f * c.b && c.r > c.g) orange = true;
                    if (c.b > 1.5f * c.r) blue = true;
                }
                Assert.IsTrue(orange, "an orange quadrant of the image shows");
                Assert.IsTrue(blue, "a blue quadrant of the image shows");

                // The red tint multiplies the image: the blue quadrant loses most of its blue and the orange most of its green
                // (some ambient light and sky reflection stays, so compare with the untinted picture, not with zero).
                var t = new[] { At(201, -0.4f, -0.4f), At(201, 0.4f, -0.4f), At(201, -0.4f, 0.4f), At(201, 0.4f, 0.4f) };
                Debug.Log($"[PicturedReview] red-tinted picture quadrants {Hexs(t[0])} {Hexs(t[1])} {Hexs(t[2])} {Hexs(t[3])}");
                Assert.Less(t[1].b, 0.7f * q[1].b, "the red tint removes blue from the image");
                Assert.Less(t[0].g, 0.7f * q[0].g, "the red tint removes green from the image");
                var model = At(200, -0.4f, -0.4f); var model2 = At(200, 0.4f, -0.4f);
                Debug.Log($"[PicturedReview] model quadrants {Hexs(model)} {Hexs(model2)} (image #20c040 and #d020d0)");
                Assert.Greater(Mathf.Abs(model.g - model2.g) + Mathf.Abs(model.r - model2.r), 0.15f, "the model shows its image: two different quadrants");
            }
            finally
            {
                reg.Clear();
                env.Clear();
                TextureAssets.Clear();
                MeshAssets.Clear();
                cam.targetTexture = null;
                rt.Release();
                Object.Destroy(rt);
                Object.Destroy(outTex);
                Object.Destroy(camGo);
                Object.Destroy(root);
            }
        }
    }
}
