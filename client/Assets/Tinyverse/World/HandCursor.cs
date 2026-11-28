using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// A pointing-hand cursor drawn in code (no imported image): a white hand with a dark outline, the index
    /// finger up, anti-aliased by supersampling a few rounded shapes. Created once and kept.
    /// </summary>
    public static class HandCursor
    {
        /// <summary>Side of the cursor texture in pixels (the usual hardware cursor size).</summary>
        public const int Size = 32;

        // The design, in a 32 x 32 grid with y down (as cursor hotspots are given).
        const float IndexX = 12f, IndexTop = 3.2f, IndexR = 2.6f;
        const float Outline = 1.4f;

        static Texture2D texture;

        /// <summary>The tip of the index finger, in pixels from the texture's top-left corner.</summary>
        public static Vector2 Hotspot => new Vector2(IndexX, IndexTop - IndexR + 0.6f);

        /// <summary>The shared cursor texture (RGBA32, readable, no mipmaps). Never destroy it.</summary>
        public static Texture2D Texture
        {
            get
            {
                if (texture == null) texture = Create(Size);
                return texture;
            }
        }

        /// <summary>Draws the hand at <paramref name="size"/> pixels square (the design scales with it).</summary>
        public static Texture2D Create(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false)
            {
                name = "HandCursor",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            var px = new Color32[size * size];
            float k = 32f / size;
            const int ss = 4;
            var fill = new Color(1f, 1f, 1f, 1f);
            var ink = new Color(0.06f, 0.06f, 0.08f, 1f);
            for (int py = 0; py < size; py++)
            {
                for (int pxi = 0; pxi < size; pxi++)
                {
                    float body = 0f, edge = 0f;
                    for (int sy = 0; sy < ss; sy++)
                    {
                        for (int sx = 0; sx < ss; sx++)
                        {
                            float x = (pxi + (sx + 0.5f) / ss) * k;
                            float y = (py + (sy + 0.5f) / ss) * k;
                            float d = Distance(x, y, out bool crease);
                            if (d < 0f && !crease) body += 1f;
                            else if (d < Outline || (d < 0f && crease)) edge += 1f;
                        }
                    }
                    body /= ss * ss;
                    edge /= ss * ss;
                    float a = body + edge;
                    Color c = a > 0f ? Color.Lerp(ink, fill, body / a) : Color.clear;
                    c.a = Mathf.Clamp01(a);
                    // Texture rows run bottom-up; the design runs top-down.
                    px[(size - 1 - py) * size + pxi] = c;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            return tex;
        }

        // Signed distance to the hand's silhouette (negative inside), plus whether the point lies on one of the
        // creases between the curled fingers, drawn in the outline colour.
        static float Distance(float x, float y, out bool crease)
        {
            float index = Capsule(x, y, IndexX, IndexTop, IndexX, 17f, IndexR);
            float middle = Capsule(x, y, 16.6f, 11.6f, 16.6f, 18f, 2.3f);
            float ring = Capsule(x, y, 20.8f, 13f, 20.8f, 19f, 2.2f);
            float pinky = Capsule(x, y, 24.6f, 15.2f, 24.6f, 20f, 2f);
            float palm = RoundBox(x, y, 9.4f, 16f, 26.6f, 28.6f, 3.6f);
            float thumb = Capsule(x, y, 10.5f, 22.5f, 5.6f, 16.8f, 2.3f);
            float d = Mathf.Min(Mathf.Min(index, middle), Mathf.Min(Mathf.Min(ring, pinky), Mathf.Min(palm, thumb)));
            // Creases: the left edge of each curled finger and the index finger's right edge, above the palm's top.
            crease = y < 18.5f && ((Mathf.Abs(middle) < 0.55f && x < 16.6f || Mathf.Abs(ring) < 0.55f && x < 20.8f || Mathf.Abs(pinky) < 0.55f && x < 24.6f)
                                   && index > 0.3f
                                   || Mathf.Abs(index) < 0.55f && x > IndexX && y > 8.5f);
            return d;
        }

        static float Capsule(float x, float y, float ax, float ay, float bx, float by, float r)
        {
            float pax = x - ax, pay = y - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        static float RoundBox(float x, float y, float x0, float y0, float x1, float y1, float r)
        {
            float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f;
            float hx = (x1 - x0) * 0.5f - r, hy = (y1 - y0) * 0.5f - r;
            float qx = Mathf.Abs(x - cx) - hx, qy = Mathf.Abs(y - cy) - hy;
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }
    }
}
