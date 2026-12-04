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
    }
}
