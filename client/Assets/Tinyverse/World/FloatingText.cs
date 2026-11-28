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
        public float MaxScreenFraction { get; set; } = 0.028f;

        /// <summary>Smallest on-screen height of one line while it may still grow, fraction of the screen height.</summary>
        public float MinScreenFraction { get; set; } = 0.017f;

        /// <summary>Largest growth factor in world space; past it, far text gets smaller and then fades.</summary>
        public float MaxWorldScale { get; set; } = 3f;

        /// <summary>Closer than this to the camera the text is invisible, metres.</summary>
        public float NearHide { get; set; } = 0.6f;

        /// <summary>From this distance on the text is fully opaque, metres.</summary>
        public float NearFull { get; set; } = 1.2f;

        /// <summary>Distance where fading starts, metres. Shorter than name tags' so a town of signs stays calm.</summary>
        public float FadeStart { get; set; } = 18f;

        /// <summary>Distance where the text is gone (and costs only a distance check), metres.</summary>
        public float FadeEnd { get; set; } = 26f;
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
        internal TextMesh[] Outline;
        internal float AppliedAlpha = -1f;
        internal bool Active;
        internal int Index;

        /// <summary>The text shown (line breaks included).</summary>
        public string Text => Main.text;

        /// <summary>The label's root object; its position is the bottom centre of the text.</summary>
        public Transform Transform => Tf;

        /// <summary>The text mesh in front (white); the outline copies sit behind it.</summary>
        public TextMesh TextMesh => Main;

        /// <summary>Opacity from distance fading after the last refresh, 0..1.</summary>
        public float Alpha => Mathf.Max(0f, AppliedAlpha);

        /// <summary>True when drawn at all after the last refresh.</summary>
        public bool IsShown => Active && AppliedAlpha > 0.001f;
    }

    /// <summary>
    /// Draws prims' floating text (<see cref="PrimData.Text"/>) above them in the style of avatar name tags:
    /// white legacy <see cref="TextMesh"/> text with a dark four-way outline, facing the camera, sized in screen
    /// terms and faded by distance. One component updates every label in a single LateUpdate, with no
    /// allocation per frame; a label beyond <see cref="FloatingTextSettings.FadeEnd"/> is deactivated and costs
    /// one distance check. Created by <see cref="ObjectRegistry"/> when the first text appears.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public sealed class FloatingTextLayer : MonoBehaviour
    {
        // The same text metrics and colours as the avatar name tags (Tinyverse.Avatars.NameTag).
        const int FontSize = 64;
        const float CharacterSize = 0.035f;
        const float OutlineOffset = 0.012f;

        /// <summary>World height of one line at scale 1, metres (TextMesh: fontSize × characterSize / 10).</summary>
        public const float BaseLineHeight = FontSize * CharacterSize / 10f;

        static readonly Color TextColor = Color.white;
        static readonly Color OutlineColor = new Color(0.05f, 0.06f, 0.09f, 0.9f);
        static readonly Vector2[] OutlineOffsets =
        {
            new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(1f, 1f),
        };
        static Font font;

        readonly List<FloatingTextLabel> labels = new List<FloatingTextLabel>();
        readonly Dictionary<ulong, FloatingTextLabel> byId = new Dictionary<ulong, FloatingTextLabel>();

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
            if (l.Main.text != text)
            {
                l.Main.text = text;
                foreach (var o in l.Outline) o.text = text;
            }
            // Place it at once so it is right before the next refresh, and refresh it with the camera if known.
            var cam = ViewCamera;
            if (cam != null) RefreshOne(l, cam);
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
            ObjectRegistry.DestroyObject(l.Go);
        }

        Camera ViewCamera => Settings.Camera != null ? Settings.Camera : Camera.main;

        void LateUpdate()
        {
            var cam = ViewCamera;
            if (cam != null) Refresh(cam);
        }

        /// <summary>Places, turns, sizes and fades every label for this camera. Called every frame by LateUpdate.</summary>
        public void Refresh(Camera cam)
        {
            if (cam == null) return;
            for (int i = labels.Count - 1; i >= 0; i--)
            {
                var l = labels[i];
                if (l.Target == null)
                {
                    Remove(l.Id);
                    continue;
                }
                RefreshOne(l, cam);
            }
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
            float scale = cam.orthographic ? 1f : ScaleFor(depth, cam.fieldOfView, s.MinScreenFraction, s.MaxScreenFraction, s.MaxWorldScale);
            l.Tf.SetPositionAndRotation(anchor, camRot);
            l.Tf.localScale = new Vector3(scale, scale, scale);
            ApplyAlpha(l, a);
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
        }

        static void ApplyAlpha(FloatingTextLabel l, float a)
        {
            // Colour writes rebuild the text meshes, so only noticeable changes are applied.
            if (Mathf.Abs(a - l.AppliedAlpha) < 0.02f && !(a >= 1f && l.AppliedAlpha < 1f)) return;
            l.AppliedAlpha = a;
            var c = TextColor;
            c.a *= a;
            l.Main.color = c;
            var o = OutlineColor;
            o.a *= a;
            foreach (var t in l.Outline) t.color = o;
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
            l.Outline = new TextMesh[OutlineOffsets.Length];
            for (int i = 0; i < OutlineOffsets.Length; i++)
            {
                var o = OutlineOffsets[i] * OutlineOffset;
                l.Outline[i] = MakeText(l.Tf, "Outline" + i, new Vector3(o.x, o.y, 0.004f), OutlineColor);
            }
            l.Main = MakeText(l.Tf, "Text", Vector3.zero, TextColor);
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
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return text;
        }
    }
}
