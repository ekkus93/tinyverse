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
    /// Review pictures of floating text and the touch highlight, rendered to a texture and saved as PNG files.
    /// Runs only with a graphics device and when <c>TINYVERSE_REVIEW_DIR</c> names the folder to write to
    /// (batch-mode test runs use -nographics, so it is skipped there):
    /// <c>TINYVERSE_REVIEW_DIR=$PWD/tmp/review Unity -batchmode -projectPath client -runTests -testPlatform PlayMode
    /// -testFilter TouchScreenshotTests</c>.
    /// </summary>
    public class TouchScreenshotTests
    {
        const int Width = 1280, Height = 720;

        static PrimData Prim(ulong id, PrimShape shape, PrimMaterial mat, Vector3 pos, Vector3 scale, Color color, string text,
            Quaternion? rot = null, bool touchable = false) => new PrimData
        {
            Id = id,
            Shape = shape,
            Material = mat,
            Position = pos,
            Rotation = rot ?? Quaternion.identity,
            Scale = scale,
            Color = color,
            Solid = true,
            Text = text,
            Scripted = touchable,
            Touchable = touchable,
        };

        static Color Hex(string hex) => ColorUtility.TryParseHtmlString(hex, out var c) ? c : Color.magenta;

        [UnityTest]
        public IEnumerator RenderReviewPictures()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_REVIEW_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_REVIEW_DIR to render review pictures");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Directory.CreateDirectory(dir);

            var root = new GameObject("ReviewWorld");
            var env = new WorldEnvironment(root.transform);
            env.Apply(new EnvironmentSettings { GroundSize = 128, TimeOfDay = 15, Ground = "grass", BoundsMin = new Vector3(-64, 0, -64), BoundsMax = new Vector3(64, 64, 64) });
            var reg = new ObjectRegistry(root.transform);
            var camGo = new GameObject("ReviewCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 55f;
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            reg.TextSettings.Camera = cam;
            var input = new ScriptedTouchInput();
            var touch = TouchController.Create(reg, cam, input);
            touch.ApplyCursor = _ => { };
            touch.ReferencePosition = () => new Vector3(0, 0, -3);
            try
            {
                // 1. Floating text on every shape, rotated and scaled, against sky, ground and a bright wall.
                reg.Upsert(Prim(1, PrimShape.Box, PrimMaterial.Matte, new Vector3(-4.5f, 0.75f, 4), new Vector3(1.2f, 1.5f, 0.2f), Hex("#8a5a3c"), "Town hall\nopen 9 to 5"));
                reg.Upsert(Prim(2, PrimShape.Sphere, PrimMaterial.Glossy, new Vector3(-2.2f, 0.6f, 3), Vector3.one * 1.2f, Hex("#2e86de"), "Score: 12"));
                reg.Upsert(Prim(3, PrimShape.Cylinder, PrimMaterial.Metal, new Vector3(0, 0.9f, 4), new Vector3(0.6f, 1.8f, 0.6f), Hex("#d0d0d0"), "Tilted pole", Quaternion.Euler(0, 0, 35)));
                reg.Upsert(Prim(4, PrimShape.Cone, PrimMaterial.Glass, new Vector3(2.2f, 0.75f, 3), new Vector3(1, 1.5f, 1), Hex("#66ccff"), "Glass cone"));
                reg.Upsert(Prim(5, PrimShape.Wedge, PrimMaterial.Emissive, new Vector3(4.5f, 0.5f, 4), Vector3.one, Hex("#ff3366"), "Touch me", Quaternion.Euler(0, 30, 0), touchable: true));
                reg.Upsert(Prim(6, PrimShape.Box, PrimMaterial.Matte, new Vector3(0, 2.5f, 9), new Vector3(14, 5, 0.3f), Hex("#f5f0e6"), null));
                reg.Upsert(Prim(7, PrimShape.Box, PrimMaterial.Matte, new Vector3(1.2f, 3.4f, 8.7f), new Vector3(1.5f, 0.6f, 0.3f), Hex("#ffd166"), "On a white wall"));
                for (int i = 0; i < 12; i++)
                {
                    // A street of signs going away: near ones readable, far ones fade out.
                    reg.Upsert(Prim(20 + (ulong)i, PrimShape.Box, PrimMaterial.Matte, new Vector3(-9f, 0.5f, 4 + i * 4f), new Vector3(0.6f, 1, 0.6f), Hex("#b07d50"), "Sign " + (i + 1)));
                }
                camGo.transform.position = new Vector3(0, 2.2f, -5);
                camGo.transform.LookAt(new Vector3(0, 1.3f, 4));
                yield return null;
                yield return null;
                Save(cam, rt, Path.Combine(dir, "floating-text.png"), null);

                // 2. Hovering the touchable emissive wedge through the real pointer path, with the hand cursor drawn in.
                var p = cam.WorldToScreenPoint(new Vector3(4.5f, 0.5f, 4));
                input.Pointer = p;
                yield return null;
                yield return null;
                Assert.That(touch.Hovered, Is.EqualTo((ulong?)5), "the wedge is hovered");
                Save(cam, rt, Path.Combine(dir, "touch-hover-emissive.png"), (Vector2)p);

                // 3. The hover outline on every preset side by side (glass and emissive included), and the selection
                // outline on the right for comparison.
                touch.enabled = false;
                reg.Clear();
                var presets = (PrimMaterial[])Enum.GetValues(typeof(PrimMaterial));
                var colours = new[] { "#ff8000", "#2e86de", "#d0d0d0", "#66ccff", "#ff3366" };
                for (int i = 0; i < presets.Length; i++)
                {
                    var shape = (PrimShape)(i % 5);
                    reg.Upsert(Prim(100 + (ulong)i, shape, presets[i], new Vector3(-5f + i * 2.2f, 0.6f, 3), Vector3.one * 1.1f, Hex(colours[i]), presets[i].ToString()));
                    reg.SetHovered(100 + (ulong)i, true);
                }
                reg.Upsert(Prim(110, PrimShape.Box, PrimMaterial.Matte, new Vector3(6.2f, 0.6f, 3), Vector3.one * 1.1f, Hex("#44bb44"), "Selected"));
                reg.SetHighlighted(110, true);
                reg.Upsert(Prim(111, PrimShape.Box, PrimMaterial.Matte, new Vector3(0, 2.5f, 7), new Vector3(16, 5, 0.3f), Hex("#f5f0e6"), null));
                camGo.transform.position = new Vector3(0.5f, 2.4f, -5);
                camGo.transform.LookAt(new Vector3(0.5f, 1f, 3));
                yield return null;
                yield return null;
                Save(cam, rt, Path.Combine(dir, "touch-hover-presets.png"), null);
            }
            finally
            {
                Object.Destroy(touch.gameObject);
                reg.Clear();
                env.Clear();
                cam.targetTexture = null;
                rt.Release();
                Object.Destroy(rt);
                Object.Destroy(camGo);
                Object.Destroy(root);
            }
        }

        static void Save(Camera cam, RenderTexture rt, string path, Vector2? cursorAt)
        {
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = prev;
            if (cursorAt.HasValue) DrawCursor(tex, cursorAt.Value);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.Destroy(tex);
            Debug.Log("[WorldReview] wrote " + path);
        }

        // Composites the hand cursor at twice its size with its hotspot on the pointer (screen y up).
        static void DrawCursor(Texture2D tex, Vector2 at)
        {
            var hand = HandCursor.Texture;
            const int k = 2;
            var hs = HandCursor.Hotspot;
            for (int y = 0; y < HandCursor.Size * k; y++)
            {
                for (int x = 0; x < HandCursor.Size * k; x++)
                {
                    var c = hand.GetPixel(x / k, HandCursor.Size - 1 - y / k);
                    if (c.a <= 0f) continue;
                    int tx = Mathf.RoundToInt(at.x - hs.x * k) + x;
                    int ty = Mathf.RoundToInt(at.y + hs.y * k) - y;
                    if (tx < 0 || ty < 0 || tx >= tex.width || ty >= tex.height) continue;
                    tex.SetPixel(tx, ty, Color.Lerp(tex.GetPixel(tx, ty), new Color(c.r, c.g, c.b, 1f), c.a));
                }
            }
        }
    }
}
