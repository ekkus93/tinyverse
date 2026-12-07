using System.Collections;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Tinyverse.World.Tests
{
    /// <summary>B1: identical plain objects draw in a few instanced batches, not one draw call each.</summary>
    public class PlainObjectBatchingTests
    {
        const int Count = 400;

        [UnityTest]
        public IEnumerator IdenticalPlainObjectsBatch()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            var root = new GameObject("BatchWorld");
            var reg = new ObjectRegistry(root.transform);
            var camGo = new GameObject("BatchCamera");
            var cam = camGo.AddComponent<Camera>();
            // The camera stays enabled: the engine renders it at the end of each frame, which is the render the editor's
            // draw-call counter records. A manual Camera.Render in the editor is not counted (it reads 0).
            cam.enabled = true;
            var target = new RenderTexture(256, 256, 24);
            cam.targetTexture = target;
            camGo.transform.position = new Vector3(0, 20, -40);
            camGo.transform.LookAt(new Vector3(0, 0, 10));
            ProfilerRecorder draws = default;
            try
            {
                for (int i = 0; i < Count; i++)
                    reg.Upsert(new PrimData
                    {
                        Id = (ulong)i + 1, Shape = PrimShape.Box, Material = PrimMaterial.Matte,
                        Position = new Vector3(i % 20 * 1.5f - 15f, 0, i / 20 * 1.5f), Rotation = Quaternion.identity, Scale = Vector3.one,
                        Color = new Color(i % 7 / 7f, i % 11 / 11f, 0.5f, 1), Solid = true,
                    });
                draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);
                yield return null;
                double most = 0;
                for (int f = 0; f < 5; f++)
                {
                    yield return null;
                    if (draws.Valid) most = System.Math.Max(most, draws.LastValue);
                }
                Debug.Log($"[PlainObjectBatchingTests] {Count} identical plain objects: up to {most} draw calls in a frame");
                Assert.Greater(most, 0, "something was drawn and counted");
                Assert.Less(most, Count / 4.0, $"{Count} plain objects must batch, not draw one by one");
            }
            finally
            {
                draws.Dispose();
                reg.Clear();
                cam.targetTexture = null;
                target.Release();
                Object.Destroy(target);
                Object.Destroy(camGo);
                Object.Destroy(root);
            }
        }
    }
}
