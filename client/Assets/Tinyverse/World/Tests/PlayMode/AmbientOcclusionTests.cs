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
    /// B2: screen-space ambient occlusion is a client setting, off by default (<see cref="AmbientOcclusion"/>). Switching it
    /// activates or deactivates the renderer feature and Restore puts the asset's own state back; with a graphics device a
    /// review picture pair (<c>ssao-off.png</c>, <c>ssao-on.png</c> in <c>TINYVERSE_REVIEW_DIR</c>) shows the creases
    /// darker with it on.
    /// </summary>
    public class AmbientOcclusionTests
    {
        [TearDown]
        public void TearDown() => AmbientOcclusion.Restore();

        [Test]
        public void SetEnabledActivatesAndDeactivatesTheFeature_AndRestorePutsTheAssetBack()
        {
            if (!AmbientOcclusion.Available) Assert.Ignore("the active render pipeline has no SSAO feature");
            bool asset = AmbientOcclusion.IsOn;
            Assert.IsTrue(AmbientOcclusion.SetEnabled(!asset));
            Assert.AreEqual(!asset, AmbientOcclusion.IsOn, "the feature follows the setting");
            Assert.IsTrue(AmbientOcclusion.SetEnabled(false));
            Assert.IsFalse(AmbientOcclusion.IsOn);
            Assert.IsTrue(AmbientOcclusion.SetEnabled(true));
            Assert.IsTrue(AmbientOcclusion.IsOn);
            AmbientOcclusion.Restore();
            Assert.AreEqual(asset, AmbientOcclusion.IsOn, "Restore puts back the state the asset had");
        }

        [Test]
        public void MissingFeatureIsHarmless()
        {
            // Whatever the pipeline has, asking for either state must not throw; without a feature it reports false.
            Assert.DoesNotThrow(() => AmbientOcclusion.SetEnabled(true));
            Assert.DoesNotThrow(() => AmbientOcclusion.SetEnabled(false));
            Assert.DoesNotThrow(AmbientOcclusion.Restore);
        }

        [UnityTest]
        public IEnumerator ReviewPicturesShowCreasesDarkerWithItOn()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_REVIEW_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_REVIEW_DIR to render review pictures");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            if (!AmbientOcclusion.Available) Assert.Ignore("the active render pipeline has no SSAO feature");
            Directory.CreateDirectory(dir);

            const int w = 1280, h = 720;
            var root = new GameObject("SsaoWorld");
            var env = new WorldEnvironment(root.transform);
            env.Apply(new EnvironmentSettings { GroundSize = 64, TimeOfDay = 15, Ground = "grid", BoundsMin = new Vector3(-32, 0, -32), BoundsMax = new Vector3(32, 32, 32) });
            var reg = new ObjectRegistry(root.transform);
            var camGo = new GameObject("SsaoCamera");
            var cam = camGo.AddComponent<Camera>();
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            try
            {
                // A wall with a box leaning in its corner: creases at the wall's foot and where the box meets the wall and ground.
                reg.Upsert(new PrimData { Id = 1, Shape = PrimShape.Box, Material = PrimMaterial.Matte, Position = new Vector3(0, 2, 3), Rotation = Quaternion.identity, Scale = new Vector3(10, 4, 0.5f), Color = Color.white, Solid = true });
                reg.Upsert(new PrimData { Id = 2, Shape = PrimShape.Box, Material = PrimMaterial.Matte, Position = new Vector3(-1, 0.75f, 2.2f), Rotation = Quaternion.identity, Scale = new Vector3(1.5f, 1.5f, 1.5f), Color = Color.white, Solid = true });
                camGo.transform.position = new Vector3(2f, 3.2f, -4f);
                camGo.transform.LookAt(new Vector3(0, 0.6f, 3));
                float Shot(string name, Vector3 probe, out Texture2D result)
                {
                    cam.Render();
                    var prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    RenderTexture.active = prev;
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(dir, name), tex.EncodeToPNG());
                    var p = cam.WorldToScreenPoint(probe);
                    float sum = 0; int n = 0;
                    for (int dx = -10; dx <= 10; dx++)
                        for (int dy = -6; dy <= 6; dy++) { var c = tex.GetPixel(Mathf.RoundToInt(p.x) + dx, Mathf.RoundToInt(p.y) + dy); sum += (c.r + c.g + c.b) / 3f; n++; }
                    result = tex;
                    return sum / n;
                }
                // The ground just in front of the wall's foot, beside the box.
                var probePoint = new Vector3(2.5f, 0f, 2.55f);
                AmbientOcclusion.SetEnabled(false);
                yield return null; yield return null;
                float off = Shot("ssao-off.png", probePoint, out _);
                AmbientOcclusion.SetEnabled(true);
                yield return null; yield return null;
                float on = Shot("ssao-on.png", probePoint, out _);
                Debug.Log($"[AmbientOcclusionTests] crease brightness off {off:F4}, on {on:F4}");
                Assert.Less(on, off - 0.002f, "with ambient occlusion on the crease at the wall's foot is darker");
            }
            finally
            {
                Object.Destroy(tex);
                reg.Clear();
                env.Clear();
                Object.Destroy(rt);
                Object.Destroy(camGo);
                Object.Destroy(root);
            }
        }
    }
}
