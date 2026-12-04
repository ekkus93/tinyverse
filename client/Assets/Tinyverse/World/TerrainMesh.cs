using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Meshes of a <see cref="TerrainMap"/>, in square chunks of at most <see cref="ChunkCells"/> cells a side (so
    /// each has few enough vertices, and is culled and collided with on its own). The triangles are the map's own:
    /// each cell split along the diagonal from sample (i, j) to (i+1, j+1), facing up. Normals come from the whole
    /// map, so neighbouring chunks meet without a seam in the light.
    /// </summary>
    public static class TerrainMesh
    {
        public const int ChunkCells = 64;

        /// <summary>The chunk meshes, row by row along x, rows in order of z.</summary>
        public static List<Mesh> Build(TerrainMap map)
        {
            var meshes = new List<Mesh>();
            int cells = map.Samples - 1;
            for (int j0 = 0; j0 < cells; j0 += ChunkCells)
                for (int i0 = 0; i0 < cells; i0 += ChunkCells)
                    meshes.Add(Chunk(map, i0, j0, Mathf.Min(ChunkCells, cells - i0), Mathf.Min(ChunkCells, cells - j0)));
            return meshes;
        }

        static Mesh Chunk(TerrainMap map, int i0, int j0, int wide, int deep)
        {
            int columns = wide + 1, rows = deep + 1;
            var vertices = new Vector3[columns * rows];
            var normals = new Vector3[vertices.Length];
            var uvs = new Vector2[vertices.Length];
            for (int b = 0; b < rows; b++)
                for (int a = 0; a < columns; a++)
                {
                    int k = b * columns + a;
                    var p = map.Point(i0 + a, j0 + b);
                    vertices[k] = p;
                    normals[k] = Normal(map, i0 + a, j0 + b);
                    uvs[k] = new Vector2(p.x, p.z);
                }
            var triangles = new int[wide * deep * 6];
            int t = 0;
            for (int b = 0; b < deep; b++)
                for (int a = 0; a < wide; a++)
                {
                    int v00 = b * columns + a, v10 = v00 + 1, v01 = v00 + columns, v11 = v01 + 1;
                    // Clockwise seen from above: (i,j) (i+1,j+1) (i+1,j), then (i,j) (i,j+1) (i+1,j+1).
                    triangles[t++] = v00; triangles[t++] = v11; triangles[t++] = v10;
                    triangles[t++] = v00; triangles[t++] = v01; triangles[t++] = v11;
                }
            var mesh = new Mesh { name = $"Terrain {i0},{j0}" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>The surface normal at sample (i, j), from its neighbours' heights (one-sided at the edges).</summary>
        public static Vector3 Normal(TerrainMap map, int i, int j)
        {
            int last = map.Samples - 1;
            int il = Mathf.Max(i - 1, 0), ir = Mathf.Min(i + 1, last);
            int jd = Mathf.Max(j - 1, 0), ju = Mathf.Min(j + 1, last);
            float s = map.Spacing;
            float dx = (map.Sample(ir, j) - map.Sample(il, j)) / ((ir - il) * s);
            float dz = (map.Sample(i, ju) - map.Sample(i, jd)) / ((ju - jd) * s);
            return new Vector3(-dx, 1f, -dz).normalized;
        }

        /// <summary>
        /// Where the straight line from <paramref name="from"/> to <paramref name="to"/> (x and z) crosses from one of
        /// the map's flat triangles into another, as fractions 0..1 along it, with both ends: between two of them the
        /// surface under the line is straight, so a line through these points lies exactly on it.
        /// </summary>
        public static List<float> Breaks(TerrainMap map, Vector3 from, Vector3 to)
        {
            float s = map.Spacing, half = map.Size * 0.5f;
            float u0 = (from.x + half) / s, v0 = (from.z + half) / s;
            float du = (to.x - from.x) / s, dv = (to.z - from.z) / s;
            var ts = new List<float> { 0f, 1f };
            // Grid lines across x and z, and the diagonals u - v = k. (Outside the map the surface is the edge's,
            // which bends only at its grid lines, already among these; the rest are spare points on a straight bit.)
            void Cross(float start, float step)
            {
                if (Mathf.Abs(step) < 1e-9f) return;
                float a = Mathf.Min(start, start + step), b = Mathf.Max(start, start + step);
                for (float k = Mathf.Ceil(a); k <= b; k++)
                {
                    float t = (k - start) / step;
                    if (t > 0f && t < 1f) ts.Add(t);
                }
            }
            Cross(u0, du);
            Cross(v0, dv);
            Cross(u0 - v0, du - dv);
            ts.Sort();
            var unique = new List<float>();
            foreach (float t in ts)
                if (unique.Count == 0 || t - unique[unique.Count - 1] > 1e-5f) unique.Add(t);
            return unique;
        }

        /// <summary>
        /// A strip <paramref name="width"/> wide that follows the surface along a straight line, each corner of its
        /// underside <paramref name="lift"/> above the ground there and its top <paramref name="height"/> above that:
        /// the world's border drawn on the terrain. Both faces of every quad are drawn.
        /// </summary>
        public static Mesh Ribbon(TerrainMap map, Vector3 from, Vector3 to, float width, float lift, float height)
        {
            var ts = Breaks(map, from, to);
            var along = new Vector3(to.x - from.x, 0f, to.z - from.z).normalized;
            var side = new Vector3(along.z, 0f, -along.x) * (width * 0.5f);
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            foreach (float t in ts)
            {
                var p = Vector3.Lerp(from, to, t);
                Vector3 left = p - side, right = p + side;
                left.y = map.HeightAt(left.x, left.z) + lift;
                right.y = map.HeightAt(right.x, right.z) + lift;
                // Four corners: bottom left, top left, top right, bottom right.
                vertices.Add(left); vertices.Add(left + Vector3.up * height);
                vertices.Add(right + Vector3.up * height); vertices.Add(right);
                normals.Add(-side.normalized); normals.Add(Vector3.up); normals.Add(Vector3.up); normals.Add(side.normalized);
            }
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                int a = k * 4, b = a + 4;
                // The left side, the top and the right side, each a quad between this point and the next.
                Quad(a + 0, a + 1, b + 1, b + 0);
                Quad(a + 1, a + 2, b + 2, b + 1);
                Quad(a + 2, a + 3, b + 3, b + 2);
            }
            void Quad(int p0, int p1, int p2, int p3)
            {
                triangles.Add(p0); triangles.Add(p1); triangles.Add(p2);
                triangles.Add(p0); triangles.Add(p2); triangles.Add(p3);
                triangles.Add(p0); triangles.Add(p2); triangles.Add(p1);
                triangles.Add(p0); triangles.Add(p3); triangles.Add(p2);
            }
            var mesh = new Mesh { name = "Border" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
