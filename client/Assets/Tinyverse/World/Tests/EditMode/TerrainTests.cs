using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Terrain (SPEC 23): the asset format, the height of the surface (the same numbers the server's tests check), the
    /// chunk meshes, and the environment walking on it.
    /// </summary>
    public class TerrainTests
    {
        /// <summary>A terrain asset as the server writes it: header, then heights scaled to 0..65535.</summary>
        static byte[] Asset(int n, float low, float high, Func<int, int, ushort> raw)
        {
            var bytes = new List<byte> { (byte)'T', (byte)'V', (byte)'T', (byte)'R', 1, 0, (byte)(n & 0xff), (byte)(n >> 8) };
            bytes.AddRange(Le(BitConverter.GetBytes(low)));
            bytes.AddRange(Le(BitConverter.GetBytes(high)));
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    ushort v = raw(i, j);
                    bytes.Add((byte)(v & 0xff));
                    bytes.Add((byte)(v >> 8));
                }
            return bytes.ToArray();
        }

        static byte[] Le(byte[] b)
        {
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            return b;
        }

        /// <summary>The server's test map: 3 by 3 over a 4 m square, heights 0..8 in reading order.</summary>
        static TerrainMap Small()
        {
            var h = new float[9];
            for (int k = 0; k < 9; k++) h[k] = k;
            return new TerrainMap(3, 4f, h);
        }

        [Test]
        public void TheHeightAtASampleIsTheSample()
        {
            var t = Small();
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++)
                    Assert.That(t.HeightAt(-2f + 2f * i, -2f + 2f * j), Is.EqualTo(j * 3 + i), $"sample ({i}, {j})");
        }

        [Test]
        public void EachCellIsTwoFlatTrianglesSplitAlongTheRisingDiagonal()
        {
            var t = new TerrainMap(2, 2f, new[] { 0f, 0f, 0f, 4f });
            Assert.That(t.HeightAt(0f, 0f), Is.EqualTo(2f).Within(1e-5f), "middle of the diagonal");
            Assert.That(t.HeightAt(0.5f, -0.5f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(t.HeightAt(-0.5f, 0.5f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(t.HeightAt(0.9f, -0.9f), Is.EqualTo(0.2f).Within(1e-5f));
        }

        [Test]
        public void OutsideTheSquareTheNearestEdgeHolds()
        {
            var t = Small();
            Assert.That(t.HeightAt(-50f, -50f), Is.EqualTo(0f));
            Assert.That(t.HeightAt(50f, 50f), Is.EqualTo(8f));
            Assert.That(t.HeightAt(50f, 0f), Is.EqualTo(5f));
        }

        [Test]
        public void TheServersAssetBytesDecode()
        {
            // Heights 2..10 m, the raw values a ramp along x.
            var data = Asset(3, 2f, 10f, (i, _) => (ushort)(i * 65535 / 2));
            Assert.That(TerrainMap.TryDecode(data, 4f, out var t, out string error), Is.True, error);
            Assert.That(t.Samples, Is.EqualTo(3));
            Assert.That(t.Spacing, Is.EqualTo(2f));
            Assert.That(t.Sample(0, 1), Is.EqualTo(2f).Within(1e-4f));
            Assert.That(t.Sample(2, 1), Is.EqualTo(10f).Within(1e-4f));
            Assert.That(t.HeightAt(1f, 0.3f), Is.EqualTo(8f).Within(1e-3f));
            Assert.That(t.Range().Low, Is.EqualTo(2f).Within(1e-4f));
        }

        [Test]
        public void BadAssetBytesAreRefused()
        {
            var good = Asset(3, 0f, 8f, (i, j) => 0);
            Assert.That(TerrainMap.TryDecode(null, 4f, out _, out _), Is.False);
            Assert.That(TerrainMap.TryDecode(new byte[] { 1, 2, 3 }, 4f, out _, out _), Is.False);
            var shortOne = new byte[good.Length - 1];
            Array.Copy(good, shortOne, shortOne.Length);
            Assert.That(TerrainMap.TryDecode(shortOne, 4f, out _, out _), Is.False, "short");
            var version = (byte[])good.Clone();
            version[4] = 9;
            Assert.That(TerrainMap.TryDecode(version, 4f, out _, out _), Is.False, "unknown version");
            var order = Asset(3, 8f, 0f, (i, j) => 0);
            Assert.That(TerrainMap.TryDecode(order, 4f, out _, out _), Is.False, "lowest above highest");
            Assert.That(TerrainMap.TryDecode(good, 0f, out _, out _), Is.False, "no ground size");
        }

        [Test]
        public void ChunksCoverTheMapWithUpFacingTrianglesOnTheSurface()
        {
            // 130 samples: 129 cells a side, so chunks of 64, 64 and 1 cells.
            int n = 130;
            var h = new float[n * n];
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                    h[j * n + i] = Mathf.Sin(i * 0.2f) * 3f + Mathf.Cos(j * 0.15f) * 2f;
            var map = new TerrainMap(n, 129f, h);
            var meshes = TerrainMesh.Build(map);
            try
            {
                Assert.That(meshes.Count, Is.EqualTo(9));
                int cells = 0;
                foreach (var mesh in meshes)
                {
                    var v = mesh.vertices;
                    var tris = mesh.triangles;
                    cells += tris.Length / 6;
                    foreach (var p in v)
                        Assert.That(p.y, Is.EqualTo(map.HeightAt(p.x, p.z)).Within(1e-4f), "vertices lie on the surface");
                    for (int k = 0; k < tris.Length; k += 3)
                    {
                        Vector3 a = v[tris[k]], b = v[tris[k + 1]], c = v[tris[k + 2]];
                        Assert.That(Vector3.Cross(b - a, c - a).y, Is.GreaterThan(0f), "faces up");
                        // The middle of each triangle is on the server's surface too.
                        var m = (a + b + c) / 3f;
                        Assert.That(m.y, Is.EqualTo(map.HeightAt(m.x, m.z)).Within(1e-3f), "split along the same diagonal");
                    }
                    foreach (var normal in mesh.normals) Assert.That(normal.y, Is.GreaterThan(0f));
                }
                Assert.That(cells, Is.EqualTo(129 * 129));
            }
            finally
            {
                foreach (var m in meshes) UnityEngine.Object.DestroyImmediate(m);
            }
        }

        [Test]
        public void TheEnvironmentWalksOnTheTerrainAndKeepsTheSeaPlane()
        {
            var root = new GameObject("TerrainEnvRoot");
            var env = new WorldEnvironment(root.transform);
            try
            {
                env.Apply(new EnvironmentSettings { GroundSize = 64f, Ground = "grass", TimeOfDay = 12f });
                var ramp = new float[65 * 65];
                for (int k = 0; k < ramp.Length; k++) ramp[k] = (k % 65) * 0.25f; // 0.25 m up per metre of x
                var map = new TerrainMap(65, 64f, ramp);
                env.SetTerrain(map);
                Physics.SyncTransforms();
                Assert.That(env.Ground.GetComponent<BoxCollider>().enabled, Is.False, "the flat plane is not walked on");
                Assert.That(env.Ground.GetComponent<MeshRenderer>().enabled, Is.False, "nor drawn on grass");
                Assert.That(Physics.Raycast(new Vector3(10f, 50f, 3f), Vector3.down, out var hit, 100f), Is.True);
                Assert.That(hit.point.y, Is.EqualTo(map.HeightAt(10f, 3f)).Within(1e-3f));
                Assert.That(env.IsGround(hit.collider), Is.True);
                Assert.That(env.GroundHeightAt(10f, 3f), Is.EqualTo(map.HeightAt(10f, 3f)));

                // The sea: the plane is drawn as its see-through surface, without a collider; the terrain is the
                // sea bed, sand tinted with depth.
                env.Apply(new EnvironmentSettings { GroundSize = 64f, Ground = "water", TimeOfDay = 12f });
                var plane = env.Ground.GetComponent<MeshRenderer>();
                Assert.That(plane.enabled, Is.True);
                Assert.That(env.Ground.GetComponent<BoxCollider>().enabled, Is.False);
                Assert.That(plane.sharedMaterial, Is.SameAs(Resources.Load<Material>(WorldEnvironment.SeaMaterialPath)));
                Assert.That(plane.sharedMaterial.renderQueue, Is.GreaterThanOrEqualTo(3000), "drawn after the sea bed");
                Assert.That(plane.sharedMaterial.GetFloat("_Alpha"), Is.LessThan(1f), "see-through");
                Assert.That(plane.sharedMaterial.GetFloat("_ZWrite"), Is.EqualTo(0f));
                var chunk = env.TerrainRoot.GetComponentInChildren<MeshRenderer>();
                Assert.That(chunk.sharedMaterial, Is.SameAs(Resources.Load<Material>(WorldEnvironment.SeaBedMaterialPath)));
                Assert.That(chunk.sharedMaterial.GetFloat("_SeaDepth"), Is.GreaterThan(0f), "tinted with depth");
                Assert.That(chunk.sharedMaterial.shader.name, Is.EqualTo(WorldEnvironment.GroundShaderName));

                env.SetTerrain(null);
                Assert.That(env.TerrainRoot, Is.Null);
                Assert.That(env.Ground.GetComponent<BoxCollider>().enabled, Is.True, "flat again");
                Assert.That(plane.sharedMaterial, Is.SameAs(Resources.Load<Material>(WorldEnvironment.GroundMaterialPathFor("water"))),
                    "the flat sea is the ground itself, opaque");
                Assert.That(env.GroundHeightAt(10f, 3f), Is.EqualTo(0f));
            }
            finally
            {
                env.Clear();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void TheBorderFollowsTheSurfaceExactly()
        {
            int n = 33;
            var h = new float[n * n];
            for (int k = 0; k < h.Length; k++) h[k] = Mathf.Sin((k % n) * 0.7f) * 2f + Mathf.Cos((k / n) * 0.9f) * 3f;
            var map = new TerrainMap(n, 32f, h);
            foreach (var (from, to) in new[]
            {
                (new Vector3(-16f, 0f, -10.3f), new Vector3(16f, 0f, -10.3f)),
                (new Vector3(7.4f, 0f, -16f), new Vector3(7.4f, 0f, 16f)),
                (new Vector3(-20f, 0f, 20f), new Vector3(20f, 0f, 20f)), // partly outside the map
            })
            {
                var ts = TerrainMesh.Breaks(map, from, to);
                Assert.That(ts[0], Is.EqualTo(0f));
                Assert.That(ts[ts.Count - 1], Is.EqualTo(1f));
                // Between two breaks the surface is straight: its height half way is the mean of the ends'.
                for (int k = 0; k + 1 < ts.Count; k++)
                {
                    Vector3 a = Vector3.Lerp(from, to, ts[k]), b = Vector3.Lerp(from, to, ts[k + 1]), m = (a + b) * 0.5f;
                    float mean = (map.HeightAt(a.x, a.z) + map.HeightAt(b.x, b.z)) * 0.5f;
                    Assert.That(map.HeightAt(m.x, m.z), Is.EqualTo(mean).Within(1e-3f), $"straight between breaks {k} and {k + 1}");
                }
                var ribbon = TerrainMesh.Ribbon(map, from, to, 0.12f, 0.02f, 0.04f);
                try
                {
                    foreach (var v in ribbon.vertices)
                        Assert.That(v.y, Is.GreaterThanOrEqualTo(map.HeightAt(v.x, v.z) + 0.02f - 1e-4f), "never under the ground");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(ribbon);
                }
            }
        }

        [Test]
        public void OnTerrainTheBorderIsDrawnOnTheGround()
        {
            var root = new GameObject("BorderEnvRoot");
            var env = new WorldEnvironment(root.transform);
            try
            {
                env.Apply(new EnvironmentSettings
                {
                    GroundSize = 64f, Ground = "grass", TimeOfDay = 12f,
                    BoundsMin = new Vector3(-20f, -10f, -20f), BoundsMax = new Vector3(20f, 50f, 20f),
                });
                var h = new float[65 * 65];
                for (int k = 0; k < h.Length; k++) h[k] = (k % 65) * 0.2f;
                env.SetTerrain(new TerrainMap(65, 64f, h));
                var strips = env.BoundsMarkers.GetComponentsInChildren<MeshFilter>();
                Assert.That(strips.Length, Is.EqualTo(4));
                foreach (var f in strips)
                {
                    Assert.That(f.sharedMesh.name, Is.EqualTo("Border"));
                    foreach (var v in f.sharedMesh.vertices)
                        Assert.That(v.y, Is.EqualTo(env.GroundHeightAt(v.x, v.z) + 0.02f).Within(0.05f), "on the slope, not through it");
                }
                env.SetTerrain(null);
                Assert.That(env.BoundsMarkers.GetComponentsInChildren<MeshFilter>()[0].sharedMesh.name, Is.Not.EqualTo("Border"), "flat bars again");
            }
            finally
            {
                env.Clear();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
