using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.World
{
    /// <summary>
    /// Creates, updates and removes the GameObjects of prims from plain data. Main thread only.
    /// Each prim is one GameObject with a MeshFilter (shared mesh), a MeshRenderer (shared preset
    /// material plus a MaterialPropertyBlock carrying the instanced colour and highlight) and one
    /// collider, a trigger when the prim is not solid or is water.
    /// </summary>
    public sealed class ObjectRegistry
    {
        /// <summary>How long a smoothed transform change takes, in seconds.</summary>
        public const float SmoothDuration = 0.1f;

        /// <summary>Smallest scale per axis, matching the protocol's minimum.</summary>
        public const float MinScale = 0.01f;

        /// <summary>Thickness of a plane's box collider, in metres.</summary>
        public const float PlaneColliderThickness = 0.02f;

        enum ColliderKind { None, Box, Sphere, ConvexMesh }

        sealed class Entry
        {
            public PrimData Data;
            public GameObject Go;
            public Transform Tf;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Collider Collider;
            public ColliderKind Kind;
            public bool Local;
            public bool Highlighted;
            public bool Hovered;
            public Material Picture; // shared picture material in use (PrimMaterials.AcquirePicture), or null
            public MeshFilter Outline; // child renderer of the selection or hover outline, only while shown

            // Smoothing state; SmoothIndex is the position in the smoothing list, or -1.
            public int SmoothIndex = -1;
            public float Elapsed;
            public Vector3 FromPos, ToPos, FromScale, ToScale;
            public Quaternion FromRot, ToRot;
        }

        readonly Transform parent;
        readonly Dictionary<ulong, Entry> entries = new Dictionary<ulong, Entry>();
        readonly Dictionary<Collider, ulong> byCollider = new Dictionary<Collider, ulong>();
        readonly HashSet<ulong> water = new HashSet<ulong>();
        readonly List<Entry> smoothing = new List<Entry>();
        readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        readonly FloatingTextSettings textSettings = new FloatingTextSettings();
        FloatingTextLayer texts;

        public ObjectRegistry(Transform parent)
        {
            this.parent = parent;
        }

        /// <summary>Sizing, fading and the camera of floating text (<see cref="PrimData.Text"/>).</summary>
        public FloatingTextSettings TextSettings => textSettings;

        /// <summary>
        /// The component that draws floating text, created under <see cref="Parent"/> when the first text
        /// appears; null before that.
        /// </summary>
        public FloatingTextLayer FloatingText => texts != null ? texts : null;

        /// <summary>The floating text of a prim, if it has any.</summary>
        public bool TryGetFloatingText(ulong id, out FloatingTextLabel label)
        {
            label = null;
            return texts != null && texts.TryGet(id, out label);
        }

        /// <summary>
        /// Places, turns, sizes and fades all floating text for a camera now. The layer does this by itself
        /// every frame in play mode; call it in edit mode or right after a change.
        /// </summary>
        public void RefreshFloatingText(Camera camera)
        {
            if (texts != null) texts.Refresh(camera);
        }

        public event Action<PrimData> Added;
        public event Action<PrimData> Changed;
        public event Action<ulong> Removed;

        /// <summary>The transform prims are created under (may be null: scene root).</summary>
        public Transform Parent => parent;

        public int Count => entries.Count;

        /// <summary>Number of prims currently easing towards a target. Tick costs only this many.</summary>
        public int SmoothingCount => smoothing.Count;

        /// <summary>The stored data of every prim, in no particular order.</summary>
        public IEnumerable<PrimData> All
        {
            get
            {
                foreach (var e in entries.Values) yield return e.Data;
            }
        }

        public bool Contains(ulong id) => entries.ContainsKey(id);

        /// <summary>
        /// Creates a prim or changes an existing one. With <paramref name="smooth"/> the visible
        /// transform eases to the new one over <see cref="SmoothDuration"/>; otherwise it snaps.
        /// The GameObject is kept for every change; only the collider is replaced when its type
        /// must change. The stored data is normalised (zero quaternion becomes identity, scale
        /// clamped to <see cref="MinScale"/>).
        /// </summary>
        public void Upsert(PrimData data, bool smooth = false)
        {
            data = Normalise(data);
            if (!entries.TryGetValue(data.Id, out var e))
            {
                e = Create(data);
                entries.Add(data.Id, e);
                Added?.Invoke(e.Data);
                return;
            }

            var old = e.Data;
            e.Data = data;

            if (old.Shape != data.Shape)
            {
                e.Filter.sharedMesh = MeshFor(data);
                if (e.Outline != null) e.Outline.sharedMesh = e.Filter.sharedMesh;
                if (texts != null) texts.SetShape(data.Id, data.Shape);
            }
            UpdateCollider(e, old.Shape != data.Shape);
            if (old.Blocks != data.Blocks)
                e.Collider.isTrigger = !data.Blocks;
            if (old.Water != data.Water)
            {
                if (data.Water) water.Add(data.Id);
                else water.Remove(data.Id);
            }
            if (old.Material != data.Material || old.Texture != data.Texture || old.Mesh != data.Mesh)
                ApplyMaterial(e);
            if (old.Color != data.Color)
                ApplyProperties(e);

            if (!e.Local)
            {
                if (smooth)
                    BeginSmoothing(e);
                else
                    Snap(e);
            }
            if (old.Text != data.Text) ApplyText(e);
            Changed?.Invoke(e.Data);
        }

        /// <summary>Destroys a prim. Returns false if the id is unknown.</summary>
        public bool Remove(ulong id)
        {
            if (!entries.TryGetValue(id, out var e)) return false;
            entries.Remove(id);
            StopSmoothing(e);
            if (e.Collider != null) byCollider.Remove(e.Collider);
            water.Remove(id);
            if (texts != null) texts.Remove(id);
            PrimMaterials.ReleasePicture(e.Picture);
            e.Picture = null;
            DestroyObject(e.Go);
            Removed?.Invoke(id);
            return true;
        }

        /// <summary>Destroys every prim, raising <see cref="Removed"/> for each, and the floating text layer.</summary>
        public void Clear()
        {
            var ids = new List<ulong>(entries.Keys);
            foreach (var id in ids) Remove(id);
            smoothing.Clear();
            byCollider.Clear();
            water.Clear();
            if (texts != null) DestroyObject(texts.gameObject);
            texts = null;
        }

        public bool TryGet(ulong id, out PrimData data)
        {
            if (entries.TryGetValue(id, out var e))
            {
                data = e.Data;
                return true;
            }
            data = default;
            return false;
        }

        /// <summary>The prim's GameObject, or null if the id is unknown.</summary>
        public GameObject GetGameObject(ulong id) => entries.TryGetValue(id, out var e) ? e.Go : null;

        /// <summary>How many prims are water (<see cref="PrimData.Water"/>).</summary>
        public int WaterCount => water.Count;

        /// <summary>
        /// Adds the collider of every water prim to <paramref name="into"/> (cleared first). Their colliders are
        /// triggers, so a physics query that ignores triggers never meets them: test them one by one with
        /// <see cref="Collider.Raycast"/>.
        /// </summary>
        public void GetWaterColliders(List<Collider> into)
        {
            into.Clear();
            foreach (var id in water)
                if (entries.TryGetValue(id, out var e) && e.Collider != null) into.Add(e.Collider);
        }

        /// <summary>Which prim a collider belongs to (for raycast picking).</summary>
        public bool TryGetId(Collider collider, out ulong id)
        {
            if (collider != null && byCollider.TryGetValue(collider, out id)) return true;
            id = 0;
            return false;
        }

        /// <summary>
        /// While true, <see cref="Upsert"/> for this id updates the stored data but leaves the
        /// visible transform to whoever is dragging it. When released, the prim eases back to
        /// the stored data.
        /// </summary>
        public void SetLocallyControlled(ulong id, bool controlled)
        {
            if (!entries.TryGetValue(id, out var e) || e.Local == controlled) return;
            e.Local = controlled;
            if (controlled)
                StopSmoothing(e);
            else
                BeginSmoothing(e);
        }

        public bool IsLocallyControlled(ulong id) => entries.TryGetValue(id, out var e) && e.Local;

        /// <summary>Turns the pulsing selection highlight on or off. Costs nothing per frame.</summary>
        public void SetHighlighted(ulong id, bool highlighted)
        {
            if (!entries.TryGetValue(id, out var e) || e.Highlighted == highlighted) return;
            e.Highlighted = highlighted;
            ApplyProperties(e);
            ApplyOutline(e);
        }

        /// <summary>
        /// Turns the soft hover outline on or off (a touchable prim under the pointer). The prim's material
        /// is not touched, so it works on every preset; the selection highlight wins while both are on.
        /// </summary>
        public void SetHovered(ulong id, bool hovered)
        {
            if (!entries.TryGetValue(id, out var e) || e.Hovered == hovered) return;
            e.Hovered = hovered;
            ApplyOutline(e);
            if (texts != null) texts.SetHovered(id, hovered);
        }

        public bool IsHovered(ulong id) => entries.TryGetValue(id, out var e) && e.Hovered;

        // Shows the selection outline, else the hover outline, else nothing (no child renderer at all).
        void ApplyOutline(Entry e)
        {
            var mats = e.Highlighted ? PrimMaterials.GetOutlineMaterials()
                : e.Hovered ? PrimMaterials.GetHoverOutlineMaterials()
                : null;
            if (mats == null)
            {
                if (e.Outline != null) DestroyObject(e.Outline.gameObject);
                e.Outline = null;
                return;
            }
            if (e.Outline == null)
            {
                var go = new GameObject("Outline");
                go.transform.SetParent(e.Tf, false);
                e.Outline = go.AddComponent<MeshFilter>();
                e.Outline.sharedMesh = e.Filter.sharedMesh;
                var nr = go.AddComponent<MeshRenderer>();
                nr.shadowCastingMode = ShadowCastingMode.Off;
                nr.receiveShadows = false;
                nr.lightProbeUsage = LightProbeUsage.Off;
                nr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
            // One submesh, three materials: Unity draws the mesh once per material
            // (mask, bright band, dark inner line), ordered by their render queues.
            e.Outline.GetComponent<MeshRenderer>().sharedMaterials = mats;
        }

        /// <summary>The outline renderer of a highlighted or hovered prim, or null.</summary>
        public MeshRenderer GetOutlineRenderer(ulong id) =>
            entries.TryGetValue(id, out var e) && e.Outline != null ? e.Outline.GetComponent<MeshRenderer>() : null;

        public bool IsHighlighted(ulong id) => entries.TryGetValue(id, out var e) && e.Highlighted;

        /// <summary>Advances smoothing. Touches only prims that are currently easing.</summary>
        public void Tick(float deltaTime)
        {
            for (int i = smoothing.Count - 1; i >= 0; i--)
            {
                var e = smoothing[i];
                e.Elapsed += deltaTime;
                float t = e.Elapsed >= SmoothDuration ? 1f : e.Elapsed / SmoothDuration;
                if (t >= 1f)
                {
                    e.Tf.SetLocalPositionAndRotation(e.ToPos, e.ToRot);
                    e.Tf.localScale = e.ToScale;
                    StopSmoothing(e);
                    continue;
                }
                float s = t * t * (3f - 2f * t);
                e.Tf.SetLocalPositionAndRotation(Vector3.LerpUnclamped(e.FromPos, e.ToPos, s),
                    Quaternion.SlerpUnclamped(e.FromRot, e.ToRot, s));
                e.Tf.localScale = Vector3.LerpUnclamped(e.FromScale, e.ToScale, s);
            }
        }

        // ---------------------------------------------------------------- internals

        static PrimData Normalise(PrimData d)
        {
            var q = d.Rotation;
            float len = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (len < 1e-6f || float.IsNaN(len)) d.Rotation = Quaternion.identity;
            else if (Mathf.Abs(len - 1f) > 1e-5f) d.Rotation = new Quaternion(q.x / len, q.y / len, q.z / len, q.w / len);
            d.Scale = new Vector3(Mathf.Max(MinScale, d.Scale.x), Mathf.Max(MinScale, d.Scale.y), Mathf.Max(MinScale, d.Scale.z));
            if ((int)d.Shape < 0 || (int)d.Shape > (int)PrimShape.Plane) d.Shape = PrimShape.Box;
            if ((int)d.Material < 0 || (int)d.Material > (int)PrimMaterial.Emissive) d.Material = PrimMaterial.Matte;
            return d;
        }

        // The scale actually applied to the transform: a plane ignores Y.
        static Vector3 VisibleScale(in PrimData d) =>
            d.Shape == PrimShape.Plane ? new Vector3(d.Scale.x, 1f, d.Scale.z) : d.Scale;

        Entry Create(PrimData data)
        {
            var go = new GameObject("Prim " + data.Id);
            var tf = go.transform;
            tf.SetParent(parent, false);
            tf.SetLocalPositionAndRotation(data.Position, data.Rotation);
            tf.localScale = VisibleScale(data);

            var e = new Entry
            {
                Data = data,
                Go = go,
                Tf = tf,
                Filter = go.AddComponent<MeshFilter>(),
                Renderer = go.AddComponent<MeshRenderer>(),
            };
            e.Filter.sharedMesh = MeshFor(data);
            e.Renderer.lightProbeUsage = LightProbeUsage.Off; // ambient probe only; keeps instancing simple
            e.Renderer.reflectionProbeUsage = ReflectionProbeUsage.Simple;
            e.Renderer.allowOcclusionWhenDynamic = true;
            ApplyMaterial(e);
            ApplyProperties(e);
            UpdateCollider(e, true);
            e.Collider.isTrigger = !data.Blocks;
            if (data.Water) water.Add(data.Id);
            if (!string.IsNullOrEmpty(data.Text)) ApplyText(e);
            return e;
        }

        void ApplyText(Entry e)
        {
            if (string.IsNullOrEmpty(e.Data.Text))
            {
                if (texts != null) texts.Remove(e.Data.Id);
                return;
            }
            if (texts == null) texts = FloatingTextLayer.Create(parent, textSettings);
            texts.Set(e.Data.Id, e.Tf, e.Data.Shape, e.Data.Text);
            if (e.Hovered) texts.SetHovered(e.Data.Id, true);
        }

        // The image of the object's asset, when it is loaded (SPEC 21, 22), else null.
        static Texture ImageFor(PrimData d) => TextureAssets.Get(d.Texture) ?? MeshAssets.ImageOf(d.Mesh);

        void ApplyMaterial(Entry e)
        {
            // A mesh is drawn from both sides (SPEC 22); a primitive keeps its single-sided material.
            bool mesh = !string.IsNullOrEmpty(e.Data.Mesh);
            // An object with a picture draws with the material that holds it, shared by every object with that picture;
            // the new one is taken before the old is given back so a reload to the same picture keeps its material.
            var image = ImageFor(e.Data);
            var picture = image != null ? PrimMaterials.AcquirePicture(image, e.Data.Material, mesh) : null;
            e.Renderer.sharedMaterial = picture != null ? picture
                : mesh ? PrimMaterials.TwoSided(e.Data.Material) : PrimMaterials.Get(e.Data.Material);
            PrimMaterials.ReleasePicture(e.Picture);
            e.Picture = picture;
            e.Renderer.shadowCastingMode = e.Data.Material == PrimMaterial.Glass ? ShadowCastingMode.Off : ShadowCastingMode.On;
        }

        // The block holds only the two instanced properties (colour and highlight), whatever the object shows. Any
        // other property in a block, such as the picture or the texturing switch, makes Unity draw the renderer on
        // its own instead of batching it with the others that share its material and mesh. The picture is in the
        // material instead (see ApplyMaterial).
        void ApplyProperties(Entry e)
        {
            block.Clear();
            block.SetVector(PrimMaterials.ColorId, PrimMaterials.ToShaderColor(e.Data.Color));
            block.SetFloat(PrimMaterials.HighlightId, e.Highlighted ? 1f : 0f);
            e.Renderer.SetPropertyBlock(block);
        }

        /// <summary>The mesh an object is drawn with: its mesh asset once loaded (SPEC 22), else its primitive shape.</summary>
        static Mesh MeshFor(PrimData d) => MeshAssets.Get(d.Mesh) ?? PrimMeshes.Get(d.Shape);

        /// <summary>Draws again the objects whose mesh is the asset <paramref name="name"/>, once it has loaded.</summary>
        public void RefreshMesh(string name)
        {
            foreach (var e in entries.Values)
                if (e.Data.Mesh == name)
                {
                    e.Filter.sharedMesh = MeshFor(e.Data);
                    ApplyMaterial(e);
                }
        }

        /// <summary>Draws again the objects whose image is the asset <paramref name="name"/>, once it has loaded.</summary>
        public void RefreshTexture(string name)
        {
            foreach (var e in entries.Values)
                if (e.Data.Texture == name) ApplyMaterial(e);
        }

        static ColliderKind KindFor(in PrimData d)
        {
            switch (d.Shape)
            {
                case PrimShape.Box:
                case PrimShape.Plane:
                    return ColliderKind.Box;
                case PrimShape.Sphere:
                    // A SphereCollider only fits an evenly scaled sphere.
                    float max = Mathf.Max(d.Scale.x, Mathf.Max(d.Scale.y, d.Scale.z));
                    float min = Mathf.Min(d.Scale.x, Mathf.Min(d.Scale.y, d.Scale.z));
                    return max - min <= 0.001f * max ? ColliderKind.Sphere : ColliderKind.ConvexMesh;
                default:
                    return ColliderKind.ConvexMesh;
            }
        }

        // Makes the collider match the shape, replacing the component only if its type changes.
        void UpdateCollider(Entry e, bool shapeChanged)
        {
            var kind = KindFor(e.Data);
            if (kind != e.Kind || e.Collider == null)
            {
                bool trigger = !e.Data.Blocks;
                if (e.Collider != null)
                {
                    byCollider.Remove(e.Collider);
                    DestroyObject(e.Collider);
                }
                switch (kind)
                {
                    case ColliderKind.Box: e.Collider = e.Go.AddComponent<BoxCollider>(); break;
                    case ColliderKind.Sphere: e.Collider = e.Go.AddComponent<SphereCollider>(); break;
                    default:
                        var mc = e.Go.AddComponent<MeshCollider>();
                        mc.convex = true;
                        e.Collider = mc;
                        break;
                }
                e.Collider.isTrigger = trigger;
                e.Kind = kind;
                byCollider[e.Collider] = e.Data.Id;
                shapeChanged = true;
            }
            if (!shapeChanged) return;
            switch (e.Collider)
            {
                case BoxCollider box:
                    box.center = Vector3.zero;
                    box.size = e.Data.Shape == PrimShape.Plane ? new Vector3(1f, PlaneColliderThickness, 1f) : Vector3.one;
                    break;
                case SphereCollider sphere:
                    sphere.center = Vector3.zero;
                    sphere.radius = 0.5f;
                    break;
                case MeshCollider mesh:
                    // A mesh is collided as its box (SPEC 22).
                    mesh.sharedMesh = PrimMeshes.GetCollision(string.IsNullOrEmpty(e.Data.Mesh) ? e.Data.Shape : PrimShape.Box);
                    break;
            }
        }

        void Snap(Entry e)
        {
            StopSmoothing(e);
            e.Tf.SetLocalPositionAndRotation(e.Data.Position, e.Data.Rotation);
            e.Tf.localScale = VisibleScale(e.Data);
        }

        void BeginSmoothing(Entry e)
        {
            e.Tf.GetLocalPositionAndRotation(out e.FromPos, out e.FromRot);
            e.FromScale = e.Tf.localScale;
            e.ToPos = e.Data.Position;
            e.ToRot = e.Data.Rotation;
            e.ToScale = VisibleScale(e.Data);
            e.Elapsed = 0;
            if (e.FromPos == e.ToPos && e.FromRot == e.ToRot && e.FromScale == e.ToScale)
            {
                StopSmoothing(e);
                return;
            }
            if (e.SmoothIndex < 0)
            {
                e.SmoothIndex = smoothing.Count;
                smoothing.Add(e);
            }
        }

        void StopSmoothing(Entry e)
        {
            int i = e.SmoothIndex;
            if (i < 0) return;
            int last = smoothing.Count - 1;
            if (i != last)
            {
                var moved = smoothing[last];
                smoothing[i] = moved;
                moved.SmoothIndex = i;
            }
            smoothing.RemoveAt(last);
            e.SmoothIndex = -1;
        }

        internal static void DestroyObject(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }
    }
}
