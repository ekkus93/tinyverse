using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Frame times of the 10,000-object scene rendered on a graphics device (R7.3, H1), measured in the editor's
    /// play mode. The benchmark itself is <see cref="SceneBenchmark"/>, shared with the benchmark player: the camera
    /// renders to a texture once per frame, by the engine at the end of the frame as the player does (no manual
    /// <c>Camera.Render</c>), and the run fails unless every measured frame rendered exactly once. Runs only when
    /// <c>TINYVERSE_PERF_DIR</c> names a folder to write to and a graphics device exists (batch runs with
    /// <c>-nographics</c> skip it). Use <c>scripts/bench.sh</c>, which also checks the machine and the renderer;
    /// see <c>docs/BENCHMARK.md</c>. Writes <c>summary.txt</c>, <c>results.json</c> and <c>frames.csv</c>.
    /// No threshold is asserted: the result is judged against the 60 fps criterion by whoever reads the summary.
    /// </summary>
    public class ScenePerformanceTests
    {
        // Software rendering is far slower than a GPU; the default 3-minute limit is not enough for it.
        [UnityTest, Timeout(1800000)]
        public IEnumerator TenThousandObjectsFrameTimesOnTheGraphicsDevice()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_PERF_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_PERF_DIR to record frame times");
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            // TINYVERSE_PERF_EXTRA_RENDERS=1 adds a manual render per frame: the check below must then report the run as failed.
            int extra = int.TryParse(Environment.GetEnvironmentVariable("TINYVERSE_PERF_EXTRA_RENDERS"), out var x) ? x : 0;

            SceneBenchmark.Result result = null;
            yield return SceneBenchmark.Run(dir, "editor-playmode", r => result = r, extra);
            Assert.That(result, Is.Not.Null);
            Assert.That(result.passed, Is.True, result.failure);
        }
    }
}
