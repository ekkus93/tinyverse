using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Avatars
{
    /// <summary>The coloured parts of a human figure.</summary>
    public enum HumanPart
    {
        Skin,
        Hands,
        Hair,
        Eyebrows,
        Top,
        Bottom,
        Shoes,
        /// <summary>Shirt and tie under a jacket (some modern outfits): fixed colours, not tinted.</summary>
        Shirt,
    }

    /// <summary>
    /// A rigged, animated person (see THIRD_PARTY.md). <see cref="AvatarStyle.Modern"/>: a MakeHuman person made by
    /// tools/avatars, one model per body preset with the humanoid skeleton, the body, the top and the trousers with
    /// shoes, plus one hair model per style. <see cref="AvatarStyle.Classic"/>: the CC0 Quaternius figures, whose
    /// outfit model carries the skeleton and the clothes and whose head, eyes and eyebrows come from the base
    /// character, cut at the neck. Hair models are bound to the same skeleton by bone name. Feet at the origin,
    /// facing +Z. Colours come from <see cref="AvatarLook"/>; animation from <see cref="Animate"/>.
    /// </summary>
    public sealed class HumanFigure : MonoBehaviour
    {
        public static readonly Color ShoeColor = new Color(0.17f, 0.12f, 0.09f);

        private static readonly Dictionary<Mesh, Mesh> headMeshes = new Dictionary<Mesh, Mesh>();
        private static readonly Dictionary<Mesh, Mesh> armMeshes = new Dictionary<Mesh, Mesh>();

        private readonly Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
        private readonly Dictionary<HumanPart, Material> materials = new Dictionary<HumanPart, Material>();
        private readonly List<Renderer> bodyRenderers = new List<Renderer>();
        private readonly List<Renderer> hairRenderers = new List<Renderer>();
        private Material eyeMaterial;
        private Animator animator;

        /// <summary>A humanoid bone of the skeleton, or null when the rig is not humanoid or lacks it.</summary>
        public Transform GetBone(HumanBodyBones bone) =>
            animator != null && animator.isHuman ? animator.GetBoneTransform(bone) : null;
        private HumanAnimationPlayer player;
        private float headTop;
        private bool visible = true;

        public BodyPreset Preset { get; private set; }
        /// <summary>The clothes worn (the preset's default for the classic figures).</summary>
        public Outfit Outfit { get; private set; }
        public HairStyle Hair { get; private set; }
        public HumanColors Colors { get; private set; }
        public Animator Animator => animator;
        public HumanAnimationPlayer Player => player;

        /// <summary>Top of the head (or hair) above the feet in the rest pose, metres.</summary>
        public float Height { get; private set; } = 1.8f;

        /// <summary>The names of the hair models worn.</summary>
        public IReadOnlyList<string> HairModels => hairNames;
        private readonly List<string> hairNames = new List<string>();

        /// <summary>Builds a figure of <paramref name="preset"/> under <paramref name="parent"/>; null if its assets are missing.</summary>
        public static HumanFigure Create(Transform parent, BodyPreset preset, Outfit outfit = null)
        {
            if (preset == null) return null;
            bool modern = preset.Style == AvatarStyle.Modern;
            outfit = outfit ?? HumanCatalog.FindOutfit(null, preset);
            var skeleton = Resources.Load<GameObject>((modern ? HumanCatalog.ModernModelsFolder : HumanCatalog.ModelsFolder) + (modern ? outfit.BodyModel(preset) : preset.SkeletonModel));
            if (skeleton == null && modern && !outfit.IsDefault)
            {
                // An outfit whose model is missing: the preset's default clothes.
                Debug.LogWarning($"[Avatar] outfit {outfit.Id} of '{preset.Id}' is missing; wearing the default");
                outfit = HumanCatalog.FindOutfit(null, preset);
                skeleton = Resources.Load<GameObject>(HumanCatalog.ModernModelsFolder + outfit.BodyModel(preset));
            }
            var head = modern ? null : Resources.Load<GameObject>(HumanCatalog.ModelsFolder + preset.HeadModel);
            if (skeleton == null || (!modern && head == null) || !HumanAnimationPlayer.ClipsAvailable)
            {
                Debug.LogWarning($"[Avatar] assets for body preset '{preset.Id}' ({preset.Style}) are missing; drawing the placeholder");
                return null;
            }
            var go = Instantiate(skeleton, parent, false);
            go.name = "Human " + preset.Id;
            var figure = go.AddComponent<HumanFigure>();
            if (modern) figure.BuildModern(preset, outfit);
            else figure.Build(preset, head, outfit);
            figure.SetUpAnimator();
            return figure;
        }

        /// <summary>
        /// A generated MakeHuman person (tools/avatars): the model carries the skeleton and three skinned meshes,
        /// Body (skin and eyes), Top and Bottom (trousers and shoes), each with its own material. The hair model
        /// (hair, eyebrows, eyelashes) is added by <see cref="SetHair"/>.
        /// </summary>
        private void BuildModern(BodyPreset preset, Outfit outfit)
        {
            Preset = preset;
            Outfit = outfit;
            foreach (var t in GetComponentsInChildren<Transform>(true))
                if (!bones.ContainsKey(t.name)) bones[t.name] = t;
            var skin = Instance(preset.SkinMaterial, HumanCatalog.ModernMaterialsFolder);
            var top = Instance(outfit.TopMaterial(preset), HumanCatalog.ModernMaterialsFolder);
            var bottom = Instance(outfit.BottomMaterial(preset), HumanCatalog.ModernMaterialsFolder);
            materials[HumanPart.Skin] = skin;
            materials[HumanPart.Hands] = skin;
            materials[HumanPart.Top] = top;
            materials[HumanPart.Bottom] = bottom;
            materials[HumanPart.Shoes] = bottom;
            // The shirt and tie of a jacket outfit keep their own colours: this material is never tinted.
            string shirtName = outfit.ShirtMaterial(preset);
            var shirt = shirtName != null ? Instance(shirtName, HumanCatalog.ModernMaterialsFolder) : null;
            if (shirt != null) materials[HumanPart.Shirt] = shirt;
            headTop = 0f;
            foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.name == "Body") Assign(smr, skin);
                else if (smr.name == "Top") Assign(smr, top);
                else if (smr.name == "Bottom") Assign(smr, bottom);
                else if (smr.name == "Shirt" && shirt != null) Assign(smr, shirt);
                else continue;
                Configure(smr);
                bodyRenderers.Add(smr);
                if (smr.sharedMesh != null) headTop = Mathf.Max(headTop, RestTop(transform, smr.transform, smr.sharedMesh));
            }
            Height = headTop;
        }

        private void SetUpAnimator()
        {
            animator = GetComponent<Animator>();
            if (animator == null) animator = gameObject.AddComponent<Animator>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.runtimeAnimatorController = null;
            player = new HumanAnimationPlayer(animator, name);
            var head = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            restHeadBone = head != null ? transform.localPosition.y + transform.InverseTransformPoint(head.position).y : Height;
        }

        private float restHeadBone;

        /// <summary>
        /// Top of the head (or hair) as posed now, metres above the avatar's position (the figure's parent): the head
        /// bone's height plus how far the top was above it in the rest pose.
        /// </summary>
        public float CurrentHeadTop
        {
            get
            {
                var head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
                if (head == null) return Height;
                return transform.localPosition.y + transform.InverseTransformPoint(head.position).y + Height - restHeadBone;
            }
        }

        private void Build(BodyPreset preset, GameObject headModel, Outfit outfit)
        {
            Preset = preset;
            Outfit = outfit;
            foreach (var t in GetComponentsInChildren<Transform>(true))
                if (!bones.ContainsKey(t.name)) bones[t.name] = t;

            materials[HumanPart.Skin] = Instance(preset.SkinMaterial);
            materials[HumanPart.Hands] = Instance(HumanCatalog.SkinPlainMaterial);
            materials[HumanPart.Hair] = Instance(HairMaterialFor(preset));
            materials[HumanPart.Eyebrows] = Instance(HairMaterialFor(preset));
            materials[HumanPart.Top] = Instance(HumanCatalog.ClothMaterial);
            materials[HumanPart.Bottom] = Instance(HumanCatalog.ClothMaterial);
            materials[HumanPart.Shoes] = Instance(HumanCatalog.ClothMaterial);
            SetColor(materials[HumanPart.Shoes], ShoeColor);
            eyeMaterial = Resources.Load<Material>(HumanCatalog.MaterialsFolder + HumanCatalog.EyeMaterial);

            // The outfit: its renderers already sit on this skeleton.
            foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                string n = smr.name;
                if (n.Contains("_Arms"))
                {
                    smr.sharedMesh = SplitHands(smr.sharedMesh, smr.bones);
                    smr.sharedMaterials = new[] { materials[HumanPart.Top], materials[HumanPart.Hands] };
                }
                else if (n.Contains("_Body")) Assign(smr, materials[HumanPart.Top]);
                else if (n.Contains("_Legs")) Assign(smr, materials[HumanPart.Bottom]);
                else if (n.Contains("_Feet")) Assign(smr, materials[HumanPart.Shoes]);
                Configure(smr);
                bodyRenderers.Add(smr);
            }

            // The head from the base character, bound to this skeleton.
            headTop = 1.75f;
            foreach (var source in headModel.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                SkinnedMeshRenderer smr;
                if (source.name == "Eyes") smr = Attach(source, source.sharedMesh, eyeMaterial);
                else if (source.name == "Eyebrows") smr = Attach(source, source.sharedMesh, materials[HumanPart.Eyebrows]);
                else
                {
                    var mesh = CutHead(source.sharedMesh, source.bones);
                    smr = Attach(source, mesh, materials[HumanPart.Skin]);
                    headTop = Mathf.Max(headTop, TopOf(mesh));
                }
                if (smr != null) bodyRenderers.Add(smr);
            }
            Height = headTop;
        }

        private static string HairMaterialFor(BodyPreset preset) => preset.Gender == HumanCatalog.Feminine ? "AvatarHair2" : "AvatarHair1";

        /// <summary>Applies colours and hair style. A change of body preset needs a new figure.</summary>
        public void ApplyLook(AvatarLook look)
        {
            Colors = HumanCatalog.ColorsFor(look);
            SetColor(materials[HumanPart.Skin], Colors.Skin);
            if (Preset.Style == AvatarStyle.Classic)
            {
                // The face texture is normalised to about 0.92 of the tint; match the untextured hands to it.
                SetColor(materials[HumanPart.Hands], Colors.Skin * 0.92f);
                SetColor(materials[HumanPart.Hair], Colors.Hair);
                SetColor(materials[HumanPart.Eyebrows], Colors.Hair * 0.85f);
            }
            SetColor(materials[HumanPart.Top], Colors.Top);
            SetColor(materials[HumanPart.Bottom], Colors.Bottom);

            var style = HumanCatalog.FindHairStyle(look.HairStyle, Preset);
            if (style != Hair) SetHair(style);
            else if (Preset.Style == AvatarStyle.Modern) SetColor(materials[HumanPart.Hair], Colors.Hair);
        }

        private void SetHair(HairStyle style)
        {
            Hair = style;
            foreach (var r in hairRenderers)
                if (r != null) Destroy(r.gameObject);
            hairRenderers.Clear();
            hairNames.Clear();
            foreach (var p in hairProxies.Values) if (p.mesh != null) Destroy(p.mesh);
            hairProxies.Clear();
            hairFlattened = false;
            bool modern = Preset.Style == AvatarStyle.Modern;
            if (modern)
            {
                // Each modern hair style has its own atlas, so its own material (hair, eyebrows and eyelashes).
                var old = materials.TryGetValue(HumanPart.Hair, out var m) ? m : null;
                var hairMat = Instance(HumanCatalog.ModernHairModel(Preset, style), HumanCatalog.ModernMaterialsFolder);
                materials[HumanPart.Hair] = hairMat;
                materials[HumanPart.Eyebrows] = hairMat;
                SetColor(hairMat, Colors.Hair);
                DestroyMaterial(old);
            }
            float top = headTop;
            foreach (var model in style.ModelsFor(Preset))
            {
                var prefab = Resources.Load<GameObject>((modern ? HumanCatalog.ModernModelsFolder : HumanCatalog.ModelsFolder) + model);
                if (prefab == null)
                {
                    Debug.LogWarning($"[Avatar] hair model {model} missing");
                    continue;
                }
                foreach (var source in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var smr = Attach(source, source.sharedMesh, materials[HumanPart.Hair]);
                    if (smr == null) continue;
                    smr.enabled = visible;
                    hairRenderers.Add(smr);
                    top = Mathf.Max(top, modern ? RestTop(source.transform.root, source.transform, source.sharedMesh) : source.sharedMesh.bounds.max.y);
                }
                hairNames.Add(model);
            }
            Height = top;
        }

        public void SetVisible(bool show)
        {
            visible = show;
            foreach (var r in bodyRenderers) if (r != null) r.enabled = show;
            ApplyHairVisibility();
        }

        /// <summary>
        /// Poses the figure for <paramref name="pose"/>: in open water (see <see cref="AvatarWater"/>) and not flying
        /// it swims, and the figure is lowered so the swimming clips sit at the depth they were authored at (the
        /// flying clips share their assets, lifted clear of the position).
        /// </summary>
        public void Animate(in AvatarPose pose, float dt)
        {
            if (player == null) return;
            bool seated = pose.IsSeated;
            bool water = !seated && pose.Animation != AvatarAnimations.Fly && AvatarWater.IsOpenWater(pose.Position);
            player.Update(HumanAnimationLogic.Choose(pose.Animation, pose.Velocity, water, seated, animator.humanScale), dt);
            var offset = new Vector3(0f, player.SwimDrop * animator.humanScale, 0f);
            // Seated, the hips go onto the seat point whatever the body's proportions: the pose is measured as
            // drawn (in the figure's own space, so its offset does not count) and moved to put the hip joints
            // SeatClearance above the seat and SeatBack behind its middle. Blending in or out, by the clip's share.
            float sit = player.SitShare;
            if (sit > 1e-4f && TryHipJoints(out var hips))
            {
                offset.y += sit * (SeatClearance - hips.y);
                offset.z += sit * (-SeatBack - hips.z);
                offset.x += sit * -hips.x;
            }
            transform.localPosition = offset;
            if (sit > 1e-4f) SitAdjust(sit);
            FitHairToSeatBack(sit);
            float idle = player.Weights[(int)HumanClip.Idle];
            if (idle > 1e-4f) ArmsIn(idle * (IdleArmInOverride ?? IdleArmInFor(Preset)));
        }

        /// <summary>
        /// How far the arms are turned in toward the sides in the standing idle, degrees, per body: the idle clip is
        /// shared, and bodies differ in how wide their hips and thighs are, so each hangs its hands about a
        /// centimetre or two clear of its own (measured with AvatarGallery.MeasureIdleArms; IdlePoseTests checks it).
        /// </summary>
        public static float IdleArmInFor(BodyPreset preset)
        {
            if (preset == null) return 0f;
            bool classic = preset.Style == AvatarStyle.Classic;
            switch (preset.Id)
            {
                case HumanCatalog.Masculine: return classic ? IdleArmIn.ClassicMasculine : IdleArmIn.Masculine;
                case HumanCatalog.Feminine: return classic ? IdleArmIn.ClassicFeminine : IdleArmIn.Feminine;
                case HumanCatalog.MasculineHeavy: return IdleArmIn.MasculineHeavy;
                case HumanCatalog.FeminineSlim: return IdleArmIn.FeminineSlim;
                default: return 0f;
            }
        }

        private static class IdleArmIn
        {
            public const float Masculine = 4.4f, Feminine = 2.0f, MasculineHeavy = 3.4f, FeminineSlim = 3.0f, ClassicMasculine = 6.3f, ClassicFeminine = -7.2f;
        }

        /// <summary>For measuring: replaces <see cref="IdleArmInFor"/> for every figure while set.</summary>
        public static float? IdleArmInOverride;

        /// <summary>
        /// For review images: false raises the feet on a low seat straight up (the knees come up), as before the
        /// feet learned to slide forward.
        /// </summary>
        public static bool LowSeatSlideEnabled = true;

        /// <summary>Turns both upper arms <paramref name="degrees"/> toward the body's middle (negative: away), from the shoulder.</summary>
        private void ArmsIn(float degrees)
        {
            if (Mathf.Abs(degrees) < 1e-3f || animator == null || !animator.isHuman) return;
            TurnArm(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftHand, transform.right, degrees);
            TurnArm(HumanBodyBones.RightUpperArm, HumanBodyBones.RightHand, -transform.right, degrees);
        }

        private void TurnArm(HumanBodyBones upperBone, HumanBodyBones handBone, Vector3 inward, float degrees)
        {
            var upper = animator.GetBoneTransform(upperBone);
            var hand = animator.GetBoneTransform(handBone);
            if (upper == null || hand == null) return;
            var dir = hand.position - upper.position;
            var turned = Vector3.RotateTowards(dir, inward, degrees * Mathf.Deg2Rad, 0f);
            upper.rotation = Quaternion.FromToRotation(dir, turned) * upper.rotation;
        }

        /// <summary>The most a seated figure lowers a foot to reach the floor, metres; beyond it the feet hang.</summary>
        public const float FootReach = 0.12f;

        /// <summary>A floor this far below the soles (and more) is out of reach: the feet hang as the clip has them.</summary>
        public const float FootReachLimit = 0.2f;

        private static readonly RaycastHit[] floorHits = new RaycastHit[8];

        /// <summary>
        /// Seated, puts each foot on the floor in front of the seat when the floor is within reach: a foot that hangs a
        /// little above it (a seat a bit high for the body) points its toes down to it and, beyond
        /// <see cref="ToeReach"/>, a two-bone solve on the leg lowers it (the thigh slopes down a little); one that
        /// would go through it (a low seat) is raised by the same solve (the knee comes up). A floor far below
        /// (a bar stool, a wall) is left alone and the feet hang. The floor is found by a ray down from the knee;
        /// a surface near the seat's own height (the seat itself, under the feet) leaves the legs as they are.
        /// </summary>
        private void FitLegsToFloor(float sit)
        {
            if (transform.parent == null) return;
            float seatTop = transform.parent.position.y;
            FitLeg(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, animator.leftFeetBottomHeight, seatTop, sit);
            FitLeg(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes, animator.rightFeetBottomHeight, seatTop, sit);
        }

        /// <summary>
        /// A foot that hangs a little above the floor first points its toes down to it, up to this far (metres), so
        /// the thigh does not have to tilt off the seat; the rest is reached with the leg.
        /// </summary>
        public const float ToeReach = 0.05f;

        private void FitLeg(HumanBodyBones hipBone, HumanBodyBones kneeBone, HumanBodyBones footBone, HumanBodyBones toesBone, float soleDrop, float seatTop, float sit)
        {
            var hip = animator.GetBoneTransform(hipBone);
            var knee = animator.GetBoneTransform(kneeBone);
            var foot = animator.GetBoneTransform(footBone);
            if (hip == null || knee == null || foot == null) return;
            var toes = animator.GetBoneTransform(toesBone);
            var ankle = foot.position;
            float sole = ankle.y - soleDrop;
            if (!FloorUnder(new Vector3(ankle.x, Mathf.Max(knee.position.y, seatTop + 0.05f), ankle.z), seatTop, sole - FootReachLimit, out float floor)) return;
            float move = LegShift(sole - floor) * sit;
            float point = toes != null && move > 0f ? Mathf.Min(move, ToeReach) : 0f;
            float leg = move - point;
            var target = ankle + Vector3.down * leg;
            // A low seat: the foot would go through the floor. Raised straight up the knee would come up towards the
            // chest; instead the foot slides forward along the floor and the knee opens, as on a low stool.
            if (leg < 0f && LowSeatSlideEnabled)
            {
                float slide = sit * LowSeatSlide(hip.position, knee.position, ankle, -leg / Mathf.Max(sit, 1e-4f));
                // Something solid in front (a table, its legs, a wall): stop short of it. With no room to slide the
                // foot is only raised and the knee comes up, as before the feet learned to slide.
                if (slide > 1e-4f) slide = ClearSlide(ankle + Vector3.down * leg, slide);
                target += Forward() * slide;
            }
            if ((target - ankle).sqrMagnitude > 1e-8f) TwoBoneReach(hip, knee, foot, target);
            if (point > 1e-4f) PointToes(foot, toes, point);
        }

        /// <summary>Radius of the sphere swept ahead of the shoe to find what is in the way of a sliding foot, metres.</summary>
        public const float SlideProbeRadius = 0.05f;

        /// <summary>How far the toe tip is ahead of the ankle, metres: the sweep starts there.</summary>
        public const float ToeAhead = 0.16f;

        /// <summary>Space kept between the toe and the thing in front, metres.</summary>
        public const float SlideMargin = 0.03f;

        private static readonly RaycastHit[] slideHits = new RaycastHit[8];

        /// <summary>
        /// How far (at most <paramref name="slide"/>) a foot whose ankle will be at <paramref name="ankle"/> can slide
        /// forward before its toes meet something solid: a sphere swept forward from the toe tip. Surfaces facing up
        /// (the floor, a step) and the avatar's own colliders do not count. Something already touching the toes
        /// allows no slide at all.
        /// </summary>
        public float ClearSlide(Vector3 ankle, float slide)
        {
            var forward = Forward();
            var origin = ankle + forward * ToeAhead;
            float reach = slide + SlideMargin;
            int n = Physics.SphereCastNonAlloc(origin, SlideProbeRadius, forward, slideHits, reach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float nearest = reach;
            for (int i = 0; i < n; i++)
            {
                var h = slideHits[i];
                var c = h.collider;
                if (c == null || c is CharacterController || transform.IsChildOf(c.transform)) continue;
                // A sphere that starts inside a collider reports distance 0 and a zero normal: it is touching.
                if (h.distance > 0f && h.normal.y > 0.7f) continue;
                nearest = Mathf.Min(nearest, h.distance);
            }
            return Mathf.Clamp(nearest - SlideMargin, 0f, slide);
        }

        // ---------------------------------------------------------------- hair against a seat back

        /// <summary>For review images: false draws the hair as skinned even against a seat back.</summary>
        public static bool HairSeatFitEnabled = true;

        /// <summary>Space kept between the hair and a surface behind it, metres.</summary>
        public const float HairBackMargin = 0.012f;

        /// <summary>How far behind its bones the seat back is looked for, metres.</summary>
        public const float HairBackReach = 0.5f;

        private static readonly RaycastHit[] backHits = new RaycastHit[8];
        private static readonly HumanBodyBones[] backProbes = { HumanBodyBones.Head, HumanBodyBones.UpperChest, HumanBodyBones.Chest, HumanBodyBones.Spine };
        private readonly Plane[] backPlanes = new Plane[4];
        private readonly float[] backHeights = new float[4];
        private readonly bool[] backFound = new bool[4];
        private readonly Dictionary<Renderer, (GameObject go, MeshFilter filter, MeshRenderer renderer, Mesh mesh)> hairProxies =
            new Dictionary<Renderer, (GameObject, MeshFilter, MeshRenderer, Mesh)>();
        private bool hairFlattened;

        /// <summary>True while the hair is drawn pressed against the seat back (see <see cref="FitHairToSeatBack"/>).</summary>
        public bool HairAgainstSeatBack => hairFlattened;

        /// <summary>
        /// Seated, long hair hangs down the back and would sink into the back of the chair. When something solid
        /// stands behind the head, neck or back, the hair is drawn from a snapshot of the skinned mesh with every
        /// vertex that is behind (or nearer than <see cref="HairBackMargin"/> to) that surface pushed out to it:
        /// the hair lies flat against the chair as real hair does. The surface is found with rays backwards from the
        /// head and the upper back, one per height band. With nothing behind (the usual case) it costs three or four
        /// rays a frame while seated, and nothing otherwise.
        /// </summary>
        private void FitHairToSeatBack(float sit)
        {
            if (!HairSeatFitEnabled || sit < 0.9f || hairRenderers.Count == 0 || animator == null || !animator.isHuman || !FindSeatBack())
            {
                if (hairFlattened) RestoreHair();
                return;
            }
            foreach (var r in hairRenderers)
            {
                if (!(r is SkinnedMeshRenderer smr) || smr.sharedMesh == null) continue;
                if (!hairProxies.TryGetValue(r, out var proxy) || proxy.go == null)
                {
                    var go = new GameObject("HairAgainstSeat");
                    go.transform.SetParent(r.transform, false);
                    var mesh = new Mesh { name = "Hair (flat)" };
                    mesh.MarkDynamic();
                    var mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.shadowCastingMode = ShadowCastingMode.On;
                    mr.receiveShadows = true;
                    proxy = (go, mf, mr, mesh);
                    hairProxies[r] = proxy;
                }
                smr.BakeMesh(proxy.mesh, true);
                var verts = proxy.mesh.vertices;
                // Baked vertices are in the renderer's space (position and rotation, no scale); the proxy sits under it.
                var toWorld = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                var toLocal = toWorld.inverse;
                for (int i = 0; i < verts.Length; i++)
                {
                    var w = toWorld.MultiplyPoint3x4(verts[i]);
                    int band = BackBand(w.y);
                    if (band < 0) continue;
                    var plane = backPlanes[band];
                    float s = plane.GetDistanceToPoint(w);
                    if (s < HairBackMargin) verts[i] = toLocal.MultiplyPoint3x4(w + plane.normal * (HairBackMargin - s));
                }
                proxy.mesh.vertices = verts;
                proxy.mesh.RecalculateBounds();
                proxy.renderer.sharedMaterials = smr.sharedMaterials;
            }
            hairFlattened = true;
            ApplyHairVisibility();
        }

        /// <summary>Rays backwards from the head and upper body; false when nothing solid stands behind them.</summary>
        private bool FindSeatBack()
        {
            var back = -Forward();
            bool any = false;
            for (int i = 0; i < backProbes.Length; i++)
            {
                backFound[i] = false;
                var bone = animator.GetBoneTransform(backProbes[i]);
                if (bone == null) continue;
                backHeights[i] = bone.position.y;
                int n = Physics.RaycastNonAlloc(bone.position, back, backHits, HairBackReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                float best = float.PositiveInfinity;
                for (int k = 0; k < n; k++)
                {
                    var h = backHits[k];
                    var c = h.collider;
                    if (c == null || c is CharacterController || transform.IsChildOf(c.transform)) continue;
                    // A surface that faces the figure and stands up (a chair back, a wall), not a floor or a ceiling.
                    if (h.distance <= 0f || Vector3.Dot(h.normal, -back) < 0.3f || Mathf.Abs(h.normal.y) > 0.6f) continue;
                    if (h.distance < best) { best = h.distance; backPlanes[i] = new Plane(h.normal, h.point); backFound[i] = true; }
                }
                any |= backFound[i];
            }
            return any;
        }

        /// <summary>The probe whose surface applies at height <paramref name="y"/>: the nearest in height that found one; -1 if none.</summary>
        private int BackBand(float y)
        {
            int best = -1;
            float bestGap = float.PositiveInfinity;
            for (int i = 0; i < backProbes.Length; i++)
            {
                if (!backFound[i]) continue;
                float gap = Mathf.Abs(y - backHeights[i]);
                if (gap < bestGap) { bestGap = gap; best = i; }
            }
            return best;
        }

        private void RestoreHair()
        {
            hairFlattened = false;
            ApplyHairVisibility();
        }

        /// <summary>Shows the hair as the skinned meshes, or as their flattened snapshots while against a seat back.</summary>
        private void ApplyHairVisibility()
        {
            foreach (var r in hairRenderers)
            {
                if (r == null) continue;
                bool flat = hairFlattened && hairProxies.TryGetValue(r, out var p) && p.go != null;
                r.enabled = visible && !flat;
                if (hairProxies.TryGetValue(r, out var proxy) && proxy.go != null) proxy.renderer.enabled = visible && flat;
            }
        }

        /// <summary>The way the seated figure faces, level.</summary>
        private Vector3 Forward()
        {
            var f = transform.forward;
            f.y = 0f;
            return f.sqrMagnitude > 1e-8f ? f.normalized : Vector3.forward;
        }

        /// <summary>
        /// On a low seat the knee rises by the whole of the first <see cref="LowSeatKneeRise"/> metres the foot must
        /// come up (seats from about 0.4 m look as the clip has them), and by only this share of the rest: the
        /// rest is taken by sliding the foot forward.
        /// </summary>
        public const float LowSeatKneeShare = 0.3f;

        /// <summary>How far a foot may be raised (metres) before it starts sliding forward instead.</summary>
        public const float LowSeatKneeRise = 0.03f;

        /// <summary>The most a foot slides forward on a very low seat, metres.</summary>
        public const float LowSeatMaxSlide = 0.32f;

        /// <summary>How far the knee comes up for a foot raised <paramref name="raise"/> metres from the clip's pose.</summary>
        public static float LowSeatKneeLift(float raise) =>
            raise <= LowSeatKneeRise ? Mathf.Max(0f, raise) : LowSeatKneeRise + LowSeatKneeShare * (raise - LowSeatKneeRise);

        /// <summary>
        /// How far forward to move an ankle that must come up <paramref name="raise"/> metres (to stand on the floor
        /// under a low seat), so the knee comes up only by <see cref="LowSeatKneeLift"/>: with the thigh and the shin
        /// kept their length, the shin slopes forward instead. Zero while the knee takes it all.
        /// </summary>
        public static float LowSeatSlide(Vector3 hip, Vector3 knee, Vector3 ankle, float raise)
        {
            float lift = LowSeatKneeLift(raise);
            if (raise - lift < 1e-4f) return 0f;
            float a = Vector3.Distance(hip, knee), b = Vector3.Distance(knee, ankle);
            // Vertical drop from the knee to the ankle: now, and with the ankle raised and the knee lifted.
            float drop = knee.y - ankle.y;
            float dropAfter = drop - (raise - lift);
            if (drop > b) drop = b;
            if (dropAfter < 0f) dropAfter = 0f;
            // The shin's level reach grows as its drop shrinks; the thigh's shrinks a little as the knee lifts.
            float thighNow = Mathf.Sqrt(Mathf.Max(0f, a * a - Sq(knee.y - hip.y)));
            float thighAfter = Mathf.Sqrt(Mathf.Max(0f, a * a - Sq(knee.y + lift - hip.y)));
            float slide = Mathf.Sqrt(Mathf.Max(0f, b * b - dropAfter * dropAfter)) - Mathf.Sqrt(Mathf.Max(0f, b * b - drop * drop))
                          + (thighAfter - thighNow);
            return Mathf.Clamp(slide, 0f, LowSeatMaxSlide);
        }

        private static float Sq(float x) => x * x;

        /// <summary>How far the tip of the shoe is from the ankle, as a multiple of the toe joint's distance.</summary>
        private const float ToeTip = 1.4f;

        /// <summary>Turns <paramref name="foot"/> about the ankle so the tip of its toes goes <paramref name="drop"/> metres lower.</summary>
        private static void PointToes(Transform foot, Transform toes, float drop)
        {
            var v = (toes.position - foot.position) * ToeTip;
            float length = v.magnitude;
            var flat = new Vector3(v.x, 0f, v.z);
            if (length < 1e-4f || flat.sqrMagnitude < 1e-8f) return;
            float y = Mathf.Max(v.y - drop, -length * 0.95f);
            var turned = flat.normalized * Mathf.Sqrt(length * length - y * y) + Vector3.up * y;
            foot.rotation = Quaternion.FromToRotation(v, turned) * foot.rotation;
        }

        /// <summary>
        /// How far to lower a seated foot (negative: raise it) whose sole is <paramref name="gap"/> metres above the
        /// floor (negative: below it): all the way within <see cref="FootReach"/>, fading to nothing at
        /// <see cref="FootReachLimit"/>.
        /// </summary>
        public static float LegShift(float gap)
        {
            if (gap <= FootReach) return gap;
            if (gap >= FootReachLimit) return 0f;
            return FootReach * (FootReachLimit - gap) / (FootReachLimit - FootReach);
        }

        /// <summary>
        /// The first solid surface straight below <paramref name="from"/>, down to <paramref name="lowest"/>: false
        /// when there is none, or when it is within 5 cm of the seat's top (the seat itself).
        /// </summary>
        private bool FloorUnder(Vector3 from, float seatTop, float lowest, out float floor)
        {
            floor = 0f;
            float length = from.y - lowest;
            if (length <= 0f) return false;
            int n = Physics.RaycastNonAlloc(from, Vector3.down, floorHits, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                var c = floorHits[i].collider;
                if (c == null || c is CharacterController || floorHits[i].distance <= 0f) continue;
                if (transform.IsChildOf(c.transform)) continue; // the avatar's own collider
                if (floorHits[i].distance < best) { best = floorHits[i].distance; floor = floorHits[i].point.y; }
            }
            return !float.IsPositiveInfinity(best) && floor < seatTop - 0.05f;
        }

        /// <summary>The share of the swimming clips in the pose, 0..1.</summary>
        public float SwimShare => player != null ? player.SwimShare : 0f;

        /// <summary>The share of the sitting clip in the pose, 0..1.</summary>
        public float SitShare => player != null ? player.SitShare : 0f;

        /// <summary>
        /// How far the hip joints are above the seat point when sitting, metres: the flesh under them (buttocks and
        /// thighs), so that rests on the seat. Measured per body (see <see cref="SeatFitFor"/>).
        /// </summary>
        public float SeatClearance => SeatFitFor(Preset).clearance;

        /// <summary>How far behind the middle of the seat the hip joints are when sitting, metres.</summary>
        public const float SeatBack = 0.08f;

        /// <summary>
        /// How a body sits: <c>clearance</c>, the flesh under its hip joints (metres), and <c>handDrop</c>, how far
        /// its wrists are lowered from where the sitting clip puts them so the palms rest on its thighs (the clip is
        /// fitted to the modern masculine body; slimmer thighs leave the hands in the air). Measured on each body with
        /// SeatedMeasure (AvatarGallery.RenderSit logs it; SitPoseTests checks it).
        /// </summary>
        public static (float clearance, float handDrop) SeatFitFor(BodyPreset preset)
        {
            if (preset == null) return (0.09f, 0f);
            bool classic = preset.Style == AvatarStyle.Classic;
            switch (preset.Id)
            {
                case HumanCatalog.Masculine: return classic ? (0.094f, 0.036f) : (0.096f, 0.006f);
                case HumanCatalog.Feminine: return classic ? (0.077f, 0.044f) : (0.078f, 0.033f);
                case HumanCatalog.MasculineHeavy: return (0.095f, 0.010f);
                case HumanCatalog.FeminineSlim: return (0.076f, 0.040f);
                default: return (0.09f, 0f);
            }
        }

        /// <summary>
        /// Fits the seated pose to this body and this seat, after the clip has posed the skeleton: the feet onto the
        /// floor when it is within reach (<see cref="FitLegsToFloor"/>), then each wrist lowered by the body's
        /// <c>handDrop</c> and moved with its thigh, so the hands stay resting on the thighs, with a two-bone solve on
        /// the arm (shoulder and elbow turn, the hand keeps its orientation). <paramref name="sit"/>: the clip's share.
        /// </summary>
        private void SitAdjust(float sit)
        {
            if (animator == null || !animator.isHuman) return;
            var lThigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            var rThigh = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            var lHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            var rHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            if (lThigh == null || rThigh == null || lHand == null || rHand == null) return;
            // Where each hand is relative to its thigh, so it can go where the thigh goes.
            Vector3 lAnchor = lThigh.InverseTransformPoint(lHand.position), rAnchor = rThigh.InverseTransformPoint(rHand.position);
            Quaternion lTurn = Quaternion.Inverse(lThigh.rotation) * lHand.rotation, rTurn = Quaternion.Inverse(rThigh.rotation) * rHand.rotation;
            FitLegsToFloor(sit);
            var drop = Vector3.down * (sit * SeatFitFor(Preset).handDrop);
            ReachTo(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, lHand, lThigh.TransformPoint(lAnchor) + drop, lThigh.rotation * lTurn);
            ReachTo(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, rHand, rThigh.TransformPoint(rAnchor) + drop, rThigh.rotation * rTurn);
        }

        private void ReachTo(HumanBodyBones upperBone, HumanBodyBones lowerBone, Transform hand, Vector3 target, Quaternion rotation)
        {
            var upper = animator.GetBoneTransform(upperBone);
            var lower = animator.GetBoneTransform(lowerBone);
            if (upper == null || lower == null) return;
            if ((target - hand.position).sqrMagnitude > 1e-10f) TwoBoneReach(upper, lower, hand, target);
            hand.rotation = rotation;
        }

        /// <summary>
        /// Turns <paramref name="upper"/> and <paramref name="lower"/> so <paramref name="end"/> reaches
        /// <paramref name="target"/> (as near as the limb's length allows), keeping the limb's bend plane and the end's
        /// world rotation.
        /// </summary>
        internal static void TwoBoneReach(Transform upper, Transform lower, Transform end, Vector3 target)
        {
            var endRotation = end.rotation;
            Vector3 s = upper.position, e = lower.position, w = end.position;
            float a = Vector3.Distance(s, e), b = Vector3.Distance(e, w);
            var axis = Vector3.Cross(e - s, w - e);
            if (a < 1e-4f || b < 1e-4f || axis.sqrMagnitude < 1e-10f) return;
            axis.Normalize();
            float c = Mathf.Clamp(Vector3.Distance(s, target), Mathf.Abs(a - b) + 1e-4f, a + b - 1e-4f);
            float want = Mathf.Acos(Mathf.Clamp((a * a + b * b - c * c) / (2f * a * b), -1f, 1f)) * Mathf.Rad2Deg;
            float now = Vector3.Angle(s - e, w - e);
            // Open or close the elbow about the bend axis; try one way and turn back if that went the wrong way.
            var before = lower.rotation;
            lower.rotation = Quaternion.AngleAxis(now - want, axis) * before;
            if (Mathf.Abs(Vector3.Angle(s - lower.position, end.position - lower.position) - want) > 0.5f)
                lower.rotation = Quaternion.AngleAxis(want - now, axis) * before;
            // Then swing the whole arm from the shoulder so the end points at the target.
            upper.rotation = Quaternion.FromToRotation(end.position - s, target - s) * upper.rotation;
            end.rotation = endRotation;
        }

        /// <summary>Middle of the two hip joints as posed now, in the figure's own space (without its offset).</summary>
        private bool TryHipJoints(out Vector3 hips)
        {
            hips = default;
            if (animator == null || !animator.isHuman) return false;
            var l = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            var r = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            if (l == null || r == null) return false;
            hips = transform.InverseTransformPoint(0.5f * (l.position + r.position));
            return true;
        }

        /// <summary>Middle of the two hip joints as drawn now, metres above (and ahead of) the avatar's position.</summary>
        public Vector3 CurrentHipJoints => TryHipJoints(out var h) ? transform.localPosition + transform.localRotation * h : transform.localPosition;

        /// <summary>The colour a part is drawn with (for tests and tools).</summary>
        public Color ColorOf(HumanPart part) =>
            materials.TryGetValue(part, out var m) && m != null && m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.clear;

        /// <summary>Every renderer of the figure, body and hair.</summary>
        public IEnumerable<Renderer> Renderers
        {
            get
            {
                foreach (var r in bodyRenderers) if (r != null) yield return r;
                foreach (var r in hairRenderers) if (r != null) yield return r;
            }
        }

        /// <summary>
        /// The lowest point of the drawn figure (every skinned vertex of the body and hair, as posed now), metres
        /// above the avatar's position (the origin of the figure's parent). For tests and tools: it bakes the skinned
        /// meshes into <paramref name="scratch"/>, so outside the editor it needs readable meshes.
        /// </summary>
        public float LowestPoint(Mesh scratch)
        {
            float lowest = float.MaxValue;
            var origin = transform.parent != null ? transform.parent.position.y : 0f;
            foreach (var r in Renderers)
            {
                if (!(r is SkinnedMeshRenderer smr) || smr.sharedMesh == null) continue;
                smr.BakeMesh(scratch, true);
                var m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                foreach (var v in scratch.vertices) lowest = Mathf.Min(lowest, m.MultiplyPoint3x4(v).y);
            }
            return lowest == float.MaxValue ? 0f : lowest - origin;
        }

        private void OnDestroy()
        {
            player?.Dispose();
            foreach (var m in new HashSet<Material>(materials.Values)) DestroyMaterial(m);
            materials.Clear();
        }

        private static void DestroyMaterial(Material m)
        {
            if (m == null) return;
            if (Application.isPlaying) Destroy(m);
            else DestroyImmediate(m);
        }

        // ---------------------------------------------------------------- assembly

        /// <summary>A skinned renderer under this figure drawing <paramref name="mesh"/> with the source's bones mapped by name.</summary>
        private SkinnedMeshRenderer Attach(SkinnedMeshRenderer source, Mesh mesh, Material material)
        {
            var srcBones = source.bones;
            var mapped = new Transform[srcBones.Length];
            for (int i = 0; i < srcBones.Length; i++)
            {
                if (srcBones[i] == null || !bones.TryGetValue(srcBones[i].name, out mapped[i]))
                {
                    Debug.LogWarning($"[Avatar] {source.name}: bone {(srcBones[i] != null ? srcBones[i].name : "null")} not in the skeleton");
                    return null;
                }
            }
            var go = new GameObject(source.name);
            go.transform.SetParent(transform, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = mapped;
            smr.rootBone = source.rootBone != null && bones.TryGetValue(source.rootBone.name, out var root) ? root : transform;
            Assign(smr, material);
            Configure(smr);
            return smr;
        }

        private static void Assign(SkinnedMeshRenderer smr, Material m)
        {
            var mats = new Material[Mathf.Max(1, smr.sharedMesh != null ? smr.sharedMesh.subMeshCount : 1)];
            for (int i = 0; i < mats.Length; i++) mats[i] = m;
            smr.sharedMaterials = mats;
        }

        private void Configure(SkinnedMeshRenderer smr)
        {
            smr.shadowCastingMode = ShadowCastingMode.On;
            smr.receiveShadows = true;
            smr.updateWhenOffscreen = false;
            smr.skinnedMotionVectors = false;
            smr.quality = SkinQuality.Bone4;
            // Generous bounds around the root (at the feet): flying stretches the body out horizontally.
            if (smr.rootBone != null)
            {
                var centre = smr.rootBone.InverseTransformPoint(transform.TransformPoint(new Vector3(0f, 1f, 0f)));
                smr.localBounds = new Bounds(centre, Vector3.one * 2.6f);
            }
        }

        private static Material Instance(string name, string folder = HumanCatalog.MaterialsFolder)
        {
            var source = Resources.Load<Material>(folder + name);
            if (source == null)
            {
                Debug.LogWarning($"[Avatar] material {name} missing; using a runtime URP Lit");
                var shader = Shader.Find("Universal Render Pipeline/Lit");
                return new Material(shader != null ? shader : Shader.Find("Standard")) { name = name + " (fallback)" };
            }
            return new Material(source) { name = name + " (instance)" };
        }

        private static void SetColor(Material m, Color c)
        {
            if (m == null) return;
            c.a = 1f;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        }

        // ---------------------------------------------------------------- mesh surgery

        private static bool IsHeadBone(string bone) => bone == "Head" || bone == "neck_01";

        private static bool IsHandBone(string bone) =>
            bone.StartsWith("hand_") || bone.StartsWith("thumb_") || bone.StartsWith("index_") ||
            bone.StartsWith("middle_") || bone.StartsWith("ring_") || bone.StartsWith("pinky_");

        /// <summary>The bone with the largest weight on each vertex.</summary>
        private static string[] DominantBones(Mesh mesh, Transform[] meshBones)
        {
            var weights = mesh.boneWeights;
            var result = new string[weights.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                var w = weights[i];
                int best = w.boneIndex0;
                float bw = w.weight0;
                if (w.weight1 > bw) { best = w.boneIndex1; bw = w.weight1; }
                if (w.weight2 > bw) { best = w.boneIndex2; bw = w.weight2; }
                if (w.weight3 > bw) { best = w.boneIndex3; }
                result[i] = best >= 0 && best < meshBones.Length && meshBones[best] != null ? meshBones[best].name : "";
            }
            return result;
        }

        private static List<int> AllTriangles(Mesh mesh)
        {
            var all = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++) all.AddRange(mesh.GetTriangles(s));
            return all;
        }

        /// <summary>The base body cut down to the head and neck (the clothes cover the rest). Cached per source mesh.</summary>
        internal static Mesh CutHead(Mesh source, Transform[] meshBones)
        {
            if (headMeshes.TryGetValue(source, out var cached) && cached != null) return cached;
            var dominant = DominantBones(source, meshBones);
            var tris = AllTriangles(source);
            var kept = new List<int>();
            for (int i = 0; i + 2 < tris.Count; i += 3)
                if (IsHeadBone(dominant[tris[i]]) && IsHeadBone(dominant[tris[i + 1]]) && IsHeadBone(dominant[tris[i + 2]]))
                    kept.AddRange(new[] { tris[i], tris[i + 1], tris[i + 2] });
            var mesh = Instantiate(source);
            mesh.name = source.name + " (head)";
            mesh.subMeshCount = 1;
            mesh.SetTriangles(kept, 0, true);
            headMeshes[source] = mesh;
            return mesh;
        }

        /// <summary>Top of a mesh's bounds in the space of <paramref name="root"/> (the model may rotate its mesh nodes).</summary>
        internal static float RestTop(Transform root, Transform meshNode, Mesh mesh)
        {
            var m = root.worldToLocalMatrix * meshNode.localToWorldMatrix;
            var b = mesh.bounds;
            float top = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                top = Mathf.Max(top, m.MultiplyPoint3x4(c).y);
            }
            return top;
        }

        /// <summary>Highest vertex used by a triangle, metres above the feet in the rest pose.</summary>
        internal static float TopOf(Mesh mesh)
        {
            var v = mesh.vertices;
            float top = float.MinValue;
            foreach (int i in AllTriangles(mesh)) top = Mathf.Max(top, v[i].y);
            return top == float.MinValue ? 0f : top;
        }

        /// <summary>The outfit's arms with two submeshes: sleeves (0) and hands (1). Cached per source mesh.</summary>
        internal static Mesh SplitHands(Mesh source, Transform[] meshBones)
        {
            if (armMeshes.TryGetValue(source, out var cached) && cached != null) return cached;
            var dominant = DominantBones(source, meshBones);
            var tris = AllTriangles(source);
            var cloth = new List<int>();
            var skin = new List<int>();
            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                bool hand = IsHandBone(dominant[tris[i]]) && IsHandBone(dominant[tris[i + 1]]) && IsHandBone(dominant[tris[i + 2]]);
                (hand ? skin : cloth).AddRange(new[] { tris[i], tris[i + 1], tris[i + 2] });
            }
            var mesh = Instantiate(source);
            mesh.name = source.name + " (split)";
            mesh.subMeshCount = 2;
            mesh.SetTriangles(cloth, 0, true);
            mesh.SetTriangles(skin, 1, true);
            armMeshes[source] = mesh;
            return mesh;
        }
    }
}
