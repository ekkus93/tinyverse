using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Frame times of the 10,000-object scene rendered on a graphics device (R7.3). The same objects and placements
    /// as <c>ObjectRegistryPlayModeTests.TenThousandPrims</c>, seen from one fixed camera at 1280 by 720 with vsync off,
    /// so the frame time is the cost of drawing the scene and not of the display's refresh. Runs only when
    /// <c>TINYVERSE_PERF_DIR</c> names a folder to write to and a graphics device exists (batch runs with
    /// <c>-nographics</c> skip it):
    /// <c>TINYVERSE_PERF_DIR=$PWD/tmp/perf TMPDIR=$PWD/tmp Unity -batchmode -projectPath client -runTests
    /// -testPlatform PlayMode -testFilter ScenePerformanceTests</c>.
    /// Writes <c>summary.txt</c> (hardware, scene, camera, percentiles) and <c>frames.csv</c> (one row per frame).
    /// No threshold is asserted: the result is judged against the 60 fps criterion by whoever reads the summary.
    /// </summary>
    public class ScenePerformanceTests
    {
        const int N = 10000;
        const int Width = 1280, Height = 720;
        const int WarmUpFrames = 120, MeasuredFrames = 900;

        GameObject root;
        ObjectRegistry reg;
        WorldEnvironment env;
        GameObject camGo;
        RenderTexture target;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("PerfWorld");
            reg = new ObjectRegistry(root.transform);
        }

        [TearDown]
        public void TearDown()
        {
            reg?.Clear();
            env?.Clear();
            env = null;
            if (camGo != null) UnityEngine.Object.Destroy(camGo);
            if (target != null) { target.Release(); UnityEngine.Object.Destroy(target); target = null; }
            if (root != null) UnityEngine.Object.Destroy(root);
        }

        static PrimData Prim(ulong id, Vector3 pos, PrimShape shape) => new PrimData
        {
            Id = id,
            Shape = shape,
            Material = (PrimMaterial)(id % 5),
            Position = pos,
            Rotation = Quaternion.Euler(0, id % 360, 0),
            Scale = new Vector3(1, 0.5f + id % 3, 1),
            Color = new Color((id % 7) / 7f, (id % 11) / 11f, (id % 13) / 13f, 1),
            Solid = id % 4 != 0,
        };

        // Software rendering is far slower than a GPU; the default 3-minute limit is not enough for it.
        [UnityTest, Timeout(1800000)]
        public IEnumerator TenThousandObjectsFrameTimesOnTheGraphicsDevice()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_PERF_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_PERF_DIR to record frame times");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Directory.CreateDirectory(dir);

            env = new WorldEnvironment(root.transform);
            env.Apply(new EnvironmentSettings { GroundSize = 512, TimeOfDay = 14, BoundsMin = new Vector3(-256, 0, -256), BoundsMax = new Vector3(256, 128, 256) });
            for (int i = 0; i < N; i++)
            {
                var pos = new Vector3((i % 100) * 2.5f - 125f, 1f + (i / 5000), (i / 100 % 50) * 2.5f - 62f);
                reg.Upsert(Prim((ulong)i + 1, pos, (PrimShape)(i % 6)));
            }
            Assert.That(reg.Count, Is.EqualTo(N));

            camGo = new GameObject("PerfCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 70f;
            cam.farClipPlane = 600f;
            camGo.transform.position = new Vector3(0f, 12f, -90f);
            camGo.transform.LookAt(new Vector3(0f, 1f, 10f));
            target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = target;

            int savedVSync = QualitySettings.vSyncCount;
            int savedTarget = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            var frameMs = new double[MeasuredFrames];
            var cpuMs = new double[MeasuredFrames];
            try
            {
                for (int f = 0; f < WarmUpFrames + MeasuredFrames; f++)
                {
                    yield return null;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    reg.Tick(Time.deltaTime);
                    cam.Render();
                    sw.Stop();
                    if (f >= WarmUpFrames)
                    {
                        int k = f - WarmUpFrames;
                        frameMs[k] = Time.unscaledDeltaTime * 1000.0;
                        cpuMs[k] = sw.Elapsed.TotalMilliseconds;
                    }
                }
            }
            finally
            {
                QualitySettings.vSyncCount = savedVSync;
                Application.targetFrameRate = savedTarget;
            }

            var sorted = frameMs.OrderBy(v => v).ToArray();
            double Pct(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
            double mean = frameMs.Average();
            int over = frameMs.Count(v => v > 1000.0 / 60.0);
            var s = new StringBuilder();
            s.AppendLine("Scene performance (R7.3): 10,000 objects on a graphics device");
            s.AppendLine("Date: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            s.AppendLine("Hardware: " + SystemInfo.processorType + " (" + SystemInfo.processorCount + " threads, " + SystemInfo.systemMemorySize + " MB RAM)");
            s.AppendLine("Graphics: " + SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceVersion);
            s.AppendLine("Unity: " + Application.unityVersion + ", vsync off, targetFrameRate uncapped");
            s.AppendLine("Scene: " + N + " objects (all six shapes, five materials), ground 512 m, time of day 14");
            s.AppendLine("Camera: 70 deg, 1280x720, 4x MSAA, at (0, 12, -90) looking at (0, 1, 10), rendered to a texture each frame");
            s.AppendLine("Measured: " + MeasuredFrames + " frames after " + WarmUpFrames + " warm-up frames");
            s.AppendLine("Frame time ms: mean " + mean.ToString("F2", CultureInfo.InvariantCulture)
                + ", median " + Pct(0.5).ToString("F2", CultureInfo.InvariantCulture)
                + ", p95 " + Pct(0.95).ToString("F2", CultureInfo.InvariantCulture)
                + ", p99 " + Pct(0.99).ToString("F2", CultureInfo.InvariantCulture)
                + ", max " + sorted[sorted.Length - 1].ToString("F2", CultureInfo.InvariantCulture));
            s.AppendLine("Frames slower than 16.7 ms (60 fps): " + over + " of " + MeasuredFrames);
            s.AppendLine("CPU ms per frame (Tick + Render, main thread): mean " + cpuMs.Average().ToString("F2", CultureInfo.InvariantCulture)
                + ", max " + cpuMs.Max().ToString("F2", CultureInfo.InvariantCulture));
            File.WriteAllText(Path.Combine(dir, "summary.txt"), s.ToString());

            var csv = new StringBuilder("frame,frame_ms,cpu_ms\n");
            for (int k = 0; k < MeasuredFrames; k++)
                csv.Append(k).Append(',').Append(frameMs[k].ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                   .Append(cpuMs[k].ToString("F3", CultureInfo.InvariantCulture)).Append('\n');
            File.WriteAllText(Path.Combine(dir, "frames.csv"), csv.ToString());
            Debug.Log("[ScenePerformance]\n" + s);
            Assert.That(frameMs.All(v => v > 0), Is.True, "every measured frame has a time");
        }
    }
}
