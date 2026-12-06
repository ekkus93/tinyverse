using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// The terrain as the client draws and walks it, checked against the shared fixture the server's runtime terrain
    /// writes (review repairs 6; tests/fixtures/repairs/terrain-consumers.json): the decoded served bytes sample to the
    /// runtime heights, and the collider the environment builds gives the same height under every probe in the square.
    /// </summary>
    public class TerrainConsumerTests
    {
        // 5e-5 m, below half the 16-bit quantisation step of the fixture's largest height range (the hills map,
        // about 8.94 m over 65535 steps: half a step is 6.8e-5 m), so a decoder that rounded a sample to the wrong
        // step could not pass. Quantisation is not itself an error here: Unity decodes the same served bytes the
        // fixture's heights were computed from. What remains is 32-bit float arithmetic (an ulp near 8 m is 1e-6)
        // and the fixture's own rounding to 1e-6; the collider's raycast starts 100 m up, where an ulp is 7.6e-6.
        const float Tolerance = 5e-5f;

        static string FixturePath => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..",
            "server", "crates", "tv-server", "tests", "fixtures", "repairs", "terrain-consumers.json"));

        static byte[] Hex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int k = 0; k < b.Length; k++) b[k] = System.Convert.ToByte(s.Substring(2 * k, 2), 16);
            return b;
        }

        static List<object> Cases() =>
            (List<object>)((Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(FixturePath)))["cases"];

        [Test]
        public void TheServedBytesSampleToTheRuntimeHeights()
        {
            var cases = Cases();
            Assert.That(cases.Count, Is.GreaterThan(0), "the fixture has maps");
            foreach (Dictionary<string, object> c in cases)
            {
                string name = (string)c["name"];
                Assert.That(TerrainMap.TryDecode(Hex((string)c["served"]), (float)(double)c["size"], out var map, out string error),
                    Is.True, $"{name}: {error}");
                foreach (List<object> p in (List<object>)c["probes"])
                {
                    float x = (float)(double)p[0], z = (float)(double)p[1], h = (float)(double)p[2];
                    Assert.That(map.HeightAt(x, z), Is.EqualTo(h).Within(Tolerance), $"{name} at {x}, {z}");
                }
            }
        }

        [Test]
        public void TheColliderGivesTheSameHeightUnderEveryProbeInTheSquare()
        {
            var root = new GameObject("TerrainConsumerRoot");
            var env = new WorldEnvironment(root.transform);
            try
            {
                foreach (Dictionary<string, object> c in Cases())
                {
                    string name = (string)c["name"];
                    float size = (float)(double)c["size"];
                    TerrainMap.TryDecode(Hex((string)c["served"]), size, out var map, out _);
                    env.Apply(new EnvironmentSettings { GroundSize = size, Ground = "grass", TimeOfDay = 12f });
                    env.SetTerrain(map);
                    Physics.SyncTransforms();
                    int hits = 0;
                    foreach (List<object> p in (List<object>)c["probes"])
                    {
                        float x = (float)(double)p[0], z = (float)(double)p[1], h = (float)(double)p[2];
                        if (Mathf.Abs(x) >= size * 0.5f || Mathf.Abs(z) >= size * 0.5f) continue;
                        Assert.That(Physics.Raycast(new Vector3(x, 100f, z), Vector3.down, out var hit, 300f), Is.True,
                            $"{name}: no collider at {x}, {z}");
                        Assert.That(hit.point.y, Is.EqualTo(h).Within(Tolerance), $"{name}: collider at {x}, {z}");
                        hits++;
                    }
                    Assert.That(hits, Is.GreaterThan(0), $"{name} has probes inside the square");
                    env.SetTerrain(null);
                }
            }
            finally
            {
                env.Clear();
                Object.DestroyImmediate(root);
            }
        }
    }
}
