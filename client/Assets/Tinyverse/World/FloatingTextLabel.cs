using UnityEngine;

namespace Tinyverse.World
{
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
}
