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
        /// Labels that overlap on screen: the farther one is nudged up by at most this many of its own heights to
        /// clear the nearer; if that is not enough it fades out until there is room. Zero only fades.
        /// </summary>
        public float MaxNudge { get; set; } = 0.75f;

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
        internal float Declutter = 1f;  // 1 shown, 0 hidden behind a nearer label
        internal float ShiftPixels;     // upward nudge on screen
        internal float TargetShift;
        internal bool TargetHidden;
        internal bool WasShown;         // drawn in the previous refresh (else it takes its place at once)
        internal float Depth;
        internal Rect ScreenRect;
        internal int FontBucket = -1;
        internal bool Active;
        internal int Index;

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

        /// <summary>1 when free, falling to 0 while a nearer label covers it on screen.</summary>
        public float DeclutterAlpha => Declutter;

        /// <summary>How far (pixels) the label is lifted to clear a nearer one.</summary>
        public float NudgePixels => ShiftPixels;

        /// <summary>The label's rectangle on screen in the last refresh (pixels, y up), before any nudge.</summary>
        public Rect ScreenRectangle => ScreenRect;

        /// <summary>Font size the text is rasterised at now (smaller when the text is small on screen, so it stays crisp).</summary>
        public int FontSize => Main.fontSize;

        /// <summary>True when drawn at all after the last refresh.</summary>
        public bool IsShown => Active && AppliedAlpha > 0.001f;
    }

    /// <summary>
    /// Keeps floating text from piling up: labels are taken nearest first; one that overlaps a label already placed
    /// is nudged upward (a little: <see cref="FloatingTextSettings.MaxNudge"/>), and if that is not enough it is
    /// hidden. Pure and allocation-free (the caller passes the lists), so it is tested without rendering.
    /// </summary>
    public static class FloatingTextDeclutter
    {
        /// <summary>Gap kept between labels, pixels.</summary>
        public const float GapPixels = 2f;

        /// <summary>Extra clearance a hidden label needs before it shows again, pixels (no flicker at the edge).</summary>
        public const float ShowAgainMargin = 4f;

        /// <summary>
        /// For rectangles given nearest first (screen pixels, y up): the upward shift of each and whether it is
        /// hidden. <paramref name="wasHidden"/> (may be null) marks those hidden last time; they need
        /// <see cref="ShowAgainMargin"/> more room to come back. <paramref name="placed"/> is scratch space.
        /// </summary>
        public static void Resolve(IReadOnlyList<Rect> nearestFirst, IReadOnlyList<bool> wasHidden, float maxNudge,
            List<float> shifts, List<bool> hidden, List<Rect> placed, float gap = GapPixels)
        {
            shifts.Clear();
            hidden.Clear();
            placed.Clear();
            for (int i = 0; i < nearestFirst.Count; i++)
            {
                var r = nearestFirst[i];
                float margin = wasHidden != null && i < wasHidden.Count && wasHidden[i] ? ShowAgainMargin : 0f;
                float limit = Mathf.Max(0f, maxNudge) * r.height;
                float shift = 0f;
                bool blocked = false;
                // Each pass lifts the rectangle above one blocker; at most one pass per placed rectangle.
                for (int pass = 0; pass <= placed.Count; pass++)
                {
                    bool moved = false;
                    for (int k = 0; k < placed.Count; k++)
                    {
                        var p = placed[k];
                        float yMin = r.yMin + shift, yMax = r.yMax + shift;
                        bool overlaps = r.xMin < p.xMax + gap + margin && r.xMax > p.xMin - gap - margin
                                        && yMin < p.yMax + gap + margin && yMax > p.yMin - gap - margin;
                        if (!overlaps) continue;
                        shift = p.yMax + gap + margin - r.yMin;
                        moved = true;
                    }
                    if (!moved) break;
                    if (shift > limit + 1e-3f)
                    {
                        blocked = true;
                        break;
                    }
                }
                if (blocked)
                {
                    shifts.Add(0f);
                    hidden.Add(true);
                    continue;
                }
                shifts.Add(shift);
                hidden.Add(false);
                placed.Add(new Rect(r.x, r.y + shift, r.width, r.height));
            }
        }

        /// <summary>Convenience for tests: <see cref="Resolve(IReadOnlyList{Rect}, IReadOnlyList{bool}, float, List{float}, List{bool}, List{Rect}, float)"/> into new lists.</summary>
        public static (List<float> Shifts, List<bool> Hidden) Resolve(IReadOnlyList<Rect> nearestFirst, float maxNudge, IReadOnlyList<bool> wasHidden = null)
        {
            var shifts = new List<float>();
            var hidden = new List<bool>();
            Resolve(nearestFirst, wasHidden, maxNudge, shifts, hidden, new List<Rect>());
            return (shifts, hidden);
        }
    }

    /// <summary>
    /// Draws prims' floating text (<see cref="PrimData.Text"/>) above them in the style of avatar name tags:
    /// white legacy <see cref="TextMesh"/> text with a dark four-way outline on a translucent dark rounded plate,
    /// facing the camera, sized in screen terms (never smaller than <see cref="FloatingTextSettings.MinScreenFraction"/>
    /// of the screen until <see cref="FloatingTextSettings.MaxWorldScale"/>) and faded by distance. The font is
    /// rasterised near the size it shows at, so small far text stays crisp instead of shimmering. Labels that would
    /// overlap on screen are sorted out by <see cref="FloatingTextDeclutter"/>, the nearest winning, with the changes
    /// eased so nothing jumps. One component updates every label in a single LateUpdate, with no allocation per
    /// frame; a label beyond <see cref="FloatingTextSettings.FadeEnd"/> is deactivated and costs one distance check.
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

        /// <summary>Resource path of the plate's material.</summary>
        public const string BackingResourcePath = PrimMaterials.ResourceFolder + "TextBacking";

        /// <summary>How quickly nudges and declutter fades follow their targets (1/s).</summary>
        const float EaseRate = 10f;

        static readonly Color TextColor = Color.white;
        static readonly Color OutlineColor = new Color(0.05f, 0.06f, 0.09f, 0.9f);
        static readonly Color BackingColor = new Color(0.04f, 0.05f, 0.08f, 1f);
        static readonly Vector2[] OutlineOffsets =
        {
            new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(1f, 1f),
        };
        static Font font;
        static Material backingMaterial;

        // Scratch for building plate meshes and the declutter pass; reused, so nothing allocates per frame.
        static readonly List<Vector3> quadVerts = new List<Vector3> { default, default, default, default };
        static readonly List<Vector2> quadLocal = new List<Vector2> { default, default, default, default };
        static readonly List<Vector4> quadBox = new List<Vector4> { default, default, default, default };
        static readonly List<Color32> quadColors = new List<Color32> { default, default, default, default };
        static readonly int[] quadTris = { 0, 2, 1, 1, 2, 3 };

        readonly List<FloatingTextLabel> labels = new List<FloatingTextLabel>();
        readonly Dictionary<ulong, FloatingTextLabel> byId = new Dictionary<ulong, FloatingTextLabel>();
        readonly List<FloatingTextLabel> shown = new List<FloatingTextLabel>();
        readonly List<Rect> rects = new List<Rect>();
        readonly List<bool> wasHidden = new List<bool>();
        readonly List<float> shifts = new List<float>();
        readonly List<bool> hidden = new List<bool>();
        readonly List<Rect> placed = new List<Rect>();
        // Insertion sort, nearest first: no allocation (List.Sort with a comparer allocates a delegate), and the
        // order barely changes from one frame to the next, so it is close to linear.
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

        static bool Before(FloatingTextLabel a, FloatingTextLabel b) => a.Depth < b.Depth || (a.Depth == b.Depth && a.Id < b.Id);

        /// <summary>Sizing and fading; shared with the registry.</summary>
        public FloatingTextSettings Settings { get; set; } = new FloatingTextSettings();

        public int Count => labels.Count;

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

        internal static FloatingTextLayer Create(Transform parent, FloatingTextSettings settings)
        {
            var go = new GameObject("FloatingText");
            go.transform.SetParent(parent, false);
            var layer = go.AddComponent<FloatingTextLayer>();
            layer.Settings = settings;
            return layer;
        }

        public bool TryGet(ulong id, out FloatingTextLabel label) => byId.TryGetValue(id, out label);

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
            ObjectRegistry.DestroyObject(l.BackingMesh);
            ObjectRegistry.DestroyObject(l.Go);
        }

        void OnDestroy()
        {
            foreach (var l in labels) ObjectRegistry.DestroyObject(l.BackingMesh);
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

        /// <summary>Places, turns, sizes and fades every label; nudges and declutter fades move <paramref name="dt"/> seconds on.</summary>
        public void Refresh(Camera cam, float dt)
        {
            if (cam == null) return;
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
                    l.ShiftPixels = 0f;
                    if (l.Active) ApplyAlpha(l, l.DistanceAlpha * l.Declutter);
                }
            }

            // Nearest first: a near label stays where it is, farther ones make way.
            SortByDepth(shown);
            rects.Clear();
            wasHidden.Clear();
            foreach (var l in shown)
            {
                rects.Add(l.ScreenRect);
                wasHidden.Add(l.WasShown && l.TargetHidden);
            }
            FloatingTextDeclutter.Resolve(rects, wasHidden, Settings.MaxNudge, shifts, hidden, placed);

            float k = float.IsPositiveInfinity(dt) ? 1f : 1f - Mathf.Exp(-EaseRate * Mathf.Max(0f, dt));
            var camUp = cam.transform.up;
            for (int i = 0; i < shown.Count; i++)
            {
                var l = shown[i];
                l.TargetHidden = hidden[i];
                l.TargetShift = shifts[i];
                // A label that just appeared takes its place at once; one already shown glides.
                float kk = l.WasShown ? k : 1f;
                l.ShiftPixels = Mathf.Lerp(l.ShiftPixels, l.TargetShift, kk);
                l.Declutter = Mathf.Lerp(l.Declutter, l.TargetHidden ? 0f : 1f, kk);
                if (l.Declutter < 0.01f) l.Declutter = 0f;
                else if (l.Declutter > 0.99f) l.Declutter = 1f;
                l.WasShown = true;
                if (l.ShiftPixels > 0.01f) l.Tf.position += camUp * (l.ShiftPixels * WorldPerPixel(cam, l.Depth));
                ApplyAlpha(l, l.DistanceAlpha * l.Declutter);
            }
        }

        void ReserveScratch(int n)
        {
            n = Mathf.Max(n, 2 * shown.Capacity);
            shown.Capacity = n;
            rects.Capacity = n;
            wasHidden.Capacity = n;
            shifts.Capacity = n;
            hidden.Capacity = n;
            placed.Capacity = n;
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
            return sp.x + w > 0f && sp.x - w < cam.pixelWidth && sp.y + h > 0f && sp.y - h < cam.pixelHeight;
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
            l.Depth = depth;
            l.DistanceAlpha = a;
            float scale = cam.orthographic ? 1f : ScaleFor(depth, cam.fieldOfView, s.MinScreenFraction, s.MaxScreenFraction, s.MaxWorldScale);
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
                l.ShiftPixels = 0f;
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
            var b = l.MainRenderer.localBounds;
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
                EstimateTextSize(l.Value, out w, out h);
                cx = 0f;
                cy = 0.5f * h;
            }
            var box = new Vector4(cx, cy + PadY, 0.5f * w + PadX, 0.5f * h + PadY);
            if ((box - l.Box).sqrMagnitude < 1e-8f && l.BackingMesh.vertexCount == 4) return;
            l.Box = box;
            float r = Mathf.Min(CornerRadius, Mathf.Min(box.z, box.w));
            for (int i = 0; i < 4; i++)
            {
                float sx = (i & 1) == 0 ? -1f : 1f, sy = (i & 2) == 0 ? -1f : 1f;
                var local = new Vector2(sx * box.z, sy * box.w);
                quadVerts[i] = new Vector3(box.x + local.x, box.y + local.y, 0.008f);
                quadLocal[i] = local;
                quadBox[i] = new Vector4(box.z, box.w, r, 0f);
            }
            var m = l.BackingMesh;
            m.Clear();
            m.SetVertices(quadVerts);
            m.SetUVs(0, quadLocal);
            m.SetUVs(1, quadBox);
            SetQuadColor(l, Mathf.Max(0f, l.AppliedAlpha));
            m.SetTriangles(quadTris, 0, false);
            m.RecalculateBounds();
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

        void SetQuadColor(FloatingTextLabel l, float a)
        {
            var c = BackingColor;
            c.a = Mathf.Clamp01(Settings.BackingOpacity * a);
            Color32 c32 = c;
            for (int i = 0; i < 4; i++) quadColors[i] = c32;
            if (l.BackingMesh.vertexCount == 4) l.BackingMesh.SetColors(quadColors);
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
            SetQuadColor(l, a);
            bool visible = a > 0.001f;
            if (l.BackingRenderer.enabled != visible) l.BackingRenderer.enabled = visible;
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
