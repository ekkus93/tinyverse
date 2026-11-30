using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.World
{
    /// <summary>
    /// How floating text is sized and faded. One instance belongs to each <see cref="ObjectRegistry"/>
    /// (<see cref="ObjectRegistry.TextSettings"/>); changes apply from the next frame.
    /// </summary>
    public sealed class FloatingTextSettings
    {
        /// <summary>Camera the text faces and is sized for. Null means <see cref="Camera.main"/>.</summary>
        public Camera Camera { get; set; }

        /// <summary>Gap between the top of the object and the bottom of the text, metres.</summary>
        public float Gap { get; set; } = 0.12f;

        /// <summary>Largest on-screen height of one line, as a fraction of the screen height.</summary>
        public float MaxScreenFraction { get; set; } = 0.032f;

        /// <summary>
        /// Smallest on-screen height of one line while it may still grow, fraction of the screen height (about
        /// 17 pixels at 720p): far text keeps a readable size until <see cref="MaxWorldScale"/>.
        /// </summary>
        public float MinScreenFraction { get; set; } = 0.024f;

        /// <summary>Largest growth factor in world space; past it, far text gets smaller and then fades.</summary>
        public float MaxWorldScale { get; set; } = 4f;

        /// <summary>Closer than this to the camera the text is invisible, metres.</summary>
        public float NearHide { get; set; } = 0.6f;

        /// <summary>From this distance on the text is fully opaque, metres.</summary>
        public float NearFull { get; set; } = 1.2f;

        /// <summary>Distance where fading starts, metres. Shorter than name tags' so a town of signs stays calm.</summary>
        public float FadeStart { get; set; } = 24f;

        /// <summary>Distance where the text is gone (and costs only a distance check), metres.</summary>
        public float FadeEnd { get; set; } = 32f;

        /// <summary>
        /// Labels that overlap on screen: the farther one may be lifted by at most this many of its own heights
        /// (4: room for a cluster of three or four from afar, where a two-line label sits among one-line ones) to clear the nearer ones. Zero never lifts.
        /// </summary>
        public float MaxNudge { get; set; } = 4f;

        /// <summary>The most a crowded label slides sideways, as a fraction of its width. Zero never slides.</summary>
        public float MaxSideways { get; set; } = 1.5f;

        /// <summary>A crowded label that finds no room at full size tries this size. One never shrinks.</summary>
        public float CrowdedScale { get; set; } = 0.8f;

        /// <summary>
        /// The smallest size a crowded label may shrink to, relative to normal, as a last resort before it is hidden.
        /// At or above <see cref="CrowdedScale"/>: no such step.
        /// </summary>
        public float SmallestScale { get; set; } = 0.66f;

        /// <summary>Opacity of the thin leader line from a moved label (or marker) back to its object, 0..1 (0: none).</summary>
        public float LeaderOpacity { get; set; } = 0.9f;

        /// <summary>Whether a label hidden for want of room leaves a small marker ("…") where it would be.</summary>
        public bool HiddenMarkers { get; set; } = true;

        /// <summary>
        /// The viewer's own position (the local avatar's): the nearest labelled object in front of it, within
        /// <see cref="FocusRadius"/>, is drawn first, so its label is never the one that makes way. Null: none.
        /// Set every frame by <see cref="TouchController"/>.
        /// </summary>
        public Vector3? FocusPosition { get; set; }

        /// <summary>How near (level distance, metres) an object must be to <see cref="FocusPosition"/> to take the focus.</summary>
        public float FocusRadius { get; set; } = 2.5f;

        /// <summary>
        /// The pointer on screen (pixels, y up), or null. A hidden label's marker under it brings that label to the
        /// front, and the label stays in front while the pointer is on it. Set every frame by <see cref="TouchController"/>.
        /// </summary>
        public Vector2? Pointer { get; set; }

        /// <summary>Opacity of the dark plate behind the text, 0..1 (0: none).</summary>
        public float BackingOpacity { get; set; } = 0.5f;
    }

    /// <summary>
    /// The floating text of one object, as tests and tools can inspect it. Owned by <see cref="FloatingTextLayer"/>.
    /// </summary>
    public sealed class FloatingTextLabel
    {
        internal ulong Id;
        internal Transform Target;
        internal PrimShape Shape;
        internal GameObject Go;
        internal Transform Tf;
        internal TextMesh Main;
        internal string Value = ""; // the text, kept here: reading TextMesh.text allocates
        internal MeshRenderer MainRenderer;
        internal TextMesh[] Outline;
        internal Mesh BackingMesh;
        internal MeshRenderer BackingRenderer;
        internal Vector4 Box; // backing in label-local units: centre x, centre y, half width, half height
        internal float AppliedAlpha = -1f;
        internal float DistanceAlpha;
        internal float Declutter = 1f;  // 1 shown, 0 hidden for want of room
        internal Vector2 Offset;        // eased move on screen, pixels (x right, y up)
        internal float CrowdScale = 1f; // eased size relative to normal
        internal Vector2 TargetOffset;
        internal float TargetScale = 1f;
        internal bool TargetHidden;
        internal int Candidate = DeclutterLabel.WasNew;
        internal bool WasShown;         // drawn in the previous refresh (else it takes its place at once)
        internal float Depth;
        internal float Scale;           // world scale for the camera, before CrowdScale
        internal Rect ScreenRect;
        internal Rect PlacedRect;       // where it was drawn in the last refresh
        internal Vector2 AnchorScreen;  // its foot on screen, where the marker goes
        internal int Rank;              // 0 pointer, 1 hovered, 2 focus, 3 the rest
        internal int FontBucket = -1;
        internal bool Active;
        internal int Index;

        // The marker left where the label would be while it is hidden.
        internal GameObject MarkerGo;
        internal Transform MarkerTf;
        internal TextMesh MarkerText;
        internal MeshRenderer MarkerTextRenderer;
        internal Mesh MarkerMesh;
        internal MeshRenderer MarkerBacking;
        internal Vector4 MarkerBox = new Vector4(float.NaN, 0f, 0f, 0f);
        internal float MarkerVisibility; // eased 0..1
        internal Vector2 MarkerOffset;   // eased, pixels from the label's foot
        internal int MarkerCandidate = -1;
        internal bool MarkerTarget;
        internal float MarkerApplied = -1f;
        internal Rect MarkerRect;

        // Leader lines back to the object: for the label, and for its marker.
        internal Leader LabelLeader;
        internal Leader MarkerLeader;
        internal Vector3 AnchorWorld;   // the object's own label anchor in the world

        /// <summary>The text shown (line breaks included).</summary>
        public string Text => Main.text;

        /// <summary>The label's root object; its position is the bottom centre of the text's plate.</summary>
        public Transform Transform => Tf;

        /// <summary>The text mesh in front (white); the outline copies sit behind it.</summary>
        public TextMesh TextMesh => Main;

        /// <summary>The dark rounded plate behind the text.</summary>
        public MeshRenderer Backing => BackingRenderer;

        /// <summary>Opacity after the last refresh, 0..1: distance fading times <see cref="Declutter"/>.</summary>
        public float Alpha => Mathf.Max(0f, AppliedAlpha);

        /// <summary>1 when it has room, falling to 0 while no room is left for it on screen.</summary>
        public float DeclutterAlpha => Declutter;

        /// <summary>How far (pixels) the label is lifted to clear others.</summary>
        public float NudgePixels => Offset.y;

        /// <summary>How far (pixels) the label is moved to clear others: x to the right, y up.</summary>
        public Vector2 OffsetPixels => Offset;

        /// <summary>Its size relative to normal: below 1 while crowded.</summary>
        public float CrowdedScale => CrowdScale;

        /// <summary>The label's rectangle on screen in the last refresh (pixels, y up), before any move.</summary>
        public Rect ScreenRectangle => ScreenRect;

        /// <summary>Where the label was drawn in the last refresh (pixels, y up), after moving and shrinking.</summary>
        public Rect PlacedRectangle => PlacedRect;

        /// <summary>Font size the text is rasterised at now (smaller when the text is small on screen, so it stays crisp).</summary>
        public int FontSize => Main.fontSize;

        /// <summary>True when drawn at all after the last refresh.</summary>
        public bool IsShown => Active && AppliedAlpha > 0.001f;

        /// <summary>True while the small marker that stands in for the hidden label is drawn.</summary>
        public bool MarkerShown => MarkerGo != null && MarkerGo.activeSelf && MarkerApplied > 0.001f;

        /// <summary>The marker's rectangle on screen (pixels, y up) in the last refresh, when it is drawn.</summary>
        public Rect MarkerRectangle => MarkerRect;

        /// <summary>Which of <see cref="FloatingTextDeclutter"/>'s candidate places it has (-1 hidden, -2 not placed yet).</summary>
        public int Placement => Candidate;

        /// <summary>The marker's root object.</summary>
        public Transform Marker => MarkerTf;

        /// <summary>Opacity (0..1) of the leader line from the label back to its object, as last drawn.</summary>
        public float LeaderAlpha => LabelLeader != null ? Mathf.Max(0f, LabelLeader.Applied) : 0f;

        /// <summary>Opacity (0..1) of the leader line from the marker back to its object, as last drawn.</summary>
        public float MarkerLeaderAlpha => MarkerLeader != null ? Mathf.Max(0f, MarkerLeader.Applied) : 0f;

        /// <summary>The mesh of the label's leader line (two strips: dark edge, then light core), for tests.</summary>
        public Mesh LeaderMesh => LabelLeader?.Mesh;

        /// <summary>Length of the label's leader line, pixels, as last drawn.</summary>
        public float LeaderLength => LabelLeader != null ? LabelLeader.Length : 0f;
    }

    /// <summary>A thin line, one capsule-shaped quad, from an object's anchor to the label (or marker) standing in for it.</summary>
    internal sealed class Leader
    {
        public GameObject Go;
        public Mesh Mesh;
        public MeshRenderer Renderer;
        public float Applied = -1f;
        public float Length;
        public float Visibility; // eased 0..1
    }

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

    /// <summary>
    /// Draws prims' floating text (<see cref="PrimData.Text"/>) above them in the style of avatar name tags:
    /// white legacy <see cref="TextMesh"/> text with a dark four-way outline on a translucent dark rounded plate,
    /// facing the camera, sized in screen terms (never smaller than <see cref="FloatingTextSettings.MinScreenFraction"/>
    /// of the screen until <see cref="FloatingTextSettings.MaxWorldScale"/>) and faded by distance. The font is
    /// rasterised near the size it shows at, so small far text stays crisp instead of shimmering. Labels that would
    /// overlap on screen are sorted out by <see cref="FloatingTextDeclutter"/>: the label under the pointer, that of
    /// the hovered object and that of the object in front of the viewer first, then nearest first; the others move
    /// up or aside, shrink a little, or make way and leave a small marker. The changes are eased so nothing jumps.
    /// One component updates every label in a single LateUpdate, with no allocation per frame; a label beyond
    /// <see cref="FloatingTextSettings.FadeEnd"/> is deactivated and costs one distance check.
    /// Created by <see cref="ObjectRegistry"/> when the first text appears.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public sealed class FloatingTextLayer : MonoBehaviour
    {
        // The same text metrics and colours as the avatar name tags (Tinyverse.Avatars.NameTag), at 64 px.
        const int FontSize = 64;
        const float CharacterSize = 0.035f;
        const float OutlineOffset = 0.012f;

        /// <summary>Font sizes the text may be rasterised at; the product with the character size stays the same.</summary>
        static readonly int[] FontBuckets = { 16, 24, 32, 48, 64 };

        /// <summary>World height of one line at scale 1, metres (TextMesh: fontSize × characterSize / 10).</summary>
        public const float BaseLineHeight = FontSize * CharacterSize / 10f;

        // The plate around the text, in label-local units (one line is BaseLineHeight high).
        const float PadX = 0.07f, PadY = 0.025f, CornerRadius = 0.05f;

        /// <summary>The marker shown for a hidden label.</summary>
        public const string MarkerText = "…";

        // The marker's size relative to the label's, and its plate's padding.
        const float MarkerScale = 0.8f, MarkerPadX = 0.035f, MarkerPadY = 0.02f;

        /// <summary>How near the pointer must come to a marker to bring its label forward, pixels.</summary>
        public const float PointerReach = 8f;

        /// <summary>Resource path of the plate's material.</summary>
        public const string BackingResourcePath = PrimMaterials.ResourceFolder + "TextBacking";

        /// <summary>Resource path of the leader lines' material: the plate's, drawn one step earlier, so a line runs behind the plates and text it crosses.</summary>
        public const string LeaderResourcePath = PrimMaterials.ResourceFolder + "TextLeader";

        /// <summary>How quickly moves and declutter fades follow their targets (1/s).</summary>
        const float EaseRate = 10f;

        static readonly Color TextColor = Color.white;
        static readonly Color MarkerColor = new Color(1f, 1f, 1f, 0.85f);
        static readonly Color OutlineColor = new Color(0.05f, 0.06f, 0.09f, 0.9f);
        static readonly Color BackingColor = new Color(0.04f, 0.05f, 0.08f, 1f);
        static readonly Vector2[] OutlineOffsets =
        {
            new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(1f, 1f),
        };
        static Font font;
        static Material backingMaterial, leaderMaterial;

        // Scratch for building plate meshes and the declutter pass; reused, so nothing allocates per frame.
        static readonly List<Vector3> quadVerts = new List<Vector3> { default, default, default, default };
        static readonly List<Vector2> quadLocal = new List<Vector2> { default, default, default, default };
        static readonly List<Vector4> quadBox = new List<Vector4> { default, default, default, default };
        static readonly List<Color32> quadColors = new List<Color32> { default, default, default, default };
        static readonly int[] quadTris = { 0, 2, 1, 1, 2, 3 };

        readonly List<FloatingTextLabel> labels = new List<FloatingTextLabel>();
        readonly Dictionary<ulong, FloatingTextLabel> byId = new Dictionary<ulong, FloatingTextLabel>();
        readonly List<FloatingTextLabel> shown = new List<FloatingTextLabel>();
        readonly List<DeclutterLabel> items = new List<DeclutterLabel>();
        readonly List<DeclutterPlacement> placements = new List<DeclutterPlacement>();
        readonly List<Rect> placed = new List<Rect>();
        ulong hovered, focus, pointed;

        // Insertion sort, the ones that matter first and then nearest first: no allocation (List.Sort with a
        // comparer allocates a delegate), and the order barely changes from one frame to the next, so it is close
        // to linear.
        static void SortByDepth(List<FloatingTextLabel> list)
        {
            for (int i = 1; i < list.Count; i++)
            {
                var x = list[i];
                int j = i - 1;
                while (j >= 0 && Before(x, list[j]))
                {
                    list[j + 1] = list[j];
                    j--;
                }
                list[j + 1] = x;
            }
        }

        static bool Before(FloatingTextLabel a, FloatingTextLabel b) =>
            a.Rank != b.Rank ? a.Rank < b.Rank : a.Depth < b.Depth || (a.Depth == b.Depth && a.Id < b.Id);

        /// <summary>Sizing and fading; shared with the registry.</summary>
        public FloatingTextSettings Settings { get; set; } = new FloatingTextSettings();

        public int Count => labels.Count;

        /// <summary>The object whose label is drawn first because it is in front of the viewer, or 0.</summary>
        public ulong FocusId => focus;

        /// <summary>The object whose label is drawn first because the pointer is on it (or on its marker), or 0.</summary>
        public ulong PointerId => pointed;

        /// <summary>The hovered object (its label is drawn first), or 0.</summary>
        public ulong HoveredId => hovered;

        internal static Font BuiltinFont
        {
            get
            {
                if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                return font;
            }
        }

        /// <summary>The plate's shared material (a real asset in Resources, so it survives player stripping).</summary>
        public static Material BackingMaterial
        {
            get
            {
                if (backingMaterial != null) return backingMaterial;
                backingMaterial = Resources.Load<Material>(BackingResourcePath);
                if (backingMaterial == null)
                {
                    Debug.LogError($"[World] material {BackingResourcePath} missing from Resources; building one at runtime");
                    var shader = Shader.Find("Tinyverse/World/TextBacking");
                    backingMaterial = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Unlit"))
                    {
                        name = "TextBacking (runtime)",
                        renderQueue = (int)RenderQueue.Transparent - 1,
                    };
                }
                return backingMaterial;
            }
        }

        /// <summary>The leader lines' shared material (a real asset in Resources).</summary>
        public static Material LeaderMaterial
        {
            get
            {
                if (leaderMaterial != null) return leaderMaterial;
                leaderMaterial = Resources.Load<Material>(LeaderResourcePath);
                if (leaderMaterial == null)
                {
                    Debug.LogError($"[World] material {LeaderResourcePath} missing from Resources; using the plate's");
                    leaderMaterial = BackingMaterial;
                }
                return leaderMaterial;
            }
        }

        internal static FloatingTextLayer Create(Transform parent, FloatingTextSettings settings)
        {
            var go = new GameObject("FloatingText");
            go.transform.SetParent(parent, false);
            var layer = go.AddComponent<FloatingTextLayer>();
            layer.Settings = settings;
            return layer;
        }

        public bool TryGet(ulong id, out FloatingTextLabel label) => byId.TryGetValue(id, out label);

        /// <summary>Marks the object under the pointer (touchable or a seat); its label is drawn first.</summary>
        internal void SetHovered(ulong id, bool on)
        {
            if (on) hovered = id;
            else if (hovered == id) hovered = 0;
        }

        /// <summary>Shows, changes or (for null or empty text) removes an object's label.</summary>
        internal void Set(ulong id, Transform target, PrimShape shape, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                Remove(id);
                return;
            }
            if (!byId.TryGetValue(id, out var l))
            {
                l = Build(id);
                l.Index = labels.Count;
                labels.Add(l);
                byId.Add(id, l);
            }
            l.Target = target;
            l.Shape = shape;
            if (l.Value != text)
            {
                l.Value = text;
                l.Main.text = text;
                foreach (var o in l.Outline) o.text = text;
                UpdateBox(l);
            }
            // Place it at once so it is right before the next refresh, and refresh it with the camera if known.
            var cam = ViewCamera;
            if (cam != null)
            {
                RefreshOne(l, cam);
                ApplyAlpha(l, l.Active ? l.DistanceAlpha * l.Declutter : 0f);
            }
            else Place(l);
        }

        internal void SetShape(ulong id, PrimShape shape)
        {
            if (byId.TryGetValue(id, out var l)) l.Shape = shape;
        }

        internal void Remove(ulong id)
        {
            if (!byId.TryGetValue(id, out var l)) return;
            byId.Remove(id);
            int last = labels.Count - 1;
            if (l.Index != last)
            {
                var moved = labels[last];
                labels[l.Index] = moved;
                moved.Index = l.Index;
            }
            labels.RemoveAt(last);
            if (focus == id) focus = 0;
            if (pointed == id) pointed = 0;
            ObjectRegistry.DestroyObject(l.BackingMesh);
            ObjectRegistry.DestroyObject(l.MarkerMesh);
            ObjectRegistry.DestroyObject(l.MarkerGo);
            DestroyLeader(l.LabelLeader);
            DestroyLeader(l.MarkerLeader);
            ObjectRegistry.DestroyObject(l.Go);
        }

        void OnDestroy()
        {
            foreach (var l in labels)
            {
                ObjectRegistry.DestroyObject(l.BackingMesh);
                ObjectRegistry.DestroyObject(l.MarkerMesh);
                if (l.LabelLeader != null) ObjectRegistry.DestroyObject(l.LabelLeader.Mesh);
                if (l.MarkerLeader != null) ObjectRegistry.DestroyObject(l.MarkerLeader.Mesh);
            }
        }

        static void DestroyLeader(Leader d)
        {
            if (d == null) return;
            ObjectRegistry.DestroyObject(d.Mesh);
            ObjectRegistry.DestroyObject(d.Go);
        }

        Camera ViewCamera => Settings.Camera != null ? Settings.Camera : Camera.main;

        void LateUpdate()
        {
            var cam = ViewCamera;
            if (cam != null) Refresh(cam, Time.deltaTime);
        }

        /// <summary>
        /// Places, turns, sizes and fades every label for this camera, with any overlap settled at once. LateUpdate
        /// calls <see cref="Refresh(Camera, float)"/> every frame, which eases the changes instead.
        /// </summary>
        public void Refresh(Camera cam) => Refresh(cam, float.PositiveInfinity);

        /// <summary>Places, turns, sizes and fades every label; moves and declutter fades go <paramref name="dt"/> seconds on.</summary>
        public void Refresh(Camera cam, float dt)
        {
            if (cam == null) return;
            var s = Settings;
            // Room for every label up front: the scratch lists never grow (and allocate) mid-walk.
            if (shown.Capacity < labels.Count) ReserveScratch(labels.Count);
            shown.Clear();
            for (int i = labels.Count - 1; i >= 0; i--)
            {
                var l = labels[i];
                if (l.Target == null)
                {
                    Remove(l.Id);
                    continue;
                }
                RefreshOne(l, cam);
                if (l.Active && ComputeScreenRect(l, cam)) shown.Add(l);
                else
                {
                    l.WasShown = false;
                    l.Offset = Vector2.zero;
                    l.CrowdScale = 1f;
                    l.Candidate = DeclutterLabel.WasNew;
                    if (l.Active) ApplyAlpha(l, l.DistanceAlpha * l.Declutter);
                    HideMarker(l);
                    HideLeaders(l);
                }
            }

            // The ones that matter first (the pointer's, the hovered object's, the one in front of the viewer), then
            // nearest first: a label placed earlier stays where it is, later ones make way.
            ChooseFocus(cam);
            ChoosePointed();
            foreach (var l in shown)
                l.Rank = l.Id == pointed ? 0 : l.Id == hovered ? 1 : l.Id == focus ? 2 : 3;
            SortByDepth(shown);
            items.Clear();
            foreach (var l in shown)
            {
                int previous = !l.WasShown ? DeclutterLabel.WasNew : l.TargetHidden ? DeclutterLabel.WasHidden : l.Candidate;
                var marker = s.HiddenMarkers ? MarkerSize(l, cam) : Vector2.zero;
                items.Add(new DeclutterLabel(l.ScreenRect, previous, marker, l.MarkerTarget && l.WasShown ? l.MarkerCandidate : -1));
            }
            FloatingTextDeclutter.Resolve(items, s.MaxNudge, s.MaxSideways, s.CrowdedScale, placements, placed, FloatingTextDeclutter.GapPixels, s.SmallestScale);

            float k = float.IsPositiveInfinity(dt) ? 1f : 1f - Mathf.Exp(-EaseRate * Mathf.Max(0f, dt));
            cam.transform.GetPositionAndRotation(out _, out var camRot);
            var camUp = camRot * Vector3.up;
            var camRight = camRot * Vector3.right;
            for (int i = 0; i < shown.Count; i++)
            {
                var l = shown[i];
                var p = placements[i];
                l.TargetHidden = p.Hidden;
                l.Candidate = p.Hidden ? DeclutterLabel.WasHidden : p.Candidate;
                if (!p.Hidden)
                {
                    // A hidden label fades out where it was; a shown one goes to its place.
                    l.TargetOffset = p.Offset;
                    l.TargetScale = p.Scale;
                }
                // A label that just appeared takes its place at once; one already shown glides.
                float kk = l.WasShown ? k : 1f;
                l.Offset = Vector2.Lerp(l.Offset, l.TargetOffset, kk);
                l.CrowdScale = Mathf.Lerp(l.CrowdScale, l.TargetScale, kk);
                l.Declutter = Mathf.Lerp(l.Declutter, l.TargetHidden ? 0f : 1f, kk);
                if (l.Declutter < 0.01f) l.Declutter = 0f;
                else if (l.Declutter > 0.99f) l.Declutter = 1f;
                float wpp = WorldPerPixel(cam, l.Depth);
                if (l.Offset.sqrMagnitude > 1e-4f) l.Tf.position += (camRight * l.Offset.x + camUp * l.Offset.y) * wpp;
                if (Mathf.Abs(l.CrowdScale - 1f) > 1e-4f) l.Tf.localScale = Vector3.one * (l.Scale * l.CrowdScale);
                var r = l.ScreenRect;
                float sw = r.width * l.CrowdScale, sh = r.height * l.CrowdScale;
                l.PlacedRect = new Rect(r.center.x - 0.5f * sw + l.Offset.x, r.y + l.Offset.y, sw, sh);
                ApplyAlpha(l, l.DistanceAlpha * l.Declutter);

                // The marker: in when the label is hidden and there is room for it, out as the label comes back.
                bool markerOn = p.Hidden && p.Marker;
                l.MarkerTarget = markerOn;
                if (markerOn)
                {
                    // A marker that just appeared (or changed sides) takes its place at once; one that stays glides.
                    bool glide = l.WasShown && l.MarkerVisibility > 0f && l.MarkerCandidate == p.MarkerCandidate;
                    l.MarkerOffset = glide ? Vector2.Lerp(l.MarkerOffset, p.MarkerOffset, k) : p.MarkerOffset;
                    l.MarkerCandidate = p.MarkerCandidate;
                }
                l.MarkerVisibility = Mathf.Lerp(l.MarkerVisibility, markerOn ? 1f : 0f, kk);
                if (l.MarkerVisibility < 0.01f) l.MarkerVisibility = 0f;
                else if (l.MarkerVisibility > 0.99f) l.MarkerVisibility = 1f;
                PlaceMarker(l, cam, camRot, camUp, wpp);
                PlaceLeaders(l, kk, camRot, wpp);
                l.WasShown = true;
            }
            if (LogStats) ReportStats();
        }

        /// <summary>Set the environment variable TV_LABEL_STATS to log how many labels are shown, hidden and marked, when that changes.</summary>
        static readonly bool LogStats = !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("TV_LABEL_STATS"));
        string lastStats;
        float lastStatsAt;

        /// <summary>Labels in range that are hidden for want of room (the last refresh).</summary>
        public int HiddenCount
        {
            get
            {
                int n = 0;
                foreach (var l in shown) if (l.TargetHidden) n++;
                return n;
            }
        }

        void ReportStats()
        {
            if (Time.unscaledTime - lastStatsAt < 1f) return;
            int hidden = 0, markers = 0, small = 0;
            foreach (var l in shown)
            {
                if (l.TargetHidden) hidden++;
                if (l.MarkerTarget) markers++;
                if (!l.TargetHidden && l.TargetScale < 0.99f) small++;
            }
            var cp = ViewCamera != null ? ViewCamera.transform.position : Vector3.zero;
            var text = $"[FloatingText] camera ({cp.x:0.#}, {cp.y:0.#}, {cp.z:0.#}) in range {shown.Count}, hidden {hidden}, markers {markers}, shrunk {small}";
            if (text == lastStats) return;
            lastStats = text;
            lastStatsAt = Time.unscaledTime;
            Debug.Log(text);
        }

        // The object nearest the viewer's position in front of it (within FocusRadius, level distance), kept while
        // another is not clearly nearer.
        void ChooseFocus(Camera cam)
        {
            var at = Settings.FocusPosition;
            if (!at.HasValue)
            {
                focus = 0;
                return;
            }
            var fwd = cam.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();
            float radius = Settings.FocusRadius;
            ulong best = 0;
            float bestD = float.PositiveInfinity, currentD = float.PositiveInfinity;
            foreach (var l in shown)
            {
                var v = l.Target.position - at.Value;
                v.y = 0f;
                float d = v.magnitude;
                if (d > radius) continue;
                if (d > 0.15f && Vector3.Dot(v, fwd) < 0.5f * d) continue; // within 60 degrees of straight ahead
                if (l.Id == focus) currentD = d;
                if (d < bestD)
                {
                    bestD = d;
                    best = l.Id;
                }
            }
            if (focus != 0 && !float.IsPositiveInfinity(currentD) && currentD <= bestD * 1.25f + 0.05f) return;
            focus = best;
        }

        // The label the pointer is on: kept while the pointer stays on it; taken when the pointer is on a marker.
        void ChoosePointed()
        {
            var at = Settings.Pointer;
            if (!at.HasValue)
            {
                pointed = 0;
                return;
            }
            var p = at.Value;
            if (pointed != 0 && byId.TryGetValue(pointed, out var cur) && cur.Active && cur.WasShown
                && (Inside(cur.PlacedRect, p, PointerReach) || Inside(cur.MarkerRect, p, PointerReach)))
                return;
            pointed = 0;
            foreach (var l in shown)
            {
                if (l.MarkerVisibility > 0.5f && Inside(l.MarkerRect, p, PointerReach))
                {
                    pointed = l.Id;
                    return;
                }
            }
        }

        static bool Inside(Rect r, Vector2 p, float margin) =>
            p.x >= r.xMin - margin && p.x <= r.xMax + margin && p.y >= r.yMin - margin && p.y <= r.yMax + margin;

        void ReserveScratch(int n)
        {
            n = Mathf.Max(n, 2 * shown.Capacity);
            shown.Capacity = n;
            items.Capacity = n;
            placements.Capacity = n;
            placed.Capacity = 2 * n;
        }

        static float WorldPerPixel(Camera cam, float depth) => cam.orthographic
            ? 2f * cam.orthographicSize / Mathf.Max(1, cam.pixelHeight)
            : 2f * Mathf.Max(0.01f, depth) * Mathf.Tan(Mathf.Clamp(cam.fieldOfView, 1f, 179f) * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);

        // The label's plate on screen, from its position (which faces the camera) and scale. False if off screen.
        bool ComputeScreenRect(FloatingTextLabel l, Camera cam)
        {
            var sp = cam.WorldToScreenPoint(l.Tf.position);
            if (sp.z <= 0.01f) return false;
            float ppl = l.Tf.localScale.y / WorldPerPixel(cam, l.Depth); // pixels per label-local unit
            var b = l.Box;
            float w = 2f * b.z * ppl, h = 2f * b.w * ppl;
            l.ScreenRect = new Rect(sp.x + (b.x - b.z) * ppl, sp.y + (b.y - b.w) * ppl, w, h);
            l.AnchorScreen = new Vector2(sp.x, sp.y);
            return sp.x + w > 0f && sp.x - w < cam.pixelWidth && sp.y + h > 0f && sp.y - h < cam.pixelHeight;
        }

        // The marker's size on screen, pixels.
        Vector2 MarkerSize(FloatingTextLabel l, Camera cam)
        {
            if (float.IsNaN(l.MarkerBox.x)) FitMarker(l);
            float ppl = l.Scale * MarkerScale / WorldPerPixel(cam, l.Depth);
            return new Vector2(2f * l.MarkerBox.z * ppl, 2f * l.MarkerBox.w * ppl);
        }

        void PlaceMarker(FloatingTextLabel l, Camera cam, Quaternion camRot, Vector3 camUp, float wpp)
        {
            float a = l.DistanceAlpha * l.MarkerVisibility;
            if (a <= 0.001f)
            {
                HideMarker(l);
                return;
            }
            if (!l.MarkerGo.activeSelf) l.MarkerGo.SetActive(true);
            FitMarker(l); // the dots' real bounds once the text mesh exists (an estimate before)
            // The label's foot (Tf was moved by the label's offset: go back to its object), lifted as the marker needs.
            var foot = l.Tf.position - (cam.transform.right * l.Offset.x + camUp * l.Offset.y) * wpp;
            float scale = l.Scale * MarkerScale;
            l.MarkerTf.SetPositionAndRotation(foot + (cam.transform.right * l.MarkerOffset.x + camUp * l.MarkerOffset.y) * wpp, camRot);
            l.MarkerTf.localScale = new Vector3(scale, scale, scale);
            float ppl = scale / wpp;
            var b = l.MarkerBox;
            l.MarkerRect = new Rect(l.AnchorScreen.x + l.MarkerOffset.x + (b.x - b.z) * ppl, l.AnchorScreen.y + l.MarkerOffset.y + (b.y - b.w) * ppl, 2f * b.z * ppl, 2f * b.w * ppl);
            ApplyMarkerAlpha(l, a);
        }

        /// <summary>A leader line shows once the label (or marker) is this many heights from its object, fully by <see cref="LeaderFullHeights"/>.</summary>
        public const float LeaderMinHeights = 0.2f, LeaderFullHeights = 0.5f;

        /// <summary>Thickness of a leader line's light core, and of the dark edge around it, pixels.</summary>
        public const float LeaderPixels = 1.8f, LeaderEdgePixels = 3.6f;

        /// <summary>The leader line is a light core on a dark edge; the edge is this much of the line's opacity.</summary>
        public const float LeaderEdgeAlpha = 0.7f;

        static readonly Color LeaderCoreColor = new Color(0.97f, 0.96f, 0.88f, 1f);
        static readonly Color LeaderEdgeColor = new Color(0.04f, 0.05f, 0.08f, 1f);
        static readonly List<Vector3> leaderVerts = new List<Vector3>(new Vector3[8]);
        static readonly List<Vector2> leaderLocal = new List<Vector2>(new Vector2[8]);
        static readonly List<Vector4> leaderBox = new List<Vector4>(new Vector4[8]);
        static readonly List<Color32> leaderColors = new List<Color32>(new Color32[8]);
        static readonly int[] leaderTris = { 0, 2, 1, 1, 2, 3, 4, 6, 5, 5, 6, 7 };

        /// <summary>The point of <paramref name="r"/> nearest to <paramref name="p"/>.</summary>
        public static Vector2 NearestOnRect(Rect r, Vector2 p) =>
            new Vector2(Mathf.Clamp(p.x, r.xMin, r.xMax), Mathf.Clamp(p.y, r.yMin, r.yMax));

        /// <summary>
        /// How much of a leader line to show (0..1) for a plate that is <paramref name="distance"/> pixels from its
        /// object's anchor, the plate being <paramref name="height"/> pixels high: none while it is at its place,
        /// fading in as it is moved away, so that it never pops as a label settles between places.
        /// </summary>
        public static float LeaderAmount(float distance, float height)
        {
            float h = Mathf.Max(1f, height);
            return Mathf.Clamp01((distance - LeaderMinHeights * h) / ((LeaderFullHeights - LeaderMinHeights) * h));
        }

        // The label's and the marker's leader lines: from the object's anchor to the nearest point of the plate.
        void PlaceLeaders(FloatingTextLabel l, float ease, Quaternion camRot, float wpp)
        {
            var foot = l.AnchorScreen;
            float labelA = l.Declutter * LeaderAmount(Vector2.Distance(foot, NearestOnRect(l.PlacedRect, foot)), l.PlacedRect.height);
            DrawLeader(l.LabelLeader, l.AnchorWorld, camRot, wpp, foot, l.PlacedRect, labelA * l.DistanceAlpha, ease);
            float markerA = 0f;
            if (l.MarkerVisibility > 0f)
                markerA = l.MarkerVisibility * LeaderAmount(Vector2.Distance(foot, NearestOnRect(l.MarkerRect, foot)), l.MarkerRect.height);
            DrawLeader(l.MarkerLeader, l.AnchorWorld, camRot, wpp, foot, l.MarkerRect, markerA * l.DistanceAlpha, ease);
        }

        void DrawLeader(Leader d, Vector3 footWorld, Quaternion camRot, float wpp, Vector2 foot, Rect plate, float target, float ease)
        {
            if (target <= 0.001f && d.Visibility <= 0.001f)
            {
                HideLeader(d);
                return;
            }
            d.Visibility = Mathf.Lerp(d.Visibility, target, ease);
            if (d.Visibility < 0.01f && target <= 0.001f)
            {
                HideLeader(d);
                return;
            }
            var to = NearestOnRect(plate, foot);
            var v = (to - foot) * wpp; // in the camera's plane, world units
            float len = v.magnitude;
            d.Length = len / wpp;
            if (len < 1e-5f)
            {
                HideLeader(d);
                return;
            }
            if (!d.Go.activeSelf) d.Go.SetActive(true);
            d.Go.transform.SetPositionAndRotation(footWorld, camRot);
            var u = v / len;
            var n = new Vector2(-u.y, u.x);
            // Two stacked strips on one mesh: a wider, dark edge first, then a light core on top of it, so the line
            // reads on grass and on sky alike.
            float vis = Mathf.Clamp01(Settings.LeaderOpacity * d.Visibility);
            for (int strip = 0; strip < 2; strip++)
            {
                float px = strip == 0 ? LeaderEdgePixels : LeaderPixels;
                float t = 0.5f * px * wpp;
                float half = 0.5f * len + t;
                var c = 0.5f * v;
                for (int i = 0; i < 4; i++)
                {
                    float sx = (i & 1) == 0 ? -1f : 1f, sy = (i & 2) == 0 ? -1f : 1f;
                    var pos = c + u * (sx * half) + n * (sy * t);
                    int k = strip * 4 + i;
                    leaderVerts[k] = new Vector3(pos.x, pos.y, 0.012f);
                    leaderLocal[k] = new Vector2(sx * half, sy * t);
                    leaderBox[k] = new Vector4(half, t, t, 0f);
                }
            }
            var m = d.Mesh;
            m.Clear();
            m.SetVertices(leaderVerts);
            m.SetUVs(0, leaderLocal);
            m.SetUVs(1, leaderBox);
            m.SetTriangles(leaderTris, 0, false);
            var edge = LeaderEdgeColor;
            edge.a = vis * LeaderEdgeAlpha;
            var core = LeaderCoreColor;
            core.a = vis;
            Color32 e32 = edge, c32 = core;
            for (int i = 0; i < 4; i++) { leaderColors[i] = e32; leaderColors[4 + i] = c32; }
            m.SetColors(leaderColors);
            m.RecalculateBounds();
            var col = core;
            d.Applied = col.a;
        }

        static void HideLeader(Leader d)
        {
            d.Visibility = 0f;
            d.Applied = -1f;
            d.Length = 0f;
            if (d.Go.activeSelf) d.Go.SetActive(false);
        }

        static void HideLeaders(FloatingTextLabel l)
        {
            if (l.LabelLeader != null) HideLeader(l.LabelLeader);
            if (l.MarkerLeader != null) HideLeader(l.MarkerLeader);
        }

        Leader BuildLeader(ulong id, string kind)
        {
            var d = new Leader();
            d.Go = new GameObject(kind + " leader " + id);
            d.Go.transform.SetParent(transform, false);
            d.Mesh = new Mesh { name = "FloatingTextLeader" };
            d.Mesh.MarkDynamic();
            d.Go.AddComponent<MeshFilter>().sharedMesh = d.Mesh;
            d.Renderer = d.Go.AddComponent<MeshRenderer>();
            d.Renderer.sharedMaterial = LeaderMaterial;
            NoLighting(d.Renderer);
            d.Go.SetActive(false);
            return d;
        }

        static void HideMarker(FloatingTextLabel l)
        {
            l.MarkerVisibility = 0f;
            l.MarkerTarget = false;
            l.MarkerCandidate = -1;
            if (l.MarkerGo != null && l.MarkerGo.activeSelf) l.MarkerGo.SetActive(false);
            l.MarkerApplied = -1f;
        }

        void RefreshOne(FloatingTextLabel l, Camera cam)
        {
            var s = Settings;
            var camTf = cam.transform;
            camTf.GetPositionAndRotation(out var camPos, out var camRot);
            l.Target.GetPositionAndRotation(out var centre, out var rot);

            // Far away: one distance check from the object's centre, nothing else.
            var lossy = l.Target.lossyScale;
            float reach = s.FadeEnd + 0.5f * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Max(Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
            if ((centre - camPos).sqrMagnitude > reach * reach)
            {
                SetActive(l, false);
                return;
            }

            // Just above the object along the camera's up direction: straight above it for a level camera, and
            // clear of its far top edge on screen when looking down on it.
            var up = camRot * Vector3.up;
            var anchor = centre + up * (PrimBounds.Extent(l.Shape, rot, lossy, up) + s.Gap);
            var toLabel = anchor - camPos;
            float distance = toLabel.magnitude;
            var forward = camRot * Vector3.forward;
            float depth = Vector3.Dot(toLabel, forward);
            float a = depth <= 0f ? 0f : AlphaFor(distance, s.NearHide, s.NearFull, s.FadeStart, s.FadeEnd);
            if (a <= 0.001f)
            {
                SetActive(l, false);
                return;
            }
            SetActive(l, true);
            l.AnchorWorld = anchor;
            l.Depth = depth;
            l.DistanceAlpha = a;
            float scale = cam.orthographic ? 1f : ScaleFor(depth, cam.fieldOfView, s.MinScreenFraction, s.MaxScreenFraction, s.MaxWorldScale);
            l.Scale = scale;
            l.Tf.SetPositionAndRotation(anchor, camRot);
            l.Tf.localScale = new Vector3(scale, scale, scale);
            SetFontBucket(l, scale * BaseLineHeight / WorldPerPixel(cam, depth));
            UpdateBox(l);
        }

        // Puts a label above its object without a camera (before the first refresh).
        void Place(FloatingTextLabel l)
        {
            l.Target.GetPositionAndRotation(out var centre, out var rot);
            l.Tf.position = new Vector3(centre.x, centre.y + PrimBounds.TopAboveCentre(l.Shape, rot, l.Target.lossyScale) + Settings.Gap, centre.z);
        }

        static void SetActive(FloatingTextLabel l, bool active)
        {
            if (l.Active == active) return;
            l.Active = active;
            l.Go.SetActive(active);
            if (!active)
            {
                l.WasShown = false;
                l.Offset = Vector2.zero;
                l.CrowdScale = 1f;
                l.Candidate = DeclutterLabel.WasNew;
                HideMarker(l);
                HideLeaders(l);
            }
        }

        /// <summary>
        /// The font size to rasterise one line at for a line <paramref name="linePixels"/> high on screen: the
        /// smallest of the sizes that is at least 1.2 times as large, kept while it stays within 1.05 to 2.6
        /// times (so it does not flip back and forth). <paramref name="current"/> is the size in use, or 0.
        /// </summary>
        public static int FontSizeFor(float linePixels, int current)
        {
            if (current > 0 && current >= linePixels * 1.05f && (current <= linePixels * 2.6f || current == FontBuckets[0]))
                return current;
            if (current == FontBuckets[FontBuckets.Length - 1] && current < linePixels * 1.05f) return current;
            foreach (int b in FontBuckets)
                if (b >= linePixels * 1.2f) return b;
            return FontBuckets[FontBuckets.Length - 1];
        }

        static void SetFontBucket(FloatingTextLabel l, float linePixels)
        {
            int size = FontSizeFor(linePixels, l.FontBucket);
            if (size == l.FontBucket) return;
            l.FontBucket = size;
            float charSize = CharacterSize * FontSize / size;
            l.Main.fontSize = size;
            l.Main.characterSize = charSize;
            foreach (var o in l.Outline)
            {
                o.fontSize = size;
                o.characterSize = charSize;
            }
        }

        // Fits the plate to the text: the text mesh's bounds once it has been built, an estimate until then.
        void UpdateBox(FloatingTextLabel l)
        {
            if (!FitPlate(l.MainRenderer, l.Value, l.BackingMesh, PadX, PadY, ref l.Box)) return;
            SetQuadColor(l.BackingMesh, Mathf.Max(0f, l.AppliedAlpha));
        }

        // The marker's plate, from the dots' bounds.
        void FitMarker(FloatingTextLabel l)
        {
            if (FitPlate(l.MarkerTextRenderer, MarkerText, l.MarkerMesh, MarkerPadX, MarkerPadY, ref l.MarkerBox))
                SetQuadColor(l.MarkerMesh, Mathf.Max(0f, l.MarkerApplied));
        }

        // Sizes a rounded plate around a text; false if it is the same as before.
        static bool FitPlate(MeshRenderer text, string value, Mesh mesh, float padX, float padY, ref Vector4 current)
        {
            var b = text.localBounds;
            float w, h, cx, cy;
            if (b.size.x > 1e-4f && b.size.y > 1e-4f)
            {
                w = b.size.x;
                h = b.size.y;
                cx = b.center.x;
                cy = b.center.y;
            }
            else
            {
                EstimateTextSize(value, out w, out h);
                cx = 0f;
                cy = 0.5f * h;
            }
            var box = new Vector4(cx, cy + padY, 0.5f * w + padX, 0.5f * h + padY);
            if ((box - current).sqrMagnitude < 1e-8f && mesh.vertexCount == 4) return false;
            current = box;
            float r = Mathf.Min(CornerRadius, Mathf.Min(box.z, box.w));
            for (int i = 0; i < 4; i++)
            {
                float sx = (i & 1) == 0 ? -1f : 1f, sy = (i & 2) == 0 ? -1f : 1f;
                var local = new Vector2(sx * box.z, sy * box.w);
                quadVerts[i] = new Vector3(box.x + local.x, box.y + local.y, 0.008f);
                quadLocal[i] = local;
                quadBox[i] = new Vector4(box.z, box.w, r, 0f);
            }
            mesh.Clear();
            mesh.SetVertices(quadVerts);
            mesh.SetUVs(0, quadLocal);
            mesh.SetUVs(1, quadBox);
            mesh.SetTriangles(quadTris, 0, false);
            mesh.RecalculateBounds();
            return true;
        }

        static void EstimateTextSize(string text, out float width, out float height)
        {
            int lines = 1, longest = 0, run = 0;
            if (text != null)
            {
                foreach (char c in text)
                {
                    if (c == '\n')
                    {
                        lines++;
                        run = 0;
                        continue;
                    }
                    run++;
                    if (run > longest) longest = run;
                }
            }
            width = BaseLineHeight * 0.5f * Mathf.Max(1, longest);
            height = BaseLineHeight * 0.9f * lines;
        }

        void SetQuadColor(Mesh mesh, float a)
        {
            var c = BackingColor;
            c.a = Mathf.Clamp01(Settings.BackingOpacity * a);
            Color32 c32 = c;
            for (int i = 0; i < 4; i++) quadColors[i] = c32;
            if (mesh.vertexCount == 4) mesh.SetColors(quadColors);
        }

        void ApplyAlpha(FloatingTextLabel l, float a)
        {
            // Colour writes rebuild the text meshes, so only noticeable changes are applied.
            if (Mathf.Abs(a - l.AppliedAlpha) < 0.02f && !(a >= 1f && l.AppliedAlpha < 1f) && !(a <= 0f && l.AppliedAlpha > 0f)) return;
            l.AppliedAlpha = a;
            var c = TextColor;
            c.a *= a;
            l.Main.color = c;
            var o = OutlineColor;
            o.a *= a;
            foreach (var t in l.Outline) t.color = o;
            SetQuadColor(l.BackingMesh, a);
            bool visible = a > 0.001f;
            if (l.BackingRenderer.enabled != visible) l.BackingRenderer.enabled = visible;
        }

        void ApplyMarkerAlpha(FloatingTextLabel l, float a)
        {
            if (Mathf.Abs(a - l.MarkerApplied) < 0.02f && !(a >= 1f && l.MarkerApplied < 1f)) return;
            l.MarkerApplied = a;
            var c = MarkerColor;
            c.a *= a;
            l.MarkerText.color = c;
            SetQuadColor(l.MarkerMesh, a);
        }

        /// <summary>
        /// World scale that keeps one line between the screen-height limits for a camera at
        /// <paramref name="depth"/> metres (along its view direction) with the given vertical field of view.
        /// </summary>
        public static float ScaleFor(float depth, float verticalFovDegrees, float minScreenFraction, float maxScreenFraction, float maxWorldScale)
        {
            float viewHeight = 2f * Mathf.Max(0.01f, depth) * Mathf.Tan(Mathf.Clamp(verticalFovDegrees, 1f, 179f) * 0.5f * Mathf.Deg2Rad);
            float fraction = BaseLineHeight / viewHeight;
            float scale = 1f;
            if (fraction > maxScreenFraction) scale = maxScreenFraction / fraction;
            else if (fraction < minScreenFraction) scale = Mathf.Min(maxWorldScale, minScreenFraction / fraction);
            return scale;
        }

        /// <summary>Opacity for a label at <paramref name="distance"/> metres from the camera.</summary>
        public static float AlphaFor(float distance, float nearHide, float nearFull, float fadeStart, float fadeEnd)
        {
            float near = Mathf.InverseLerp(nearHide, Mathf.Max(nearHide + 0.01f, nearFull), distance);
            float far = 1f - Mathf.InverseLerp(fadeStart, Mathf.Max(fadeStart + 0.01f, fadeEnd), distance);
            return Mathf.Clamp01(Mathf.Min(near, far));
        }

        FloatingTextLabel Build(ulong id)
        {
            var go = new GameObject("Text " + id);
            go.transform.SetParent(transform, false);
            var l = new FloatingTextLabel { Id = id, Go = go, Tf = go.transform, Active = true };

            var plate = new GameObject("Backing");
            plate.transform.SetParent(l.Tf, false);
            l.BackingMesh = new Mesh { name = "FloatingTextBacking" };
            l.BackingMesh.MarkDynamic();
            plate.AddComponent<MeshFilter>().sharedMesh = l.BackingMesh;
            l.BackingRenderer = plate.AddComponent<MeshRenderer>();
            l.BackingRenderer.sharedMaterial = BackingMaterial;
            NoLighting(l.BackingRenderer);

            l.Outline = new TextMesh[OutlineOffsets.Length];
            for (int i = 0; i < OutlineOffsets.Length; i++)
            {
                var o = OutlineOffsets[i] * OutlineOffset;
                l.Outline[i] = MakeText(l.Tf, "Outline" + i, new Vector3(o.x, PadY + o.y, 0.004f), OutlineColor);
            }
            l.Main = MakeText(l.Tf, "Text", new Vector3(0f, PadY, 0f), TextColor);
            l.MainRenderer = l.Main.GetComponent<MeshRenderer>();
            l.FontBucket = FontSize;
            l.Box = new Vector4(float.NaN, 0f, 0f, 0f);

            // The marker: a small plate with an ellipsis, made now so that hiding a label never allocates.
            l.MarkerGo = new GameObject("Marker " + id);
            l.MarkerTf = l.MarkerGo.transform;
            l.MarkerTf.SetParent(transform, false);
            var mplate = new GameObject("Backing");
            mplate.transform.SetParent(l.MarkerTf, false);
            l.MarkerMesh = new Mesh { name = "FloatingTextMarker" };
            mplate.AddComponent<MeshFilter>().sharedMesh = l.MarkerMesh;
            l.MarkerBacking = mplate.AddComponent<MeshRenderer>();
            l.MarkerBacking.sharedMaterial = BackingMaterial;
            NoLighting(l.MarkerBacking);
            l.MarkerText = MakeText(l.MarkerTf, "Text", new Vector3(0f, MarkerPadY, 0f), MarkerColor);
            l.MarkerText.fontSize = 32;
            l.MarkerText.characterSize = CharacterSize * FontSize / 32f;
            l.MarkerText.text = MarkerText;
            l.MarkerTextRenderer = l.MarkerText.GetComponent<MeshRenderer>();
            l.MarkerGo.SetActive(false);
            l.LabelLeader = BuildLeader(id, "Label");
            l.MarkerLeader = BuildLeader(id, "Marker");
            return l;
        }

        static TextMesh MakeText(Transform parent, string objectName, Vector3 localPosition, Color color)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            var text = go.AddComponent<TextMesh>();
            text.font = BuiltinFont;
            text.fontSize = FontSize;
            text.characterSize = CharacterSize;
            text.anchor = TextAnchor.LowerCenter;
            text.alignment = TextAlignment.Center;
            text.richText = false;
            text.color = color;
            var r = go.GetComponent<MeshRenderer>();
            if (BuiltinFont != null) r.sharedMaterial = BuiltinFont.material;
            NoLighting(r);
            return text;
        }

        static void NoLighting(MeshRenderer r)
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
    }
}
