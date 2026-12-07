using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// B2: glass is transparent, so URP draws it back to front, which stops objects of different shapes from instancing
    /// together. The registry sorts glass in distance bands, and within a band by mesh and material, so it batches
    /// (<see cref="ObjectRegistry"/>, SortGlass). These tests count the draws of interleaved glass shapes, check the order
    /// the registry gives (far bands first, glass before the other transparent things, nothing for non-glass) and render a
    /// review picture (<c>glass.png</c> in <c>TINYVERSE_REVIEW_DIR</c>) of overlapping glass of several shapes.
    /// </summary>
    public class GlassOrderTests
    {
        static PrimData Glass(ulong id, PrimShape shape, Vector3 pos, Color color, PrimMaterial kind = PrimMaterial.Glass, float size = 1f) => new PrimData
        {
            Id = id, Shape = shape, Material = kind, Position = pos, Rotation = Quaternion.identity, Scale = Vector3.one * size, Color = color, Solid = true,
        };

        static (GameObject root, ObjectRegistry reg, GameObject camGo, Camera cam, RenderTexture target) Setup(int size)
        {
            var root = new GameObject("GlassWorld");
            var reg = new ObjectRegistry(root.transform);
            var camGo = new GameObject("GlassCamera");
            var cam = camGo.AddComponent<Camera>();
            var target = new RenderTexture(size, size * 9 / 16, 24) { antiAliasing = 4 };
            cam.targetTexture = target;
            return (root, reg, camGo, cam, target);
        }

        static void Teardown(GameObject root, ObjectRegistry reg, GameObject camGo, RenderTexture target)
        {
            reg.Clear();
            Object.Destroy(target);
            Object.Destroy(camGo);
            Object.Destroy(root);
        }

        [UnityTest]
        public IEnumerator InterleavedGlassShapesBatch()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            var (root, reg, camGo, cam, target) = Setup(256);
            ProfilerRecorder draws = default;
            try
            {
                camGo.transform.position = new Vector3(0, 20, -40);
                camGo.transform.LookAt(new Vector3(0, 0, 10));
                const int count = 300;
                // Three shapes in turn, so that sorted by distance alone no two neighbours share a mesh.
                for (int i = 0; i < count; i++)
                    reg.Upsert(Glass((ulong)i + 1, (PrimShape)(i % 3), new Vector3(i % 20 * 1.5f - 15f, 0.5f, i / 20 * 1.5f), new Color(i % 7 / 7f, i % 11 / 11f, 0.5f, 1)));
                draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);
                yield return null;
                double most = 0;
                for (int f = 0; f < 5; f++)
                {
                    yield return null;
                    if (draws.Valid) most = Math.Max(most, draws.LastValue);
                }
                Debug.Log($"[GlassOrderTests] {count} glass objects of three shapes: up to {most} draw calls in a frame");
                Assert.Greater(most, 0, "something was drawn and counted");
                Assert.Less(most, count / 4.0, $"{count} glass objects of three shapes must batch, not draw one by one");
            }
            finally
            {
                draws.Dispose();
                Teardown(root, reg, camGo, target);
            }
        }

        [UnityTest]
        public IEnumerator GlassIsOrderedFarToNearAndOnlyGlass()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            var (root, reg, camGo, cam, target) = Setup(128);
            try
            {
                camGo.transform.position = new Vector3(0, 2, -5);
                camGo.transform.LookAt(new Vector3(0, 2, 50));
                reg.Upsert(Glass(1, PrimShape.Box, new Vector3(0, 2, 5), Color.red));       // 10 m away
                reg.Upsert(Glass(2, PrimShape.Sphere, new Vector3(0, 2, 60), Color.blue));  // 65 m away, another mesh
                reg.Upsert(Glass(3, PrimShape.Box, new Vector3(1, 2, 5), Color.green));     // same mesh and band as 1
                reg.Upsert(Glass(4, PrimShape.Box, new Vector3(0, 2, 10), Color.white, PrimMaterial.Matte));
                yield return null;
                yield return null;
                int Order(ulong id) => reg.GetGameObject(id).GetComponent<MeshRenderer>().sortingOrder;

                Assert.Less(Order(2), Order(1), "the farther glass draws first (lower order)");
                Assert.AreEqual(Order(1), Order(3), "glass of one mesh, material and band shares an order, so it instances");
                Assert.AreEqual(0, Order(4), "an object that is not glass is left alone");
                Assert.Less(Order(1), 0, "all glass sorts before the other transparent things (order 0)");

                // Turned into a matte object, glass leaves the sort and its order is reset.
                var d = reg.TryGet(1, out var data) ? data : default;
                d.Material = PrimMaterial.Matte;
                reg.Upsert(d);
                yield return null;
                Assert.AreEqual(0, Order(1), "a prim that stops being glass gets order 0 again");

                // The camera moves to the other side: the order flips.
                camGo.transform.position = new Vector3(0, 2, 120);
                camGo.transform.LookAt(new Vector3(0, 2, 0));
                yield return null;
                yield return null;
                Assert.Less(Order(3), Order(2), "after the camera has moved the box is the farther one and draws first");
            }
            finally { Teardown(root, reg, camGo, target); }
        }

        [Test]
        public void BandsGrowWithDistance()
        {
            Assert.AreEqual(0, ObjectRegistry.GlassBand(0));
            int last = 0;
            for (float d = 0; d < 700; d += 0.25f)
            {
                int b = ObjectRegistry.GlassBand(d);
                Assert.GreaterOrEqual(b, last, "bands never decrease with distance");
                last = b;
            }
            Assert.Greater(ObjectRegistry.GlassBand(1f), 0, "a metre from the camera is already past the first band");
            Assert.AreEqual(ObjectRegistry.GlassBand(5000), ObjectRegistry.GlassBand(100000), "far glass shares the last band");
        }

        [UnityTest]
        public IEnumerator RenderGlassReview()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_REVIEW_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_REVIEW_DIR to render review pictures");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Directory.CreateDirectory(dir);
            var (root, reg, camGo, cam, target) = Setup(1280);
            var env = new WorldEnvironment(root.transform);
            var outTex = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                env.Apply(new EnvironmentSettings { GroundSize = 128, TimeOfDay = 15, Ground = "grass", BoundsMin = new Vector3(-64, 0, -64), BoundsMax = new Vector3(64, 64, 64) });
                cam.fieldOfView = 50f;
                // Rows of translucent boxes, spheres and cones at many depths, overlapping on screen, in strong colours,
                // so that a wrong blending order shows; plus one opaque marker behind them and a row of plain glass panes.
                ulong id = 1;
                var colours = new[] { Color.red, Color.green, Color.blue, Color.yellow, Color.magenta, Color.cyan };
                for (int z = 0; z < 24; z++)
                    for (int x = -3; x <= 3; x++)
                    {
                        var shape = (PrimShape)((x + z + 6) % 3);
                        reg.Upsert(Glass(id, shape, new Vector3(x * 1.1f + (z % 2) * 0.5f, 0.8f + (z % 3) * 0.4f, z * 1.6f), colours[(int)(id % 6)], size: 1.4f));
                        id++;
                    }
                reg.Upsert(new PrimData { Id = id++, Shape = PrimShape.Box, Material = PrimMaterial.Matte, Position = new Vector3(0, 1.5f, 44), Rotation = Quaternion.identity, Scale = new Vector3(14, 3, 0.5f), Color = Color.white, Solid = true });
                camGo.transform.position = new Vector3(0, 3.2f, -9);
                camGo.transform.LookAt(new Vector3(0, 1.0f, 20));
                yield return null;
                yield return null;
                cam.Render();
                var prev = RenderTexture.active;
                RenderTexture.active = target;
                outTex.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                RenderTexture.active = prev;
                outTex.Apply();
                File.WriteAllBytes(Path.Combine(dir, "glass.png"), outTex.EncodeToPNG());
            }
            finally
            {
                Object.Destroy(outTex);
                env.Clear();
                Teardown(root, reg, camGo, target);
            }
        }
    }
}
