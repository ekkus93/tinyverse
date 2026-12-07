using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.World
{
    /// <summary>
    /// Shared material for each surface preset. The materials are real assets under
    /// <c>Resources/Tinyverse/World/Materials/</c> so their shader variants survive
    /// build-time stripping. Per-object colour never touches them: it is a GPU-instanced
    /// property set through a MaterialPropertyBlock (see <see cref="ObjectRegistry"/>). An object with a picture
    /// draws with a shared copy that holds the picture (<see cref="AcquirePicture"/>).
    /// </summary>
    public static class PrimMaterials
    {
        public const string ShaderName = "Tinyverse/World/Prim";
        public const string ResourceFolder = "Tinyverse/World/Materials/";

        /// <summary>
        /// Instanced per-object colour as the shader consumes it: shading-space RGBA (linear in a
        /// linear-space project). Write it with <see cref="ToShaderColor"/> and SetVector.
        /// </summary>
        public static readonly int ColorId = Shader.PropertyToID("_PrimColor");

        /// <summary>
        /// Converts an sRGB colour (as in <see cref="PrimData.Color"/>, a hex code or a colour
        /// picker) to the value written to <see cref="ColorId"/>: linearised when the project
        /// renders in linear colour space, unchanged in gamma space. Alpha is never converted.
        /// </summary>
        public static Vector4 ToShaderColor(Color srgb)
        {
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
            {
                var l = srgb.linear;
                return new Vector4(l.r, l.g, l.b, srgb.a);
            }
            return new Vector4(srgb.r, srgb.g, srgb.b, srgb.a);
        }

        /// <summary>Instanced per-object highlight amount, 0 or 1.</summary>
        public static readonly int HighlightId = Shader.PropertyToID("_Highlight");

        static readonly Material[] cache = new Material[5];

        /// <summary>The resource path of a preset's material, relative to a Resources folder.</summary>
        public static string ResourcePath(PrimMaterial material) => ResourceFolder + "Prim" + material;

        /// <summary>The shared material for a preset. Never modify or destroy it.</summary>
        public static Material Get(PrimMaterial material)
        {
            int i = (int)material;
            if (i < 0 || i >= cache.Length) i = 0;
            if (cache[i] != null) return cache[i];

            var loaded = Resources.Load<Material>(ResourcePath((PrimMaterial)i));
            if (loaded == null)
            {
                Debug.LogError($"[World] material {ResourcePath((PrimMaterial)i)} missing from Resources; building one at runtime (may render pink in a player)");
                var shader = Shader.Find(ShaderName);
                loaded = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Lit"));
                loaded.name = "Prim" + (PrimMaterial)i + " (runtime)";
                Configure(loaded, (PrimMaterial)i);
            }
            cache[i] = loaded;
            return loaded;
        }

        static readonly Material[] twoSided = new Material[5];

        /// <summary>
        /// The preset's material drawn from both sides, for meshes (SPEC 22): a photographed model is often an open
        /// shell, and single-sided faces would show through it. Shared per preset; never modify it.
        /// </summary>
        public static Material TwoSided(PrimMaterial material)
        {
            int i = (int)material;
            if (i < 0 || i >= twoSided.Length) i = 0;
            if (twoSided[i] != null) return twoSided[i];
            var copy = new Material(Get((PrimMaterial)i)) { name = "Prim" + (PrimMaterial)i + " two-sided" };
            copy.SetFloat("_Cull", 0f); // Cull Off
            twoSided[i] = copy;
            return copy;
        }

        // ---------------------------------------------------------------- picture materials

        /// <summary>The shader's texture and texturing switch. They live in the material, never in a per-object block.</summary>
        public static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        public static readonly int UseTexId = Shader.PropertyToID("_UseTex");

        struct PictureKey : System.IEquatable<PictureKey>
        {
            public EntityId Image; public int Kind; public bool Both;
            public bool Equals(PictureKey o) => Image == o.Image && Kind == o.Kind && Both == o.Both;
            public override bool Equals(object o) => o is PictureKey k && Equals(k);
            public override int GetHashCode() => (Image.GetHashCode() * 397 ^ Kind) * 31 + (Both ? 1 : 0);
        }

        sealed class Picture { public PictureKey Key; public Material Material; public int Users; }

        static readonly Dictionary<PictureKey, Picture> pictures = new Dictionary<PictureKey, Picture>();
        static readonly Dictionary<Material, Picture> pictureOf = new Dictionary<Material, Picture>();

        /// <summary>How many picture materials are alive: one per picture, material kind and sidedness in use.</summary>
        public static int PictureMaterialCount => pictures.Count;

        /// <summary>
        /// The material that draws <paramref name="image"/> on a preset (SPEC 21): a copy of the preset's asset material
        /// (the two-sided one for a mesh) with the image set and texturing on, shared by every object that draws that
        /// image on that preset. Counts a user: give it back with <see cref="ReleasePicture"/>. Keeping the image in the
        /// material rather than in each object's property block is what lets plain objects draw instanced together.
        /// </summary>
        public static Material AcquirePicture(Texture image, PrimMaterial material, bool bothSides)
        {
            var key = new PictureKey { Image = image.GetEntityId(), Kind = (int)material, Both = bothSides };
            if (!pictures.TryGetValue(key, out var p))
            {
                var m = new Material(bothSides ? TwoSided(material) : Get(material))
                {
                    name = "Prim" + material + (bothSides ? " two-sided " : " ") + image.name,
                };
                m.SetTexture(MainTexId, image);
                m.SetFloat(UseTexId, 1f);
                p = new Picture { Key = key, Material = m };
                pictures.Add(key, p);
                pictureOf.Add(m, p);
            }
            p.Users++;
            return p.Material;
        }

        /// <summary>Gives back a material from <see cref="AcquirePicture"/>; the last user destroys it.</summary>
        public static void ReleasePicture(Material m)
        {
            if (m == null || !pictureOf.TryGetValue(m, out var p)) return;
            if (--p.Users > 0) return;
            pictures.Remove(p.Key);
            pictureOf.Remove(m);
            ObjectRegistry.DestroyObject(m);
        }

        // ------------------------------------------------------------ selection outline

        public const string OutlineShaderName = "Tinyverse/World/PrimOutline";

        /// <summary>Bright outline band colour (sRGB) and the faint body pulse colour.</summary>
        public static readonly Color OutlineColor = new Color(1f, 0.72f, 0.05f, 1f);

        /// <summary>Dark line drawn tight against the silhouette, inside the bright band.</summary>
        public static readonly Color OutlineInnerColor = new Color(0.06f, 0.05f, 0.04f, 1f);

        /// <summary>Strength of the faint emissive pulse on a highlighted prim's body.</summary>
        public const float HighlightFill = 0.03f;

        /// <summary>The three outline passes, in draw order.</summary>
        public enum OutlineLayer { Mask, Outer, Inner }

        static Material[] outline;

        public static string OutlineResourcePath(OutlineLayer layer) => ResourceFolder + "PrimOutline" + layer;

        /// <summary>
        /// The shared materials of the selection outline renderer, in draw order (mask, outer,
        /// inner). Never modify or destroy them.
        /// </summary>
        public static Material[] GetOutlineMaterials()
        {
            if (outline != null && outline[0] != null) return outline;
            var layers = (OutlineLayer[])System.Enum.GetValues(typeof(OutlineLayer));
            outline = new Material[layers.Length];
            foreach (var layer in layers)
            {
                var m = Resources.Load<Material>(OutlineResourcePath(layer));
                if (m == null)
                {
                    Debug.LogError($"[World] material {OutlineResourcePath(layer)} missing from Resources; building one at runtime");
                    var shader = Shader.Find(OutlineShaderName);
                    m = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Unlit")) { name = "PrimOutline" + layer + " (runtime)" };
                    ConfigureOutline(m, layer);
                }
                outline[(int)layer] = m;
            }
            return outline;
        }

        // -------------------------------------------------------------- hover outline

        /// <summary>
        /// The hover outline's band (sRGB): a light sky blue, distinct from the selection's amber, bright enough to
        /// stand out on dark objects; the dark lines on both sides of it carry it on light ones.
        /// </summary>
        public static readonly Color HoverOutlineColor = new Color(0.45f, 0.86f, 1f, 1f);

        /// <summary>The translucent dark rim outside the hover band.</summary>
        public static readonly Color HoverOutlineRimColor = new Color(0.02f, 0.04f, 0.08f, 0.6f);

        /// <summary>The hover outline's layers, in draw order. The mask is the selection's.</summary>
        public enum HoverLayer { Rim, Band, Inner }

        /// <summary>Widths of the hover layers, in units of the screen-relative outline width (the selection's band is 1).</summary>
        public const float HoverRimGrow = 2.1f, HoverBandGrow = 1.7f, HoverInnerGrow = 0.45f;

        /// <summary>Resource path of the hover outline's band material.</summary>
        public const string HoverOutlineResourcePath = ResourceFolder + "PrimOutlineHover";

        /// <summary>Resource path of one hover layer's material.</summary>
        public static string HoverOutlineLayerPath(HoverLayer layer) =>
            layer == HoverLayer.Band ? HoverOutlineResourcePath : HoverOutlineResourcePath + layer;

        static Material[] hoverOutline;

        /// <summary>
        /// The shared materials of the hover outline renderer, in draw order: the selection's mask, a translucent
        /// dark rim, the light band and a dark inner line, so a hovered object reads on light and dark surroundings.
        /// Never modify or destroy them.
        /// </summary>
        public static Material[] GetHoverOutlineMaterials()
        {
            if (hoverOutline != null && System.Array.TrueForAll(hoverOutline, m => m != null)) return hoverOutline;
            var sel = GetOutlineMaterials();
            var layers = (HoverLayer[])System.Enum.GetValues(typeof(HoverLayer));
            hoverOutline = new Material[layers.Length + 1];
            hoverOutline[0] = sel[(int)OutlineLayer.Mask];
            foreach (var layer in layers)
            {
                string path = HoverOutlineLayerPath(layer);
                var m = Resources.Load<Material>(path);
                if (m == null)
                {
                    Debug.LogError($"[World] material {path} missing from Resources; building one at runtime");
                    var shader = Shader.Find(OutlineShaderName);
                    m = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Unlit")) { name = "PrimOutlineHover" + layer + " (runtime)" };
                    ConfigureHoverOutline(m, layer);
                }
                hoverOutline[(int)layer + 1] = m;
            }
            return hoverOutline;
        }

        /// <summary>Sets a material up as one layer of the hover outline (asset authoring and fallback).</summary>
        public static void ConfigureHoverOutline(Material m, HoverLayer layer)
        {
            ConfigureOutline(m, OutlineLayer.Outer);
            m.SetFloat("_MinWidth", 0.01f);
            switch (layer)
            {
                case HoverLayer.Rim:
                    m.SetFloat("_Grow", HoverRimGrow);
                    m.SetColor("_OutlineColor", HoverOutlineRimColor);
                    m.SetFloat("_PulseAmount", 0f);
                    m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                    m.renderQueue = (int)RenderQueue.Transparent + 11;
                    break;
                case HoverLayer.Band:
                    m.SetFloat("_Grow", HoverBandGrow);
                    m.SetColor("_OutlineColor", HoverOutlineColor);
                    m.SetColor("_PulseColor", new Color(0.85f, 0.97f, 1f, 1f));
                    m.SetFloat("_PulseAmount", 0.5f);
                    m.renderQueue = (int)RenderQueue.Transparent + 12;
                    break;
                case HoverLayer.Inner:
                    m.SetFloat("_Grow", HoverInnerGrow);
                    m.SetColor("_OutlineColor", OutlineInnerColor);
                    m.SetFloat("_PulseAmount", 0f);
                    m.renderQueue = (int)RenderQueue.Transparent + 13;
                    break;
            }
        }

        /// <summary>Sets a material up as one layer of the selection outline (asset authoring and fallback).</summary>
        public static void ConfigureOutline(Material m, OutlineLayer layer)
        {
            m.enableInstancing = true;
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.Zero);
            m.SetColor("_PulseColor", new Color(1f, 0.95f, 0.6f, 1f));
            m.SetFloat("_WidthPerMetre", 0.006f);
            m.SetFloat("_MinWidth", 0.015f);
            m.SetFloat("_MaxWidth", 0.6f);
            switch (layer)
            {
                case OutlineLayer.Mask:
                    m.SetFloat("_Grow", 0f);
                    m.SetFloat("_ColorMask", 0f);
                    m.SetFloat("_StencilComp", (float)CompareFunction.Always);
                    m.SetFloat("_StencilPass", (float)StencilOp.Replace);
                    m.SetFloat("_OffsetUnits", -1f);
                    m.SetColor("_OutlineColor", Color.black);
                    m.SetFloat("_PulseAmount", 0f);
                    m.renderQueue = (int)RenderQueue.Transparent + 10;
                    break;
                case OutlineLayer.Outer:
                    m.SetFloat("_Grow", 1f);
                    m.SetFloat("_ColorMask", 15f);
                    m.SetFloat("_StencilComp", (float)CompareFunction.NotEqual);
                    m.SetFloat("_StencilPass", (float)StencilOp.Keep);
                    m.SetFloat("_OffsetUnits", 0f);
                    m.SetColor("_OutlineColor", OutlineColor);
                    m.SetFloat("_PulseAmount", 0.35f);
                    m.renderQueue = (int)RenderQueue.Transparent + 11;
                    break;
                case OutlineLayer.Inner:
                    m.SetFloat("_Grow", 0.35f);
                    m.SetFloat("_ColorMask", 15f);
                    m.SetFloat("_StencilComp", (float)CompareFunction.NotEqual);
                    m.SetFloat("_StencilPass", (float)StencilOp.Keep);
                    m.SetFloat("_OffsetUnits", 0f);
                    m.SetColor("_OutlineColor", OutlineInnerColor);
                    m.SetFloat("_PulseAmount", 0f);
                    m.renderQueue = (int)RenderQueue.Transparent + 12;
                    break;
            }
        }

        /// <summary>
        /// Sets a material up as the given preset. Used to author the material assets and as a
        /// fallback; at runtime the assets are used as they are.
        /// </summary>
        public static void Configure(Material m, PrimMaterial preset)
        {
            m.enableInstancing = true;
            m.SetColor("_PrimColor", Color.white);
            m.SetFloat("_Highlight", 0);
            m.SetFloat("_Metallic", 0);
            m.SetFloat("_Opacity", 1);
            m.SetFloat("_EmissionStrength", 0);
            m.SetFloat("_Cull", (float)CullMode.Back);
            m.SetColor("_HighlightColor", OutlineColor);
            m.SetFloat("_HighlightFill", HighlightFill);
            SetOpaque(m);
            m.DisableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;

            switch (preset)
            {
                case PrimMaterial.Matte:
                    m.SetFloat("_Smoothness", 0.15f);
                    break;
                case PrimMaterial.Glossy:
                    m.SetFloat("_Smoothness", 0.85f);
                    break;
                case PrimMaterial.Metal:
                    m.SetFloat("_Smoothness", 0.75f);
                    m.SetFloat("_Metallic", 1f);
                    break;
                case PrimMaterial.Glass:
                    m.SetFloat("_Smoothness", 0.95f);
                    m.SetFloat("_Opacity", 0.35f);
                    SetTransparent(m);
                    break;
                case PrimMaterial.Emissive:
                    m.SetFloat("_Smoothness", 0.3f);
                    m.SetFloat("_EmissionStrength", 2.5f);
                    m.EnableKeyword("_EMISSION");
                    m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                    break;
            }
        }

        static void SetOpaque(Material m)
        {
            m.SetFloat("_Surface", 0);
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.Zero);
            m.SetFloat("_ZWrite", 1);
            m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetOverrideTag("RenderType", "Opaque");
            m.renderQueue = (int)RenderQueue.Geometry;
            m.SetShaderPassEnabled("DepthOnly", true);
            m.SetShaderPassEnabled("ShadowCaster", true);
        }

        // Premultiplied alpha keeps specular highlights at full strength on see-through glass.
        static void SetTransparent(Material m)
        {
            m.SetFloat("_Surface", 1);
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("ShadowCaster", false);
        }
    }
}
