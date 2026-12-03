using System.Collections.Generic;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>One label for <see cref="FloatingTextDeclutter"/>: where it would be, and what it was last time.</summary>
    public struct DeclutterLabel
    {
        /// <summary>Candidate <see cref="Previous"/> for a label hidden last time.</summary>
        public const int WasHidden = -1;

        /// <summary>Candidate <see cref="Previous"/> for a label not shown last time (it takes its place at once).</summary>
        public const int WasNew = -2;

        /// <summary>The label's plate on screen where its object puts it, pixels (y up).</summary>
        public Rect Rect;

        /// <summary>The placement chosen last time (a candidate index), or <see cref="WasHidden"/> or <see cref="WasNew"/>.</summary>
        public int Previous;

        /// <summary>Size of the marker drawn for it while hidden, pixels; zero for none.</summary>
        public Vector2 MarkerSize;

        /// <summary>Where its marker was drawn last time (see <see cref="DeclutterPlacement.MarkerCandidate"/>), or -1.</summary>
        public int MarkerPrevious;

        public DeclutterLabel(Rect rect, int previous = WasNew, Vector2 markerSize = default, int markerPrevious = -1)
        {
            Rect = rect;
            Previous = previous;
            MarkerSize = markerSize;
            MarkerPrevious = markerPrevious;
        }
    }

    /// <summary>Where <see cref="FloatingTextDeclutter"/> put a label.</summary>
    public struct DeclutterPlacement
    {
        /// <summary>The candidate used (see <see cref="FloatingTextDeclutter.CandidateCount"/>), or -1 when hidden.</summary>
        public int Candidate;

        /// <summary>How far the label moves from where its object puts it, pixels (x right, y up).</summary>
        public Vector2 Offset;

        /// <summary>Its size relative to normal (smaller when crowded), about its bottom centre.</summary>
        public float Scale;

        /// <summary>For a hidden label: whether its marker is drawn.</summary>
        public bool Marker;

        /// <summary>Where the marker went: 0 on the spot, 1 just right of the label's place, 2 just left; -1 none.</summary>
        public int MarkerCandidate;

        /// <summary>How far the marker moved from the label's foot to clear the labels around it, pixels (x right, y up).</summary>
        public Vector2 MarkerOffset;

        public bool Hidden => Candidate < 0;
    }

    /// <summary>
    /// Keeps floating text from piling up. Labels are taken in the order given (the caller puts the ones that matter
    /// most first, then nearest first); each takes the cheapest free place among a few candidates: where its object
    /// puts it, lifted (up to <c>maxLift</c> of its height), slid sideways (up to <c>maxSide</c> of its width), and
    /// all of these again a little smaller (<c>crowdScale</c>). A label that fits nowhere is hidden, and a small
    /// marker is left where it would be if there is room for that, so the viewer knows something is there. To stay
    /// calm, a label keeps last time's candidate unless another is clearly better, and a hidden label needs
    /// <see cref="ShowAgainMargin"/> more room to come back. Pure and allocation-free (the caller passes the lists),
    /// so it is tested without rendering.
    /// </summary>
    public static class FloatingTextDeclutter
    {
        /// <summary>Gap kept between labels, pixels.</summary>
        public const float GapPixels = 2f;

        /// <summary>Extra clearance a label needs to move to a new place or to show again, pixels (no flicker at the edge).</summary>
        public const float ShowAgainMargin = 4f;

        /// <summary>How much cheaper (in label heights) another candidate must be before a label leaves its place.</summary>
        public const float StayBonus = 0.6f;

        /// <summary>Cost of the smaller size, in label heights, so a label moves before it shrinks.</summary>
        public const float ShrinkCost = 1.25f;

        /// <summary>Cost of sliding sideways per pixel, relative to lifting, so a label prefers to go up.</summary>
        public const float SideCost = 1.2f;

        // Sideways steps as fractions of maxSide: centred, half way, all the way, both sides.
        static readonly float[] Sides = { 0f, 0.3f, -0.3f, 0.6f, -0.6f, 1f, -1f };

        /// <summary>Number of candidate places (sideways steps times the two sizes).</summary>
        public static int CandidateCount => 3 * Sides.Length;

        /// <summary>Sideways step (fraction of maxSide) and the size tier (0 normal, 1 smaller, 2 smallest), for a candidate.</summary>
        public static (float Side, int Tier) Candidate(int index) => (Sides[index % Sides.Length], index / Sides.Length);

        /// <summary>
        /// Places <paramref name="labels"/> in order into <paramref name="result"/>. <paramref name="placed"/> is
        /// scratch space. With <paramref name="maxSide"/> 0 and <paramref name="crowdScale"/> 1 labels only go up.
        /// </summary>
        public static void Resolve(IReadOnlyList<DeclutterLabel> labels, float maxLift, float maxSide, float crowdScale,
            List<DeclutterPlacement> result, List<Rect> placed, float gap = GapPixels, float smallestScale = 1f)
        {
            result.Clear();
            placed.Clear();
            maxLift = Mathf.Max(0f, maxLift);
            maxSide = Mathf.Max(0f, maxSide);
            crowdScale = Mathf.Clamp(crowdScale, 0.1f, 1f);
            smallestScale = Mathf.Clamp(smallestScale, 0.1f, 1f);
            int n = CandidateCount;
            for (int i = 0; i < labels.Count; i++)
            {
                var item = labels[i];
                var r = item.Rect;
                float w = r.width, h = r.height;
                int prev = item.Previous;
                bool fresh = prev == DeclutterLabel.WasNew;
                int best = -1;
                float bestCost = float.PositiveInfinity, bestLift = 0f;
                Rect bestRect = default;
                for (int c = 0; c < n; c++)
                {
                    var (side, tier) = Candidate(c);
                    if (side != 0f && maxSide <= 0f) continue;
                    if (tier == 1 && crowdScale >= 0.999f) continue;
                    if (tier == 2 && smallestScale >= crowdScale - 0.01f) continue;
                    float s = tier == 0 ? 1f : tier == 1 ? crowdScale : smallestScale;
                    float dx = side * maxSide * w;
                    float baseCost = Mathf.Abs(dx) * SideCost + (tier == 0 ? 0f : tier == 1 ? ShrinkCost * h : 2f * ShrinkCost * h);
                    float bonus = c == prev ? StayBonus * h : 0f;
                    if (baseCost - bonus >= bestCost) continue;
                    var cr = new Rect(r.center.x - 0.5f * w * s + dx, r.y, w * s, h * s);
                    float clear = gap + (fresh || c == prev ? 0f : ShowAgainMargin);
                    if (!Lift(cr, clear, maxLift * h * s, placed, out float lift)) continue;
                    float cost = baseCost + lift - bonus;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        best = c;
                        bestLift = lift;
                        bestRect = cr;
                    }
                }
                if (best < 0)
                {
                    result.Add(new DeclutterPlacement { Candidate = -1, Scale = 1f, MarkerCandidate = -1 });
                    continue;
                }
                var (bs, btier) = Candidate(best);
                bestRect.y += bestLift;
                placed.Add(bestRect);
                result.Add(new DeclutterPlacement
                {
                    Candidate = best,
                    Offset = new Vector2(bs * maxSide * w, bestLift),
                    Scale = btier == 0 ? 1f : btier == 1 ? crowdScale : smallestScale,
                    MarkerCandidate = -1,
                });
            }

            // Markers for the hidden ones, where there is room for them, after every label has its place: on the spot
            // (lifted if need be), else just beside where the label would be (the end of the label in front of it).
            for (int i = 0; i < labels.Count; i++)
            {
                var p = result[i];
                var item = labels[i];
                if (!p.Hidden || item.MarkerSize.x <= 0f || item.MarkerSize.y <= 0f) continue;
                var r = item.Rect;
                var size = item.MarkerSize;
                int prev = item.MarkerPrevious;
                for (int t = -1; t < 3; t++)
                {
                    int c = t < 0 ? prev : t;
                    if (c < 0 || (t >= 0 && c == prev)) continue;
                    float clear = gap + (c == prev ? 0f : ShowAgainMargin);
                    float dx = 0f, lift = 0f;
                    var m = new Rect(r.center.x - 0.5f * size.x, r.y, size.x, size.y);
                    if (c == 0)
                    {
                        if (!Lift(m, clear, maxLift * r.height, placed, out lift)) continue;
                    }
                    else
                    {
                        // Beside: from the label's own end outwards, past whatever label is in the way, not too far.
                        float dir = c == 1 ? 1f : -1f;
                        float start = dir * (0.5f * (r.width + size.x) + gap);
                        if (!Slide(m, start, dir, clear, 0.5f * r.width, placed, out dx)) continue;
                    }
                    m.x += dx;
                    m.y += lift;
                    placed.Add(m);
                    p.Marker = true;
                    p.MarkerCandidate = c;
                    p.MarkerOffset = new Vector2(dx, lift);
                    result[i] = p;
                    break;
                }
            }
        }

        /// <summary>
        /// The least upward shift that keeps <paramref name="r"/> <paramref name="clear"/> pixels clear of every
        /// placed rectangle; false if it is more than <paramref name="limit"/>.
        /// </summary>
        static bool Lift(Rect r, float clear, float limit, List<Rect> placed, out float shift)
        {
            shift = 0f;
            // Each pass lifts the rectangle above one blocker; at most one pass per placed rectangle.
            for (int pass = 0; pass <= placed.Count; pass++)
            {
                bool moved = false;
                for (int k = 0; k < placed.Count; k++)
                {
                    var p = placed[k];
                    float yMin = r.yMin + shift, yMax = r.yMax + shift;
                    bool overlaps = r.xMin < p.xMax + clear && r.xMax > p.xMin - clear
                                    && yMin < p.yMax + clear && yMax > p.yMin - clear;
                    if (!overlaps) continue;
                    shift = p.yMax + clear - r.yMin;
                    moved = true;
                    if (shift > limit + 1e-3f) return false;
                }
                if (!moved) return true;
            }
            return shift <= limit + 1e-3f;
        }

        /// <summary>
        /// The sideways shift, from <paramref name="start"/> on in direction <paramref name="dir"/> (1 right, -1
        /// left), that keeps <paramref name="r"/> clear of every placed rectangle; false if it goes more than
        /// <paramref name="limit"/> past the start.
        /// </summary>
        static bool Slide(Rect r, float start, float dir, float clear, float limit, List<Rect> placed, out float shift)
        {
            shift = start;
            for (int pass = 0; pass <= placed.Count; pass++)
            {
                bool moved = false;
                for (int k = 0; k < placed.Count; k++)
                {
                    var p = placed[k];
                    float xMin = r.xMin + shift, xMax = r.xMax + shift;
                    bool overlaps = xMin < p.xMax + clear && xMax > p.xMin - clear
                                    && r.yMin < p.yMax + clear && r.yMax > p.yMin - clear;
                    if (!overlaps) continue;
                    shift = dir > 0f ? p.xMax + clear - r.xMin : p.xMin - clear - r.xMax;
                    moved = true;
                    if (Mathf.Abs(shift - start) > limit + 1e-3f) return false;
                }
                if (!moved) return true;
            }
            return Mathf.Abs(shift - start) <= limit + 1e-3f;
        }

        /// <summary>Convenience for tests: <see cref="Resolve(IReadOnlyList{DeclutterLabel}, float, float, float, List{DeclutterPlacement}, List{Rect}, float)"/> into a new list.</summary>
        public static List<DeclutterPlacement> Resolve(IReadOnlyList<DeclutterLabel> labels, float maxLift, float maxSide = 0f, float crowdScale = 1f, float smallestScale = 1f)
        {
            var result = new List<DeclutterPlacement>();
            Resolve(labels, maxLift, maxSide, crowdScale, result, new List<Rect>(), GapPixels, smallestScale);
            return result;
        }
    }
}
