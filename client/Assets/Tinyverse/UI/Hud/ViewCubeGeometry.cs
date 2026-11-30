using UnityEngine;

namespace Tinyverse.UI
{
    /// <summary>One face of the view cube: outward normal, the face's right and down axes seen from outside, label.</summary>
    public readonly struct ViewCubeFace
    {
        public readonly Vector3 Normal, Right, Down;
        public readonly string Label;

        public ViewCubeFace(Vector3 normal, Vector3 right, Vector3 down, string label)
        {
            Normal = normal;
            Right = right;
            Down = down;
            Label = label;
        }
    }

    /// <summary>
    /// The geometry of the view cube (SPEC 20.2), free of Unity UI: an axis-aligned cube of half-size 1 seen by an
    /// orthographic camera with the world camera's heading and tilt, projected to element pixels (y down). Each face
    /// is split three by three: the middle picks the face, the bands along the rims pick the edge to the next face,
    /// the corner cells pick the corner. A pick is the world direction to look from: the sum of the faces' normals.
    /// </summary>
    public static class ViewCubeGeometry
    {
        /// <summary>Width of the edge and corner bands, as a fraction of a face's side.</summary>
        public const float EdgeBand = 0.22f;

        /// <summary>The faces: Top, the four compass sides (north is +Z, east +X), and the unlabelled underside.</summary>
        public static readonly ViewCubeFace[] Faces =
        {
            new ViewCubeFace(Vector3.up, Vector3.right, Vector3.back, "Top"),
            new ViewCubeFace(Vector3.forward, Vector3.left, Vector3.down, "N"),
            new ViewCubeFace(Vector3.right, Vector3.forward, Vector3.down, "E"),
            new ViewCubeFace(Vector3.back, Vector3.right, Vector3.down, "S"),
            new ViewCubeFace(Vector3.left, Vector3.back, Vector3.down, "W"),
            new ViewCubeFace(Vector3.down, Vector3.right, Vector3.forward, ""),
        };

        /// <summary>The rotation of a camera with this heading and downward tilt (degrees), as the orbit camera's.</summary>
        public static Quaternion ViewRotation(float yaw, float pitch) => Quaternion.Euler(pitch, yaw, 0f);

        /// <summary>A world direction in camera space (x right, y up, z away from the viewer).</summary>
        public static Vector3 ToView(Quaternion view, Vector3 world) => Quaternion.Inverse(view) * world;

        /// <summary>A world vector projected to element pixels (y down), <paramref name="scale"/> pixels per unit.</summary>
        public static Vector2 Project(Quaternion view, Vector3 world, float scale)
        {
            var c = ToView(view, world);
            return new Vector2(c.x, -c.y) * scale;
        }

        /// <summary>How squarely a face looks at the viewer: 1 head on, 0 edge on, negative facing away.</summary>
        public static float Facing(Quaternion view, Vector3 normal) => -ToView(view, normal).z;

        /// <summary>Pixels per cube unit for an element of <paramref name="size"/> pixels: the cube fits in any turn.</summary>
        public static float ScaleFor(float size) => size * 0.5f / 1.74f;

        /// <summary>
        /// The face under <paramref name="point"/> (element pixels relative to the cube's centre) and the position on
        /// it, each of u (along <see cref="ViewCubeFace.Right"/>) and v (along <see cref="ViewCubeFace.Down"/>) from -1
        /// to 1. Returns false off the cube.
        /// </summary>
        public static bool Pick(float yaw, float pitch, float scale, Vector2 point, out int face, out Vector2 uv)
        {
            var view = ViewRotation(yaw, pitch);
            for (int f = 0; f < Faces.Length; f++)
            {
                var fc = Faces[f];
                if (Facing(view, fc.Normal) < 0.02f) continue;
                var centre = Project(view, fc.Normal, scale);
                var a = Project(view, fc.Right, scale);
                var b = Project(view, fc.Down, scale);
                float det = a.x * b.y - a.y * b.x;
                if (Mathf.Abs(det) < 1e-4f) continue;
                var d = point - centre;
                float u = (d.x * b.y - d.y * b.x) / det;
                float v = (a.x * d.y - a.y * d.x) / det;
                if (Mathf.Abs(u) <= 1f && Mathf.Abs(v) <= 1f)
                {
                    face = f;
                    uv = new Vector2(u, v);
                    return true;
                }
            }
            face = -1;
            uv = default;
            return false;
        }

