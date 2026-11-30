using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Tinyverse.Avatars.Editor
{
    /// <summary>
    /// Renders review images of the human avatars (both styles, every preset, skin tone, hair style and clip) in a
    /// plain daylight scene, for judging how they look without starting a world:
    /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.Render -galleryOut DIR</code>
    /// (needs a GPU, so not with -nographics).
    /// </summary>
    public static class AvatarGallery
    {
        private static readonly Color[] SkinTones =
        {
            Hex("#f6dccb"), Hex("#efc8ae"), Hex("#e3b190"), Hex("#d69f7e"), Hex("#c68a62"),
            Hex("#ad7650"), Hex("#8d5a3a"), Hex("#70452b"), Hex("#56331f"), Hex("#3e2416"),
        };

        private static Color Hex(string h) => ColorUtility.TryParseHtmlString(h, out var c) ? c : Color.magenta;

        private static string outDir;
        private static Camera cam;
        private static readonly List<GameObject> spawned = new List<GameObject>();

        public static void Render()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/gallery";
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                Shots();
            }
            finally
            {
                HumanCatalog.Style = before;
                Clear();
            }
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        /// <summary>
        /// Review images of the standing idle only: every figure front and side, close-ups, and the change from
        /// walking to standing still and back. With <c>-idleBefore DIR</c> (an earlier run's output) it also writes
        /// <c>before-after.png</c>, that run's line-up above this one's.
        /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.RenderIdle -galleryOut DIR [-idleBefore DIR]</code>
        /// </summary>
        public static void RenderIdle()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/idle-review";
            int b = Array.IndexOf(args, "-idleBefore");
            string beforeDir = b >= 0 && b + 1 < args.Length ? args[b + 1] : null;
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                IdleShots();
            }
            finally
            {
                HumanCatalog.Style = before;
                Clear();
            }
            Stack(Path.Combine(outDir, "lineup.png"), Path.Combine(outDir, "idle-lineup-front.png"), Path.Combine(outDir, "idle-lineup-side.png"));
            if (beforeDir != null)
                Stack(Path.Combine(outDir, "before-after.png"), Path.Combine(beforeDir, "idle-lineup-front.png"), Path.Combine(outDir, "idle-lineup-front.png"),
                    Path.Combine(beforeDir, "idle-lineup-side.png"), Path.Combine(outDir, "idle-lineup-side.png"));
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        /// <summary>
        /// Review images of flying at ground level: every figure standing, hovering and flying forward (two moments of
        /// each loop) side by side on the ground (<c>flight-lineup.png</c>), and taking off, flying off, stopping
        /// and landing frame by frame (<c>flight-transition-*.png</c>).
        /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.RenderFlight -galleryOut DIR</code>
        /// </summary>
        public static void RenderFlight()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/flight-review";
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                FlightShots();
            }
            finally
            {
                HumanCatalog.Style = before;
                Clear();
            }
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        /// <summary>
        /// Review images of walking and running at the default speeds (SPEC 16: walk 2 m/s, run 6 m/s): for every
        /// figure, a side-view strip of eight moments of one cycle (<c>walk-2ms-*.png</c>, <c>run-6ms-*.png</c>,
        /// stacked into <c>walk-2ms-all.png</c> and <c>run-6ms-all.png</c>), and all figures side by side walking and
        /// running at two moments (<c>walkrun-lineup-*.png</c>).
        /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.RenderWalkRun -galleryOut DIR</code>
        /// </summary>
        public static void RenderWalkRun()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/walkrun-review";
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                WalkRunShots();
            }
            finally
            {
                HumanCatalog.Style = before;
                Clear();
            }
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        private static void WalkRunShots()
        {
            var walkLength = Resources.Load<AnimationClip>(HumanCatalog.AnimationsFolder + "Walk").length;
            var jogLength = Resources.Load<AnimationClip>(HumanCatalog.AnimationsFolder + "Jog").length;
            foreach (var (name, hint, speed) in new[] { ("walk-2ms", "walk", 2f), ("run-6ms", "run", 6f) })
            {
                var rows = new List<string>();
                foreach (var (style, preset) in Everyone())
                {
                    const int n = 8;
                    float cycle = 0f;
                    for (int k = 0; k < n; k++)
                    {
                        var f = Figure(style, preset, new Vector3((k - (n - 1) * 0.5f) * 1.3f, 0f, 0f), 90f);
                        var t = HumanAnimationLogic.Choose(hint, Vector3.forward * speed, bodyScale: f.Animator.humanScale);
                        cycle = hint == "walk" ? walkLength / t.WalkRate : jogLength / t.JogRate;
                        Pose(f, hint, speed, 2f + k * cycle / n);
                        if (k == 0) Debug.Log($"[AvatarGallery] {name} {style} {preset}: {t}, cycle {cycle:0.000} s, {2f / cycle:0.00} steps/s");
                    }
                    string file = $"{name}-{style}-{preset}";
                    Shoot(file, new Vector3(0f, 0.95f, -11.5f), new Vector3(0f, 0.9f, 0f), 30f, 2000, 520);
                    rows.Add(Path.Combine(outDir, file + ".png"));
                    Clear();
                }
                Stack(Path.Combine(outDir, name + "-all.png"), rows.ToArray());
            }

            // Everyone side by side, walking (front row) and running (back row), at two moments.
            var everyone = new List<(AvatarStyle, string)>(Everyone());
            foreach (var moment in new[] { 0f, 0.3f })
            {
                for (int k = 0; k < everyone.Count; k++)
                {
                    float x = (k - (everyone.Count - 1) * 0.5f) * 1.7f;
                    var w = Figure(everyone[k].Item1, everyone[k].Item2, new Vector3(x, 0f, 0f), 90f);
                    Pose(w, "walk", 2f, 2f + moment);
                    var r = Figure(everyone[k].Item1, everyone[k].Item2, new Vector3(x, 0f, 3.5f), 90f);
                    Pose(r, "run", 6f, 2f + moment);
                }
                Shoot($"walkrun-lineup-{moment:0.0}", new Vector3(0f, 3.2f, -10.5f), new Vector3(0f, 0.8f, 1.6f), 48f);
                Clear();
            }
        }

        /// <summary>
        /// Review images of sitting: every figure seated on a chair-height box (0.45 m) from the front and the side,
        /// two on a bench side by side, seats of other heights (0.3 m and a 0.75 m stool), close-ups of the hands and
        /// hips, and every hair style seated.
        /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.RenderSit -galleryOut DIR</code>
        /// </summary>
        public static void RenderSit()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/sit-review";
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                SitShots();
            }
            finally
            {
                HumanCatalog.Style = before;
                Clear();
            }
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        /// <summary>
        /// Review images of the looks (M11.B): every outfit on every modern preset (front, back), every hair style on
        /// every modern preset (front, back, side), a long-haired person on a chair with a back, and low seats at
        /// tables. <c>-galleryOnly</c> names a part (outfits, hair, chair, table); default all.
        /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.RenderLooks -galleryOut DIR [-galleryOnly hair]</code>
        /// </summary>
        public static void RenderLooks()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/looks";
            int o = Array.IndexOf(args, "-galleryOnly");
            string only = o >= 0 && o + 1 < args.Length ? args[o + 1] : "";
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                if (only == "" || only == "outfits") OutfitShots();
                if (only == "" || only == "hair") HairShots();
                if (only == "afro") HairCloseShots("afro");
                if (only == "short") HairCloseShots("short");
                if (only == "beard") HairCloseShots("beard");
                if (only == "" || only == "chair") ChairShots();
                if (only == "" || only == "table") TableShots();
                if (only == "" || only == "closechair") CloseChairShots();
            }
            finally
            {
                HumanFigure.LowSeatSlideEnabled = true;
                HumanCatalog.Style = before;
                Clear();
            }
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        private static void OutfitShots()
        {
            var tops = new[] { Hex("#3b6ea8"), Hex("#b8452f"), Hex("#d9d2c0"), Hex("#4a7a4f") };
            foreach (var preset in HumanCatalog.ModernPresets)
            {
                var outfits = HumanCatalog.OutfitsFor(preset);
                for (int k = 0; k < outfits.Count; k++)
                {
                    var f = Figure(AvatarStyle.Modern, preset.Id, new Vector3((k - (outfits.Count - 1) * 0.5f) * 0.95f, 0f, 0f), 180f, null, "", null, outfits[k].Id);
                    // The colours apply to every outfit: a different top and trousers colour on each figure.
                    var look = AvatarLook.Default;
                    look.BodyPreset = preset.Id;
                    look.Outfit = outfits[k].Id;
                    look.TopColor = tops[k % tops.Length];
                    look.BottomColor = k == 0 ? Hex("#3a4a66") : Hex("#2b2b30");
                    f.ApplyLook(look);
                }
                Shoot($"outfits-{preset.Id}-front", new Vector3(0f, 1.0f, -4.6f), new Vector3(0f, 0.9f, 0f), 40f, 1100, 800);
                Shoot($"outfits-{preset.Id}-back", new Vector3(0f, 1.0f, 4.6f), new Vector3(0f, 0.9f, 0f), 40f, 1100, 800);
                Shoot($"outfits-{preset.Id}-feet", new Vector3(0f, 0.45f, -2.6f), new Vector3(0f, 0.3f, 0f), 30f, 1100, 450);
                Shoot($"outfits-{preset.Id}-chest", new Vector3(0f, 1.3f, -2.6f), new Vector3(0f, 1.2f, 0f), 30f, 1100, 600);
                Clear();
            }
        }

        private static void HairShots()
        {
            var colors = new[] { Hex("#2c1f17"), Hex("#6e4a2e"), Hex("#c9a36a"), Hex("#151210"), Hex("#8f3c1e"), Hex("#4a3122"), Hex("#9a9a9a"), Hex("#d8c08a") };
            foreach (var preset in HumanCatalog.ModernPresets)
            {
                var hairs = HumanCatalog.HairStyles;
                for (int i = 0; i < hairs.Count; i++)
                    Figure(AvatarStyle.Modern, preset.Id, new Vector3((i - (hairs.Count - 1) * 0.5f) * 0.7f, 0f, 0f), 180f, null, hairs[i].Id, colors[i % colors.Length]);
                Shoot($"hair-{preset.Id}-front", new Vector3(0f, 1.5f, -4.0f), new Vector3(0f, 1.35f, 0f), 34f, 1400, 600);
                Shoot($"hair-{preset.Id}-back", new Vector3(0f, 1.5f, 4.0f), new Vector3(0f, 1.35f, 0f), 34f, 1400, 600);
                Clear();
                for (int i = 0; i < hairs.Count; i++)
                    Figure(AvatarStyle.Modern, preset.Id, new Vector3(0f, 0f, (i - (hairs.Count - 1) * 0.5f) * 0.7f), 90f, null, hairs[i].Id, colors[i % colors.Length]);
                Shoot($"hair-{preset.Id}-side", new Vector3(-4.0f, 1.5f, 0f), new Vector3(0f, 1.35f, 0f), 34f, 1400, 600);
                Clear();
                // Close-ups of the heads: three-quarter front, side and back, one column per style.
                var columns = new List<string>();
                for (int i = 0; i < hairs.Count; i++)
                {
                    var f = Figure(AvatarStyle.Modern, preset.Id, Vector3.zero, 180f, null, hairs[i].Id, colors[i % colors.Length]);
                    var head = f.Animator.GetBoneTransform(HumanBodyBones.Head).position + new Vector3(0f, 0.05f, 0f);
                    var tiles = new List<string>();
                    foreach (var (tag, offset) in new[] { ("34", new Vector3(-0.45f, 0.05f, -0.8f)), ("side", new Vector3(-1.0f, 0.1f, 0f)), ("back", new Vector3(0.3f, 0.2f, 1.0f)) })
                    {
                        string name = $"hairhead-{preset.Id}-{hairs[i].Id}-{tag}";
                        Shoot(name, head + offset, head + new Vector3(0f, -0.1f, 0f), 30f, 300, 400);
                        tiles.Add(Path.Combine(outDir, name + ".png"));
                    }
                    Stack(Path.Combine(outDir, $"hairhead-{preset.Id}-{hairs[i].Id}.png"), tiles.ToArray());
                    columns.Add(Path.Combine(outDir, $"hairhead-{preset.Id}-{hairs[i].Id}.png"));
                    foreach (var t in tiles) File.Delete(t);
                    Clear();
                }
                Stack(Path.Combine(outDir, $"hairheads-{preset.Id}.png"), true, columns.ToArray());
                foreach (var c in columns) File.Delete(c);
            }
        }

        /// <summary>Large close-ups of one hair style on the masculine body in four tints: three-quarter front, side and back.</summary>
        private static void HairCloseShots(string style)
        {
            var colors = new[] { Hex("#2c1f17"), Hex("#8f3c1e"), Hex("#c9a36a"), Hex("#d8d8d8") };
            HumanFigure first = null;
            for (int i = 0; i < colors.Length; i++)
            {
                var f = Figure(AvatarStyle.Modern, HumanCatalog.Masculine, new Vector3(i * 0.6f, 0f, 0f), 180f, null, style, colors[i]);
                if (first == null) first = f;
            }
            var head = first.Animator.GetBoneTransform(HumanBodyBones.Head).position;
            Shoot($"close-{style}-front", new Vector3(0.9f, head.y + 0.1f, -1.6f), new Vector3(0.9f, head.y, 0f), 14f, 1400, 600);
            Shoot($"close-{style}-back", new Vector3(0.9f, head.y + 0.1f, 1.6f), new Vector3(0.9f, head.y, 0f), 14f, 1400, 600);
            Clear();
            for (int i = 0; i < colors.Length; i++)
                Figure(AvatarStyle.Modern, HumanCatalog.Masculine, new Vector3(0f, 0f, i * 0.6f), 90f, null, style, colors[i]);
            Shoot($"close-{style}-side", new Vector3(-1.6f, head.y + 0.1f, 0.9f), new Vector3(0f, head.y, 0.9f), 14f, 1400, 600);
            Clear();
        }

        private static void ChairShots()
        {
            var wood = new Color(0.55f, 0.38f, 0.24f);
            foreach (var preset in HumanCatalog.ModernPresets)
            {
                foreach (var hair in new[] { "long", "buns" })
                {
                    Seat(Vector3.zero, 0.45f, 0.45f, 0.45f, 90f, true, wood);
                    Seated(AvatarStyle.Modern, preset.Id, Vector3.up * 0.45f, 90f, 1.5f, hair, Hex("#6e4a2e"));
                    Shoot($"chair-{hair}-{preset.Id}-side", new Vector3(0f, 0.95f, -2.2f), new Vector3(-0.1f, 0.85f, 0f), 45f, 900, 900);
                    Shoot($"chair-{hair}-{preset.Id}-back34", new Vector3(-1.1f, 1.35f, 1.5f), new Vector3(-0.1f, 0.95f, 0f), 45f, 900, 900);
                    Clear();
                }
            }
        }

        /// <summary>A long-haired person on a seat whose back is close behind: hair as skinned (before) and lying flat (after).</summary>
        private static void CloseChairShots()
        {
            var wood = new Color(0.55f, 0.38f, 0.24f);
            foreach (var preset in new[] { HumanCatalog.Feminine, HumanCatalog.MasculineHeavy })
                foreach (bool fit in new[] { false, true })
                {
                    HumanFigure.HairSeatFitEnabled = fit;
                    Seat(Vector3.zero, 0.45f, 0.45f, 0.30f, 90f, true, wood); // back right behind the seat point
                    Seated(AvatarStyle.Modern, preset, Vector3.up * 0.45f, 90f, 1.5f, "long", Hex("#6e4a2e"));
                    string tag = fit ? "after" : "before";
                    Shoot($"closechair-{preset}-{tag}-side", new Vector3(0f, 0.95f, -2.2f), new Vector3(-0.1f, 0.85f, 0f), 45f, 900, 900);
                    Shoot($"closechair-{preset}-{tag}-back34", new Vector3(-1.2f, 1.4f, 1.6f), new Vector3(-0.1f, 0.95f, 0f), 45f, 900, 900);
                    Clear();
                }
            HumanFigure.HairSeatFitEnabled = true;
        }

        private static void TableShots()
        {
            var wood = new Color(0.55f, 0.38f, 0.24f);
            foreach (bool solid in new[] { false, true })
            {
                var all = new List<(AvatarStyle, string)>();
                foreach (var p in HumanCatalog.ModernPresets) all.Add((AvatarStyle.Modern, p.Id));
                for (int k = 0; k < all.Count; k++)
                {
                    var c = Vector3.zero;
                    Seat(c, 0.3f, 0.42f, 0.42f, 0f, false, wood);
                    // A table 0.4 m in front of the seat's middle: a top on four legs, or a solid block.
                    var table = new GameObject("Table");
                    spawned.Add(table);
                    table.transform.position = new Vector3(c.x, 0f, c.z + 0.85f);
                    var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                    mat.SetColor("_BaseColor", new Color(0.72f, 0.62f, 0.45f));
                    void Part(Vector3 pos, Vector3 size)
                    {
                        var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        b.transform.SetParent(table.transform, false);
                        b.transform.localPosition = pos;
                        b.transform.localScale = size;
                        b.GetComponent<Renderer>().sharedMaterial = mat;
                    }
                    if (solid) Part(new Vector3(0f, 0.375f, 0f), new Vector3(1.2f, 0.75f, 0.9f));
                    else
                    {
                        Part(new Vector3(0f, 0.72f, 0f), new Vector3(1.2f, 0.05f, 0.9f));
                        foreach (var sx in new[] { -0.55f, 0.55f })
                            foreach (var sz in new[] { -0.4f, 0.4f })
                                Part(new Vector3(sx, 0.35f, sz), new Vector3(0.06f, 0.7f, 0.06f));
                    }
                    Physics.SyncTransforms();
                    Seated(all[k].Item1, all[k].Item2, c + Vector3.up * 0.3f, 0f);
                    string kind = solid ? "solid" : "legs";
                    Shoot($"table-{kind}-{all[k].Item2}-side", new Vector3(-3.0f, 0.55f, 0.35f), new Vector3(0f, 0.5f, 0.35f), 40f, 900, 700);
                    Shoot($"table-{kind}-{all[k].Item2}-high", new Vector3(-1.3f, 1.5f, -1.2f), new Vector3(0f, 0.3f, 0.5f), 45f, 900, 700);
                    Clear();
                }
            }
        }

        /// <summary>
        /// Review images of low seats only: every body on seats of 0.3, 0.35, 0.4 and 0.45 m from the side, and all
        /// six on 0.3 m seats from the front and the three-quarter view, each once with the feet sliding forward
        /// (<c>after</c>) and once with the knees simply raised as before M10 (<c>before</c>).
        /// <code>Unity -batchmode -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.RenderLowSeats -galleryOut DIR</code>
        /// </summary>
        public static void RenderLowSeats()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-galleryOut");
            outDir = i >= 0 && i + 1 < args.Length ? args[i + 1] : "Logs/low-seats";
            Directory.CreateDirectory(outDir);
            var before = HumanCatalog.Style;
            try
            {
                SetUpScene();
                foreach (bool slide in new[] { false, true })
                {
                    HumanFigure.LowSeatSlideEnabled = slide;
                    string tag = slide ? "after" : "before";
                    var wood = new Color(0.55f, 0.38f, 0.24f);
                    var everyone = new List<(AvatarStyle, string)>(Everyone());
                    var heights = new[] { 0.3f, 0.35f, 0.4f, 0.45f };
                    var rows = new List<string>();
                    foreach (var (style, preset) in everyone)
                    {
                        for (int k = 0; k < heights.Length; k++)
                        {
                            var c = new Vector3((k - 1.5f) * 1.3f, 0f, 0f);
                            Seat(c, heights[k], 0.42f, 0.42f, 90f, false, wood);
                            Seated(style, preset, c + Vector3.up * heights[k], 90f);
                        }
                        string name = $"lowseat-{tag}-heights-{style}-{preset}";
                        Shoot(name, new Vector3(0f, 0.7f, -5.4f), new Vector3(0f, 0.5f, 0f), 30f, 1400, 520);
                        rows.Add(Path.Combine(outDir, name + ".png"));
                        Clear();
                    }
                    Stack(Path.Combine(outDir, $"lowseat-{tag}-heights.png"), rows.ToArray());
                    for (int k = 0; k < everyone.Count; k++)
                    {
                        var c = new Vector3((k - (everyone.Count - 1) * 0.5f) * 1.0f, 0f, 0f);
                        Seat(c, 0.3f, 0.42f, 0.42f, 180f, false, wood);
                        Seated(everyone[k].Item1, everyone[k].Item2, c + Vector3.up * 0.3f, 180f, 1.5f + 0.7f * k);
                    }
                    Shoot($"lowseat-{tag}-lineup-0.3-front", new Vector3(0f, 0.8f, -5.5f), new Vector3(0f, 0.5f, 0f), 45f);
                    Shoot($"lowseat-{tag}-lineup-0.3-34", new Vector3(-3.5f, 1.4f, -4.5f), new Vector3(-0.5f, 0.45f, 0f), 45f);
                    Clear();
                }
            }
            finally
            {
                HumanFigure.LowSeatSlideEnabled = true;
                HumanCatalog.Style = before;
                Clear();
            }
            Debug.Log("[AvatarGallery] wrote " + outDir);
        }

        /// <summary>
        /// Finds, for every body of both styles, how far to turn the arms in (<see cref="HumanFigure.IdleArmInFor"/>)
        /// so that in the standing idle the hands and forearms hang <see cref="ArmGap"/> clear of the hips and thighs at
        /// their closest over the loop, and logs the values to put in HumanFigure.
        /// <code>Unity -batchmode -nographics -quit -projectPath client -executeMethod Tinyverse.Avatars.Editor.AvatarGallery.MeasureIdleArms</code>
        /// </summary>
        public static void MeasureIdleArms()
        {
            var log = new System.Text.StringBuilder("[AvatarGallery] idle arms turned in (degrees) for a gap of " + ArmGap + " m:\n");
            var scratch = new Mesh();
            var before = HumanCatalog.Style;
            try
            {
                foreach (var preset in HumanCatalog.ModernPresets.Concat(HumanCatalog.ClassicPresets))
                {
                    float now = IdleArmGap(preset, HumanFigure.IdleArmInFor(preset), scratch);
                    float lo = -10f, hi = 25f;
                    for (int i = 0; i < 12; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (IdleArmGap(preset, mid, scratch) > ArmGap) lo = mid;
                        else hi = mid;
                    }
                    float angle = 0.5f * (lo + hi);
                    log.AppendLine($"{preset.Style} {preset.Id}: now {HumanFigure.IdleArmInFor(preset):0.0} deg, gap {now * 100f:0.0} cm; " +
                                   $"wanted {angle:0.0} deg, gap {IdleArmGap(preset, angle, scratch) * 100f:0.0} cm, untouched {IdleArmGap(preset, 0f, scratch) * 100f:0.0} cm");
                }
            }
            finally
            {
                HumanFigure.IdleArmInOverride = null;
                HumanCatalog.Style = before;
                Object.DestroyImmediate(scratch);
            }
            Debug.Log(log.ToString());
        }

        /// <summary>How far the hanging hands and forearms stay from the hips and thighs at their closest, metres.</summary>
        public const float ArmGap = 0.015f;

        /// <summary>
        /// The least sideways gap between the left hand or forearm and the body beside it (at the same height and
        /// depth) over the idle loop, with the arms turned in by <paramref name="armIn"/> degrees. Negative: inside.
        /// </summary>
        public static float IdleArmGap(BodyPreset preset, float armIn, Mesh scratch)
        {
            HumanCatalog.Style = preset.Style;
            HumanFigure.IdleArmInOverride = armIn;
            var root = new GameObject("Measure");
            try
            {
                var f = HumanFigure.Create(root.transform, preset);
                var look = AvatarLook.Default;
                look.BodyPreset = preset.Id;
                f.ApplyLook(look);
                var pose = new AvatarPose(Vector3.zero, 0f);
                var an = f.Animator;
                var rs = new List<SkinnedMeshRenderer>();
                foreach (var r in f.Renderers) if (r is SkinnedMeshRenderer smr) rs.Add(smr);
                var lHand = an.GetBoneTransform(HumanBodyBones.LeftHand);
                var lFore = an.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                var lArm = an.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                var rArm = an.GetBoneTransform(HumanBodyBones.RightUpperArm);
                float worst = float.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    for (int i = 0; i < 60; i++) f.Animate(pose, 1f / 60f);
                    var arm = SeatedMeasure.Vertices(rs, b => SeatedMeasure.IsUnder(b, lHand) || b == lFore, scratch);
                    float top = float.MinValue, bottom = float.MaxValue;
                    foreach (var v in arm) { top = Mathf.Max(top, v.y); bottom = Mathf.Min(bottom, v.y); }
                    var body = SeatedMeasure.Vertices(rs, b => !SeatedMeasure.IsUnder(b, lArm) && !SeatedMeasure.IsUnder(b, rArm), scratch)
                        .FindAll(c => c.x < 0f && c.y > bottom - 0.03f && c.y < top + 0.03f);
                    foreach (var v in arm)
                    {
                        float outer = float.NaN;
                        foreach (var c in body)
                        {
                            if (Mathf.Abs(c.y - v.y) > 0.02f || Mathf.Abs(c.z - v.z) > 0.03f) continue;
                            outer = float.IsNaN(outer) ? c.x : Mathf.Min(outer, c.x);
                        }
                        if (!float.IsNaN(outer)) worst = Mathf.Min(worst, outer - v.x);
                    }
                }
                return worst;
            }
            finally
            {
                Object.DestroyImmediate(root);
                HumanFigure.IdleArmInOverride = null;
            }
        }

        /// <summary>A box seat: its top at <paramref name="height"/>, centred on <paramref name="centre"/> (x, z), with a back if asked.</summary>
        private static void Seat(Vector3 centre, float height, float width, float depth, float yaw, bool back, Color color)
        {
            var root = new GameObject("Seat");
            root.transform.SetPositionAndRotation(new Vector3(centre.x, 0f, centre.z), Quaternion.Euler(0f, yaw, 0f));
            spawned.Add(root);
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetColor("_BaseColor", color);
            void Part(Vector3 c, Vector3 size)
            {
                var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                b.transform.SetParent(root.transform, false);
                b.transform.localPosition = c;
                b.transform.localScale = size;
                b.GetComponent<Renderer>().sharedMaterial = mat;
            }
            Part(new Vector3(0f, height * 0.5f, 0f), new Vector3(width, height, depth));
            if (back) Part(new Vector3(0f, height + 0.4f, -depth * 0.5f - 0.03f), new Vector3(width, 0.8f, 0.06f));
            Physics.SyncTransforms(); // a seated figure looks for the floor under its feet
        }

        /// <summary>A figure seated on the seat point <paramref name="seatTop"/> (the middle of a seat's top), facing <paramref name="yaw"/>.</summary>
        private static HumanFigure Seated(AvatarStyle style, string preset, Vector3 seatTop, float yaw, float seconds = 1.5f, string hair = "", Color? hairColor = null, string outfit = "")
        {
            var f = Figure(style, preset, seatTop, yaw, null, hair, hairColor, outfit);
            var pose = new AvatarPose(seatTop, yaw, Vector3.zero, MoveKind.Walk, AvatarAnimations.Sit) { SeatedOn = 1 };
            int frames = Mathf.Max(1, Mathf.RoundToInt(seconds * 60f));
            for (int k = 0; k < frames; k++) f.Animate(pose, 1f / 60f);
            return f;
        }

        private static void SitShots()
        {
            var wood = new Color(0.55f, 0.38f, 0.24f);
            var everyone = new List<(AvatarStyle, string)>(Everyone());
            var measures = new System.Text.StringBuilder("[AvatarGallery] seated measurements (seat top 0.45 m):\n");

            // 1. Line-up on chairs, front and side.
            for (int i = 0; i < everyone.Count; i++)
            {
                var c = new Vector3((i - (everyone.Count - 1) * 0.5f) * 1.0f, 0f, 0f);
                Seat(c, 0.45f, 0.45f, 0.45f, 180f, true, wood);
                Seated(everyone[i].Item1, everyone[i].Item2, c + Vector3.up * 0.45f, 180f, 1.5f + 0.7f * i);
            }
            Shoot("sit-lineup-front", new Vector3(0f, 1.0f, -6.0f), new Vector3(0f, 0.7f, 0f), 40f);
            Shoot("sit-lineup-front-low", new Vector3(0f, 0.45f, -5.0f), new Vector3(0f, 0.6f, 0f), 45f);
            Clear();
            for (int i = 0; i < everyone.Count; i++)
            {
                var c = new Vector3((i - (everyone.Count - 1) * 0.5f) * 1.25f, 0f, 0f);
                Seat(c, 0.45f, 0.45f, 0.45f, 90f, true, wood);
                Seated(everyone[i].Item1, everyone[i].Item2, c + Vector3.up * 0.45f, 90f, 1.5f + 0.7f * i);
            }
            Shoot("sit-lineup-side", new Vector3(0f, 0.8f, -7.5f), new Vector3(0f, 0.7f, 0f), 45f);
            Clear();

            // 2. Each figure alone, front, side, three-quarter and the hands, close.
            foreach (var (style, preset) in everyone)
            {
                Seat(Vector3.zero, 0.45f, 0.45f, 0.45f, 180f, true, wood);
                var fig = Seated(style, preset, Vector3.up * 0.45f, 180f);
                Measure(fig, $"{style} {preset}", 0.45f, measures);
                Shoot($"sit-{style}-{preset}-front", new Vector3(0f, 0.9f, -2.4f), new Vector3(0f, 0.7f, 0f), 45f, 900, 900);
                Shoot($"sit-{style}-{preset}-side", new Vector3(-2.4f, 0.8f, 0f), new Vector3(0f, 0.7f, -0.1f), 45f, 900, 900);
                Shoot($"sit-{style}-{preset}-34", new Vector3(-1.4f, 1.3f, -1.6f), new Vector3(0f, 0.65f, -0.1f), 45f, 900, 900);
                Shoot($"sit-{style}-{preset}-hands", new Vector3(-0.5f, 1.25f, -0.9f), new Vector3(0f, 0.55f, -0.15f), 40f, 900, 900);
                Clear();
            }

            // 3. A bench with two people, front and side.
            foreach (var (a, b) in new[] { ((AvatarStyle.Modern, HumanCatalog.Masculine), (AvatarStyle.Modern, HumanCatalog.Feminine)),
                                           ((AvatarStyle.Modern, HumanCatalog.MasculineHeavy), (AvatarStyle.Modern, HumanCatalog.FeminineSlim)),
                                           ((AvatarStyle.Classic, HumanCatalog.Masculine), (AvatarStyle.Classic, HumanCatalog.Feminine)) })
            {
                Seat(Vector3.zero, 0.45f, 1.6f, 0.45f, 180f, false, wood);
                Seated(a.Item1, a.Item2, new Vector3(-0.35f, 0.45f, 0f), 180f, 1.5f);
                Seated(b.Item1, b.Item2, new Vector3(0.35f, 0.45f, 0f), 180f, 4.1f);
                Shoot($"bench-{a.Item1}-{a.Item2}-{b.Item2}-front", new Vector3(0.3f, 1.0f, -3.2f), new Vector3(0f, 0.7f, 0f), 45f);
                Shoot($"bench-{a.Item1}-{a.Item2}-{b.Item2}-side", new Vector3(-3.2f, 0.9f, -0.4f), new Vector3(0f, 0.7f, 0f), 45f);
                Clear();
            }

            // 4. Seat heights: a low 0.3 m seat, the chair, a 0.75 m stool.
            var heights = new[] { 0.3f, 0.45f, 0.75f };
            foreach (var (style, preset) in everyone)
            {
                for (int i = 0; i < heights.Length; i++)
                {
                    var c = new Vector3((i - 1) * 1.4f, 0f, 0f);
                    Seat(c, heights[i], 0.42f, 0.42f, 90f, false, wood);
                    Seated(style, preset, c + Vector3.up * heights[i], 90f);
                }
                Shoot($"heights-{style}-{preset}", new Vector3(0f, 0.9f, -5f), new Vector3(0f, 0.7f, 0f), 45f);
                Clear();
            }

            // 5. Every hair style seated, both modern genders and classic.
            foreach (var (style, preset) in new[] { (AvatarStyle.Modern, HumanCatalog.Masculine), (AvatarStyle.Modern, HumanCatalog.Feminine), (AvatarStyle.Classic, HumanCatalog.Feminine) })
            {
                var hairs = HumanCatalog.HairStyles;
                var colors = new[] { Hex("#2c1f17"), Hex("#6e4a2e"), Hex("#c9a36a"), Hex("#151210"), Hex("#8f3c1e"), Hex("#4a3122") };
                for (int i = 0; i < hairs.Count; i++)
                {
                    var c = new Vector3((i - (hairs.Count - 1) * 0.5f) * 0.8f, 0f, 0f);
                    Seat(c, 0.45f, 0.45f, 0.45f, 160f, true, wood);
                    Seated(style, preset, c + Vector3.up * 0.45f, 160f, 1.5f, hairs[i].Id, colors[i % colors.Length]);
                }
                Shoot($"sit-hair-{style}-{preset}", new Vector3(0f, 1.3f, -3.6f), new Vector3(0f, 0.8f, 0f), 50f);
                Shoot($"sit-hair-back-{style}-{preset}", new Vector3(0f, 1.6f, 3.0f), new Vector3(0f, 0.9f, 0f), 50f);
                Clear();
            }

            // 6. Long hair against a chair back, from the side, the chair back cut away to its edge.
            foreach (var (style, preset) in new[] { (AvatarStyle.Modern, HumanCatalog.Feminine), (AvatarStyle.Modern, HumanCatalog.FeminineSlim), (AvatarStyle.Classic, HumanCatalog.Feminine) })
            {
                foreach (var hair in HumanCatalog.HairStyles)
                {
                    if (hair.Id != "long") continue;
                    Seat(Vector3.zero, 0.45f, 0.45f, 0.45f, 90f, true, wood);
                    Seated(style, preset, Vector3.up * 0.45f, 90f, 1.5f, hair.Id, Hex("#6e4a2e"));
                    Shoot($"sit-hair-side-{style}-{preset}", new Vector3(0f, 0.95f, -2.2f), new Vector3(-0.1f, 0.85f, 0f), 45f, 900, 900);
                    Clear();
                }
            }
            Debug.Log(measures.ToString());
        }

        /// <summary>Logs where a seated figure's flesh meets the seat and how its hands rest on its thighs.</summary>
        private static void Measure(HumanFigure f, string label, float seatTop, System.Text.StringBuilder log)
        {
            var scratch = new Mesh();
            var rs = new List<SkinnedMeshRenderer>();
            foreach (var r in f.Renderers) if (r is SkinnedMeshRenderer smr) rs.Add(smr);
            foreach (var smr in rs) smr.forceMatrixRecalculationPerRender = true;
            float contact = SeatedMeasure.SeatContact(f.Animator, rs, scratch) - seatTop;
            float l = SeatedMeasure.HandOnThigh(f.Animator, rs, true, scratch);
            float r2 = SeatedMeasure.HandOnThigh(f.Animator, rs, false, scratch);
            var hips = f.CurrentHipJoints;
            log.AppendLine($"{label}: flesh under the hips {contact * 100f:0.0} cm from the seat (clearance {f.SeatClearance:0.000}), " +
                           $"hands over thighs {l * 100f:0.0} / {r2 * 100f:0.0} cm, hip joints {hips:F3}, lowest {f.LowestPoint(scratch):0.000}");
            Object.DestroyImmediate(scratch);
        }

        private static void FlightShots()
        {
            // Each figure, side view from low down so any gap under the body (or limbs through the ground) shows.
            var rows = new List<string>();
            var poses = new (string hint, float speed, float seconds)[]
            {
                ("idle", 0f, 1.5f), ("fly", 0f, 1.5f), ("fly", 0f, 3.1f), ("fly", 12f, 1.5f), ("fly", 12f, 1.8f),
            };
            var spots = new[] { -5.2f, -3.4f, -1.6f, 1.2f, 4.4f }; // the flying ones lie a body length apart
            foreach (var (style, preset) in Everyone())
            {
                for (int k = 0; k < poses.Length; k++)
                {
                    var f = Figure(style, preset, new Vector3(spots[k], 0f, 0f), 90f);
                    Pose(f, poses[k].hint, poses[k].speed, poses[k].seconds);
                }
                string name = $"flight-{style}-{preset}";
                Shoot(name, new Vector3(0f, 0.75f, -9.5f), new Vector3(0f, 0.85f, 0f), 36f, 1600, 560);
                rows.Add(Path.Combine(outDir, name + ".png"));
                Clear();
            }
            Stack(Path.Combine(outDir, "flight-lineup.png"), rows.ToArray());

            // Taking off from standing, flying off, stopping and landing: frames at the given times after each change.
            foreach (var (style, preset) in new[] { (AvatarStyle.Modern, HumanCatalog.Masculine), (AvatarStyle.Modern, HumanCatalog.FeminineSlim), (AvatarStyle.Classic, HumanCatalog.Feminine) })
            {
                var f = Figure(style, preset, Vector3.zero, 90f);
                var frames = new List<string>();
                void Frame(string tag)
                {
                    string name = $"takeoff-{style}-{preset}-{frames.Count:00}-{tag}";
                    Shoot(name, new Vector3(0f, 0.85f, -3.6f), new Vector3(0f, 0.85f, 0f), 40f, 360, 620);
                    frames.Add(Path.Combine(outDir, name + ".png"));
                }
                Pose(f, "idle", 0f, 1.5f);
                Frame("standing");
                void Steps(string hint, float speed, string tag, params float[] times)
                {
                    float done = 0f;
                    foreach (var t in times)
                    {
                        Pose(f, hint, speed, t - done);
                        done = t;
                        Frame($"{tag}-{t:0.00}s");
                    }
                }
                Steps("fly", 0f, "hover", 0.1f, 0.25f, 0.5f, 1.2f);
                Steps("fly", 12f, "fly", 0.1f, 0.25f, 0.6f);
                Steps("fly", 0f, "stop", 0.15f, 0.4f, 1.0f);
                Steps("idle", 0f, "land", 0.1f, 0.25f, 0.8f);
                Stack(Path.Combine(outDir, $"flight-transition-{style}-{preset}.png"), Horizontal, frames.ToArray());
                foreach (var p in frames) File.Delete(p);
                Clear();
            }
        }

        private static List<(AvatarStyle, string)> Everyone()
        {
            var all = new List<(AvatarStyle, string)>();
            foreach (var p in HumanCatalog.ModernPresets) all.Add((AvatarStyle.Modern, p.Id));
            foreach (var p in HumanCatalog.ClassicPresets) all.Add((AvatarStyle.Classic, p.Id));
            return all;
        }

        private static void IdleShots()
        {
            var everyone = Everyone();
            // Line-up, front and left side, after 2.5 s of standing.
            for (int i = 0; i < everyone.Count; i++)
                Pose(Figure(everyone[i].Item1, everyone[i].Item2, new Vector3((i - (everyone.Count - 1) * 0.5f) * 0.9f, 0f, 0f), 180f), "idle", 0f, 1.5f);
            Shoot("idle-lineup-front", new Vector3(0f, 1.0f, -6.4f), new Vector3(0f, 0.88f, 0f), 26f, 1600, 800);
            foreach (var go in spawned) go.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            Shoot("idle-lineup-side", new Vector3(0f, 1.0f, -6.4f), new Vector3(0f, 0.88f, 0f), 26f, 1600, 800);
            Clear();

            // Each figure on its own, front, side and from above the shoulder (hands against the hips).
            foreach (var (style, preset) in everyone)
            {
                var f = Figure(style, preset, Vector3.zero, 180f);
                Pose(f, "idle", 0f, 1.5f);
                string n = $"idle-{style}-{preset}";
                Shoot(n + "-front", new Vector3(0f, 1.0f, -3.1f), new Vector3(0f, 0.92f, 0f), 38f, 720, 1000);
                Shoot(n + "-side", new Vector3(-3.1f, 1.0f, 0f), new Vector3(0f, 0.92f, 0f), 38f, 720, 1000);
                Shoot(n + "-hands", new Vector3(-0.9f, 1.25f, -1.3f), new Vector3(0f, 0.85f, 0f), 40f, 900, 900);
                Stack(Path.Combine(outDir, n + ".png"), Horizontal, Path.Combine(outDir, n + "-front.png"), Path.Combine(outDir, n + "-side.png"), Path.Combine(outDir, n + "-hands.png"));
                Clear();
            }

            // Walking, stopping and starting again, side view: frames at the given times after each change.
            foreach (var (style, preset) in new[] { (AvatarStyle.Modern, HumanCatalog.Masculine), (AvatarStyle.Modern, HumanCatalog.Feminine), (AvatarStyle.Classic, HumanCatalog.Masculine) })
            {
                var f = Figure(style, preset, Vector3.zero, 90f);
                var frames = new List<string>();
                void Frame(string tag)
                {
                    string name = $"stop-{style}-{preset}-{frames.Count:00}-{tag}";
                    Shoot(name, new Vector3(0f, 1.0f, -3.0f), new Vector3(0f, 0.9f, 0f), 40f, 480, 720);
                    frames.Add(Path.Combine(outDir, name + ".png"));
                }
                Pose(f, "walk", 1.2f, 2.0f);
                Frame("walking");
                float done = 0f;
                foreach (var t in new[] { 0.1f, 0.2f, 0.35f, 0.5f, 0.8f, 1.5f })
                {
                    Pose(f, "idle", 0f, t - done);
                    done = t;
                    Frame($"stopped-{t:0.00}s");
                }
                done = 0f;
                foreach (var t in new[] { 0.15f, 0.35f, 0.7f })
                {
                    Pose(f, "walk", 1.2f, t - done);
                    done = t;
                    Frame($"walking-again-{t:0.00}s");
                }
                Stack(Path.Combine(outDir, $"stop-after-walk-{style}-{preset}.png"), Horizontal, frames.ToArray());
                foreach (var p in frames) File.Delete(p);
                Clear();
            }
        }

        private const bool Horizontal = true;

        private static void Stack(string target, params string[] sources) => Stack(target, false, sources);

        /// <summary>Joins PNG images into one, top to bottom (or left to right), with a thin gap.</summary>
        private static void Stack(string target, bool horizontal, params string[] sources)
        {
            var images = new List<Texture2D>();
            foreach (var s in sources)
            {
                if (!File.Exists(s)) { Debug.LogWarning("[AvatarGallery] missing " + s); continue; }
                var t = new Texture2D(2, 2, TextureFormat.RGB24, false);
                t.LoadImage(File.ReadAllBytes(s));
                images.Add(t);
            }
            if (images.Count == 0) return;
            const int gap = 6;
            int w = 0, h = 0;
            foreach (var t in images)
            {
                if (horizontal) { w += t.width + gap; h = Mathf.Max(h, t.height); }
                else { h += t.height + gap; w = Mathf.Max(w, t.width); }
            }
            var result = new Texture2D(w, h, TextureFormat.RGB24, false);
            var fill = new Color32[w * h];
            for (int i = 0; i < fill.Length; i++) fill[i] = new Color32(30, 30, 30, 255);
            result.SetPixels32(fill);
            int x = 0, y = h;
            foreach (var t in images)
            {
                if (horizontal) { result.SetPixels(x, h - t.height, t.width, t.height, t.GetPixels()); x += t.width + gap; }
                else { y -= t.height; result.SetPixels(0, y, t.width, t.height, t.GetPixels()); y -= gap; }
                Object.DestroyImmediate(t);
            }
            result.Apply();
            File.WriteAllBytes(target, result.EncodeToPNG());
            Object.DestroyImmediate(result);
        }

        private static void SetUpScene()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var sunGo = new GameObject("Sun");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.4f;
            sun.color = new Color(1f, 0.96f, 0.9f);
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sun.lightmapBakeType = LightmapBakeType.Realtime;
            sun.renderMode = LightRenderMode.ForcePixel;
            sunGo.transform.rotation = Quaternion.Euler(40f, 25f, 0f); // from behind the camera's left shoulder
            RenderSettings.sun = sun;
            var sky = new Color(0.52f, 0.62f, 0.78f);
            var horizon = new Color(0.62f, 0.64f, 0.62f);
            var groundCol = new Color(0.33f, 0.32f, 0.29f);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = sky;
            RenderSettings.ambientEquatorColor = horizon;
            RenderSettings.ambientGroundColor = groundCol;
            RenderSettings.ambientIntensity = 1f;
            // Nothing is baked here, so the probe the shaders read is set by hand (as the world does).
            var sh = new SphericalHarmonicsL2();
            sh.AddAmbientLight(horizon * 0.8f);
            sh.AddDirectionalLight(Vector3.up, (sky - horizon * 0.5f) * 0.9f, 1f);
            sh.AddDirectionalLight(Vector3.down, groundCol * 0.4f, 1f);
            RenderSettings.ambientProbe = sh;
            RenderSettings.fog = false;
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.transform.localScale = new Vector3(10f, 1f, 10f);
            var gm = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            gm.SetColor("_BaseColor", new Color(0.55f, 0.57f, 0.5f));
            ground.GetComponent<Renderer>().sharedMaterial = gm;
            var camGo = new GameObject("GalleryCamera");
            cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.62f, 0.72f, 0.86f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 200f;
            cam.allowHDR = true;
        }

        private static HumanFigure Figure(AvatarStyle style, string preset, Vector3 pos, float yaw, Color? skin = null, string hair = "", Color? hairColor = null, string outfit = "")
        {
            HumanCatalog.Style = style;
            var root = new GameObject($"{style} {preset}");
            root.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
            spawned.Add(root);
            var f = HumanFigure.Create(root.transform, HumanCatalog.FindPreset(preset, style), HumanCatalog.FindOutfit(outfit, HumanCatalog.FindPreset(preset, style)));
            var look = AvatarLook.Default;
            look.BodyPreset = preset;
            look.HairStyle = hair;
            look.Outfit = outfit;
            if (skin.HasValue) look.SkinColor = skin.Value;
            if (hairColor.HasValue) look.HairColor = hairColor.Value;
            f.ApplyLook(look);
            Pose(f, "idle", 0f, 1.0f);
            return f;
        }

        private static void Pose(HumanFigure f, string hint, float speed, float seconds)
        {
            var pose = new AvatarPose(f.transform.position, 0f, f.transform.parent.forward * speed, MoveKind.Walk, hint);
            int frames = Mathf.Max(1, Mathf.RoundToInt(seconds * 60f));
            for (int i = 0; i < frames; i++) f.Animate(pose, 1f / 60f);
        }

        private static void Clear()
        {
            foreach (var go in spawned) if (go != null) Object.DestroyImmediate(go);
            spawned.Clear();
        }

        private static void Shoot(string name, Vector3 from, Vector3 at, float fov, int w = 1280, int h = 720)
        {
            cam.transform.position = from;
            cam.transform.LookAt(at);
            cam.fieldOfView = fov;
            // Without a player loop the skinning is not redone after the bones move; ask for it on every render.
            foreach (var go in spawned)
                if (go != null)
                    foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>())
                        smr.forceMatrixRecalculationPerRender = true;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render(); // the first render after a change sets up shadows and lights; keep the second
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            cam.targetTexture = null;
            File.WriteAllBytes(Path.Combine(outDir, name + ".png"), tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            rt.Release();
            Object.DestroyImmediate(rt);
        }

        private static void Shots()
        {
            // 1. Line-up, front and back: the modern presets, then the classic ones.
            var lineup = new List<(AvatarStyle, string)>();
            foreach (var p in HumanCatalog.ModernPresets) lineup.Add((AvatarStyle.Modern, p.Id));
            foreach (var p in HumanCatalog.ClassicPresets) lineup.Add((AvatarStyle.Classic, p.Id));
            for (int i = 0; i < lineup.Count; i++)
                Figure(lineup[i].Item1, lineup[i].Item2, new Vector3((i - (lineup.Count - 1) * 0.5f) * 0.9f, 0f, 0f), 180f);
            Shoot("lineup-front", new Vector3(0f, 1.1f, -6.2f), new Vector3(0f, 0.95f, 0f), 40f);
            Shoot("lineup-back", new Vector3(0f, 1.1f, 6.2f), new Vector3(0f, 0.95f, 0f), 40f);
            // Figures face -Z here (yaw 180) so the camera at -Z sees their fronts.
            Clear();

            // 2. Faces, front and three-quarter.
            foreach (var (style, preset) in lineup)
            {
                var f = Figure(style, preset, Vector3.zero, 180f);
                var head = f.Animator.GetBoneTransform(HumanBodyBones.Head).position + new Vector3(0f, 0.08f, 0f);
                Shoot($"face-{style}-{preset}", head + new Vector3(0f, 0.02f, -0.75f), head, 30f, 720, 720);
                Shoot($"face34-{style}-{preset}", head + new Vector3(-0.5f, 0.05f, -0.55f), head, 30f, 720, 720);
                Shoot($"faceside-{style}-{preset}", head + new Vector3(-0.8f, 0f, 0f), head, 30f, 720, 720);
                Clear();
            }

            // 3. Skin tones, light to dark, both modern genders.
            foreach (var preset in new[] { HumanCatalog.Masculine, HumanCatalog.Feminine })
            {
                for (int i = 0; i < SkinTones.Length; i++)
                    Figure(AvatarStyle.Modern, preset, new Vector3((i - 4.5f) * 0.62f, 0f, 0f), 180f, SkinTones[i]);
                Shoot($"tones-{preset}", new Vector3(0f, 1.2f, -6.8f), new Vector3(0f, 1.0f, 0f), 45f);
                Shoot($"tones-faces-{preset}", new Vector3(0f, 1.5f, -4.6f), new Vector3(0f, 1.38f, 0f), 42f);
                Clear();
            }

            // 4. Every hair style on both modern genders (and classic for comparison).
            foreach (var (style, preset) in new[] { (AvatarStyle.Modern, HumanCatalog.Masculine), (AvatarStyle.Modern, HumanCatalog.Feminine), (AvatarStyle.Classic, HumanCatalog.Masculine), (AvatarStyle.Classic, HumanCatalog.Feminine) })
            {
                var hairs = HumanCatalog.HairStyles;
                var colors = new[] { Hex("#2c1f17"), Hex("#6e4a2e"), Hex("#c9a36a"), Hex("#151210"), Hex("#8f3c1e"), Hex("#4a3122") };
                for (int i = 0; i < hairs.Count; i++)
                    Figure(style, preset, new Vector3((i - 2.5f) * 0.7f, 0f, 0f), 160f, null, hairs[i].Id, colors[i]);
                Shoot($"hair-{style}-{preset}", new Vector3(0f, 1.62f, -2.9f), new Vector3(0f, 1.5f, 0f), 50f);
                Shoot($"hair-back-{style}-{preset}", new Vector3(0f, 1.62f, 2.9f), new Vector3(0f, 1.5f, 0f), 50f);
                Clear();
            }

            // 5. The clips, side view, modern masculine and feminine and classic masculine.
            var clips = new (string name, string hint, float speed, Vector3 vel)[]
            {
                ("idle", "idle", 0f, Vector3.zero), ("walk", "walk", 1.2f, Vector3.zero), ("walk 2", "walk", 2f, Vector3.zero),
                ("jog", "walk", 4f, Vector3.zero), ("run 6", "run", 6f, Vector3.zero), ("sprint", "run", 8f, Vector3.zero),
                ("hover", "fly", 0f, Vector3.zero), ("fly", "fly", 12f, Vector3.zero), ("fall", "fall", 0f, Vector3.zero),
            };
            foreach (var (style, preset) in new[] { (AvatarStyle.Modern, HumanCatalog.Masculine), (AvatarStyle.Modern, HumanCatalog.Feminine), (AvatarStyle.Classic, HumanCatalog.Masculine) })
            {
                foreach (var phase in new[] { 0.35f, 0.6f })
                {
                    for (int i = 0; i < clips.Length; i++)
                    {
                        float y = clips[i].hint == "fall" ? 0.6f : 0f; // flying is drawn above its position
                        var f = Figure(style, preset, new Vector3((i - (clips.Length - 1) * 0.5f) * 1.15f, y, 0f), 90f);
                        Pose(f, clips[i].hint, clips[i].speed, 1.5f + phase);
                    }
                    Shoot($"clips-{style}-{preset}-{phase:0.00}", new Vector3(0f, 1.3f, -9.4f), new Vector3(0f, 1.0f, 0f), 50f);
                    Clear();
                }
            }

            // 6. Close-up of shoulders and arms while walking and running (clothes clipping, wrists).
            foreach (var preset in new[] { HumanCatalog.Masculine, HumanCatalog.Feminine, HumanCatalog.MasculineHeavy, HumanCatalog.FeminineSlim })
            {
                for (int k = 0; k < 4; k++)
                {
                    var f = Figure(AvatarStyle.Modern, preset, new Vector3((k - 1.5f) * 1.1f, 0f, 0f), 200f);
                    Pose(f, k < 2 ? "walk" : "run", k < 2 ? 2f : 6f, 1.2f + k * 0.13f);
                }
                Shoot($"motion-closeup-{preset}", new Vector3(0f, 1.3f, -3.6f), new Vector3(0f, 1.1f, 0f), 50f);
                Clear();
            }
        }
    }
}
