using System;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// A world's terrain (SPEC 23.1): a square grid of heights over the ground square, centred on the origin.
    /// Sample (i, j) is at x = -size/2 + i*s, z = -size/2 + j*s, with s = size/(n-1). Each cell is two triangles
    /// split along the diagonal from (i, j) to (i+1, j+1); <see cref="HeightAt"/> is that surface's height, the same
    /// as the server's, so avatars stand where the server says they stand.
    /// </summary>
    public sealed class TerrainMap
    {
        public const int MinSamples = 2, MaxSamples = 513;
        const int Header = 16;
        static readonly byte[] Magic = { (byte)'T', (byte)'V', (byte)'T', (byte)'R' };

        /// <summary>Samples per side.</summary>
        public int Samples { get; }
        /// <summary>Side of the square it covers, metres.</summary>
        public float Size { get; }
        readonly float[] heights;

        public TerrainMap(int samples, float size, float[] heights)
        {
            if (samples < MinSamples || samples > MaxSamples) throw new ArgumentOutOfRangeException(nameof(samples));
            if (heights == null || heights.Length != samples * samples) throw new ArgumentException("one height per sample", nameof(heights));
            if (!(size > 0f) || float.IsInfinity(size)) throw new ArgumentOutOfRangeException(nameof(size));
            Samples = samples;
            Size = size;
            this.heights = heights;
        }

        /// <summary>Distance between neighbouring samples, metres.</summary>
        public float Spacing => Size / (Samples - 1);

        /// <summary>The height of sample (i, j): i along x, j along z.</summary>
        public float Sample(int i, int j) => heights[j * Samples + i];

        /// <summary>The position of sample (i, j) on the surface.</summary>
        public Vector3 Point(int i, int j) =>
            new Vector3(-Size * 0.5f + i * Spacing, Sample(i, j), -Size * 0.5f + j * Spacing);

        /// <summary>The lowest and highest heights.</summary>
        public (float Low, float High) Range()
        {
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            foreach (float h in heights)
            {
                if (h < low) low = h;
                if (h > high) high = h;
            }
            return (low, high);
        }

        /// <summary>The surface's height at (x, z); outside the square, the nearest edge's.</summary>
        public float HeightAt(float x, float z)
        {
            float s = Spacing;
            float last = Samples - 1;
            float u = Mathf.Clamp((x + Size * 0.5f) / s, 0f, last);
            float v = Mathf.Clamp((z + Size * 0.5f) / s, 0f, last);
            int i = Mathf.Min((int)Mathf.Floor(u), Samples - 2);
            int j = Mathf.Min((int)Mathf.Floor(v), Samples - 2);
            float fu = u - i, fv = v - j;
            float h00 = Sample(i, j), h11 = Sample(i + 1, j + 1);
            if (fu >= fv)
            {
                float h10 = Sample(i + 1, j);
                return h00 + (h10 - h00) * fu + (h11 - h10) * fv;
            }
            float h01 = Sample(i, j + 1);
            return h00 + (h01 - h00) * fv + (h11 - h01) * fu;
        }

        /// <summary>
        /// Reads a terrain asset (SPEC 23.1: "TVTR", version 1, samples per side, lowest and highest height, then the
        /// heights as u16, little-endian) laid over a ground square of side <paramref name="size"/>.
        /// </summary>
        public static bool TryDecode(byte[] data, float size, out TerrainMap map, out string error)
        {
            map = null;
            if (data == null || data.Length < Header || data[0] != Magic[0] || data[1] != Magic[1] || data[2] != Magic[2] || data[3] != Magic[3])
            {
                error = "not a terrain asset";
                return false;
            }
            int version = BitConverter.ToUInt16(Le(data, 4, 2), 0);
            if (version != 1)
            {
                error = $"terrain format version {version} is not known";
                return false;
            }
            int n = BitConverter.ToUInt16(Le(data, 6, 2), 0);
            float low = BitConverter.ToSingle(Le(data, 8, 4), 0), high = BitConverter.ToSingle(Le(data, 12, 4), 0);
            if (n < MinSamples || n > MaxSamples || data.Length != Header + n * n * 2)
            {
                error = $"a terrain of {n} by {n} does not fit {data.Length} bytes";
                return false;
            }
            if (float.IsNaN(low) || float.IsInfinity(low) || float.IsNaN(high) || float.IsInfinity(high) || high < low || !(size > 0f))
            {
                error = "the terrain's heights or size are not usable";
                return false;
            }
            var heights = new float[n * n];
            for (int k = 0; k < heights.Length; k++)
            {
                int raw = data[Header + 2 * k] | (data[Header + 2 * k + 1] << 8);
                heights[k] = low + (high - low) * raw / 65535f;
            }
            map = new TerrainMap(n, size, heights);
            error = null;
            return true;
        }

        /// <summary>The bytes at [offset, offset+count) in machine order, read as little-endian.</summary>
        static byte[] Le(byte[] data, int offset, int count)
        {
            var b = new byte[count];
            Array.Copy(data, offset, b, 0, count);
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            return b;
        }
    }
}