        /// <summary>The cell (-1, 0 or 1 along each axis) of a position on a face.</summary>
        public static Vector2Int Cell(Vector2 uv)
        {
            float t = 1f - 2f * EdgeBand;
            int i = uv.x < -t ? -1 : uv.x > t ? 1 : 0;
            int j = uv.y < -t ? -1 : uv.y > t ? 1 : 0;
            return new Vector2Int(i, j);
        }

        /// <summary>The direction to look from for a cell of a face: the face's normal plus those of the neighbours the cell touches.</summary>
        public static Vector3 Direction(int face, Vector2Int cell)
        {
            var f = Faces[face];
            return f.Normal + cell.x * f.Right + cell.y * f.Down;
        }

        /// <summary>The direction under <paramref name="point"/>, or null off the cube.</summary>
        public static Vector3? DirectionAt(float yaw, float pitch, float scale, Vector2 point)
        {
            if (!Pick(yaw, pitch, scale, point, out int face, out var uv)) return null;
            return Direction(face, Cell(uv));
        }

        /// <summary>
        /// The right and down axes to lay a face's label along: the face's own for the sides (their text stands
        /// upright on the world), and for Top whichever quarter turn of them reads most nearly upright on screen, so
        /// "Top" is never upside down.
        /// </summary>
        public static (Vector3 Right, Vector3 Down) LabelAxes(Quaternion view, int face)
        {
            var f = Faces[face];
            if (f.Normal != Vector3.up) return (f.Right, f.Down);
            (Vector3, Vector3) best = (f.Right, f.Down);
            float bestDown = float.NegativeInfinity;
            var r = f.Right;
            var d = f.Down;
            for (int i = 0; i < 4; i++)
            {
                float down = Project(view, d, 1f).y;
                if (down > bestDown + 1e-4f)
                {
                    bestDown = down;
                    best = (r, d);
                }
                // A quarter turn on the face keeps its handedness, so the text is never mirrored.
                var nr = -d;
                d = r;
                r = nr;
            }
            return best;
        }

        /// <summary>
        /// Splits a 2×2 linear map <c>[[m00, m01], [m10, m11]]</c> (y down) into rotate(φ) · scale(sx, sy) ·
        /// rotate(θ), angles in degrees, so text can be laid on a face with two nested UI transforms.
        /// </summary>
        public static (float Phi, Vector2 Scale, float Theta) Decompose(float m00, float m01, float m10, float m11)
        {
            float e = (m00 + m11) * 0.5f, f = (m00 - m11) * 0.5f;
            float g = (m10 + m01) * 0.5f, h = (m10 - m01) * 0.5f;
            float q = Mathf.Sqrt(e * e + h * h), r = Mathf.Sqrt(f * f + g * g);
            float a1 = Mathf.Atan2(g, f), a2 = Mathf.Atan2(h, e);
            float theta = (a2 - a1) * 0.5f, phi = (a2 + a1) * 0.5f;
            return (phi * Mathf.Rad2Deg, new Vector2(q + r, q - r), theta * Mathf.Rad2Deg);
        }
    }

    /// <summary>
    /// Tells a click on the view cube from a drag: a press that moves less than <see cref="Slop"/> pixels before it is
    /// released is a click; once it has moved further it is a drag, and its release is not a click.
    /// </summary>
    public sealed class ViewCubeGesture
    {
        /// <summary>Movement, in pixels, after which a press becomes a drag.</summary>
        public float Slop = 4f;

        Vector2 start;

        public bool IsDown { get; private set; }
        public bool IsDragging { get; private set; }

        public void Down(Vector2 position)
        {
            IsDown = true;
            IsDragging = false;
            start = position;
        }

        /// <summary>The pointer moved by <paramref name="delta"/> to <paramref name="position"/>; returns the movement to orbit by (zero until it is a drag).</summary>
        public Vector2 Move(Vector2 position, Vector2 delta)
        {
            if (!IsDown) return Vector2.zero;
            if (!IsDragging)
            {
                if ((position - start).sqrMagnitude < Slop * Slop) return Vector2.zero;
                IsDragging = true;
                // The movement so far counts, so the view does not lag the pointer.
                return position - start;
            }
            return delta;
        }

        /// <summary>The press ended; returns true when it was a click.</summary>
        public bool Up()
        {
            bool click = IsDown && !IsDragging;
            IsDown = false;
            IsDragging = false;
            return click;
        }

        /// <summary>The press was lost (pointer capture taken away): neither a click nor more drag.</summary>
        public void Cancel()
        {
            IsDown = false;
            IsDragging = false;
        }
    }
}
