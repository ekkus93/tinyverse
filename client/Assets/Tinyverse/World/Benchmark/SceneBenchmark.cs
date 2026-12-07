using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Tinyverse.World
{
    /// <summary>
    /// The frame-time benchmark of the 10,000-object scene (R7.3, H1), shared by the PlayMode test
    /// (<c>ScenePerformanceTests</c>) and the benchmark player (<see cref="BenchmarkRunner"/>). It builds the scene,
    /// looks at it from one fixed camera at 1280 by 720 with 4x MSAA and vsync off, and lets the engine render the
    /// camera once per frame at the end of the frame, as the player does. (A player in <c>-batchmode</c> renders no
    /// camera by itself, so there the camera is disabled and rendered by one explicit <c>Camera.Render</c> per frame;
    /// <c>TINYVERSE_PERF_RENDER=auto|manual</c> overrides the choice. The mode is recorded.) The renders of the benchmark camera are
    /// counted through <see cref="RenderPipelineManager.beginCameraRendering"/>; a run in which any measured frame
    /// did not render exactly once is marked failed. Writes <c>summary.txt</c>, <c>results.json</c> and <c>frames.csv</c>.
    /// </summary>
    public static class SceneBenchmark
    {
        public const int N = 10000;
        public const int Width = 1280, Height = 720, Msaa = 4;
        public const int WarmUpFrames = 120, MeasuredFrames = 900;
        public const string GitRevisionVariable = "TINYVERSE_GIT_REV";

        [Serializable]
        public class Result
        {
            public string variant, ssao, date, unity_version, git_revision, setup, render_mode;
            public string device_name, device_type, device_version, graphics_api;
            public bool software_renderer, graphics_multithreaded;
            public string processor; public int processor_threads, system_memory_mb;
            public int pictured_objects, model_objects;
            public int objects = N, resolution_width = Width, resolution_height = Height, msaa_render_texture = Msaa, msaa_pipeline_asset;
            public int warmup_frames = WarmUpFrames, measured_frames = MeasuredFrames;
            public double mean_ms, median_ms, p95_ms, p99_ms, max_ms;
            public int frames_over_16_7ms;
            public double draw_calls, setpass_calls, triangles, tick_ms_mean;
            public double camera_renders_per_frame;
            public int frames_with_wrong_render_count, other_enabled_cameras;
            public bool passed;
            public string failure;
        }

        public static bool IsSoftwareRenderer(string deviceName)
        {
            string n = (deviceName ?? "").ToLowerInvariant();
            return n.Contains("llvmpipe") || n.Contains("softpipe") || n.Contains("swiftshader") || n.Contains("software") || n.Contains("lavapipe");
        }

        /// <summary>Environment variable choosing the variant: <c>plain</c> (default) or <c>mixed</c>.</summary>
        public const string SsaoVariable = "TINYVERSE_BENCH_SSAO";
        public const string VariantVariable = "TINYVERSE_BENCH_VARIANT";

        // Mixed variant: 10% of the objects carry a picture (one of six), 5% a model with its own embedded image (one of four).
        static bool HasPicture(ulong id) => id % 10 == 0;
        static bool HasModel(ulong id) => id % 20 == 7;

        static PrimData Prim(ulong id, Vector3 pos, PrimShape shape, bool mixed = false)
        {
            var d = Prim(id, pos, shape);
            if (mixed && HasPicture(id)) d.Texture = BenchmarkAssets.PictureName((int)(id / 10));
            if (mixed && HasModel(id)) d.Mesh = BenchmarkAssets.ModelName((int)(id / 20));
            return d;
        }

        static PrimData Prim(ulong id, Vector3 pos, PrimShape shape) => new PrimData
        {
            Id = id,
            Shape = shape,
            Material = (PrimMaterial)(id % 5),
            Position = pos,
            Rotation = Quaternion.Euler(0, id % 360, 0),
            Scale = new Vector3(1, 0.5f + id % 3, 1),
            Color = new Color((id % 7) / 7f, (id % 11) / 11f, (id % 13) / 13f, 1),
            Solid = id % 4 != 0,
        };

        /// <summary>
        /// Runs the benchmark as a coroutine (drive it with <c>yield return</c> or <c>StartCoroutine</c>); the result
        /// is delivered through <paramref name="done"/>. <paramref name="setup"/> names where it ran ("editor-playmode",
        /// "player"). <paramref name="extraRendersPerFrame"/> (0 for a real run) adds manual renders; it exists to prove
        /// that the render-count check, which always requires exactly one render per frame, catches a double render.
        /// </summary>
        public static IEnumerator Run(string dir, string setup, Action<Result> done, int extraRendersPerFrame = 0)
        {
            Directory.CreateDirectory(dir);
            string variant = Environment.GetEnvironmentVariable(VariantVariable) ?? "plain";
            if (variant != "plain" && variant != "mixed") throw new ArgumentException(VariantVariable + " must be plain or mixed, not " + variant);
            bool mixed = variant == "mixed";
            if (mixed)
            {
                TextureAssets.Clear();
                MeshAssets.Clear();
                if (!BenchmarkAssets.Install()) throw new InvalidOperationException("the mixed benchmark's pictures or models were refused");
            }
            // Ambient occlusion is off by default (the client's default); TINYVERSE_BENCH_SSAO=1 switches it on to measure its cost.
            bool ssao = Environment.GetEnvironmentVariable(SsaoVariable) == "1";
            bool ssaoSet = AmbientOcclusion.SetEnabled(ssao);
            var root = new GameObject("PerfWorld");
            var reg = new ObjectRegistry(root.transform);
            var env = new WorldEnvironment(root.transform);
            env.Apply(new EnvironmentSettings { GroundSize = 512, TimeOfDay = 14, BoundsMin = new Vector3(-256, 0, -256), BoundsMax = new Vector3(256, 128, 256) });
            for (int i = 0; i < N; i++)
            {
                var pos = new Vector3((i % 100) * 2.5f - 125f, 1f + (i / 5000), (i / 100 % 50) * 2.5f - 62f);
                reg.Upsert(Prim((ulong)i + 1, pos, (PrimShape)(i % 6), mixed));
            }

            var camGo = new GameObject("PerfCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 70f;
            cam.farClipPlane = 600f;
            camGo.transform.position = new Vector3(0f, 12f, -90f);
            camGo.transform.LookAt(new Vector3(0f, 1f, 10f));
            var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = Msaa };
            cam.targetTexture = target;
            // Automatic: the camera stays enabled and the engine renders it once at the end of every frame, as it does the
            // player's camera. Manual (batch mode, where the engine renders no camera): disabled, one Camera.Render per frame.
            string mode = Environment.GetEnvironmentVariable("TINYVERSE_PERF_RENDER");
            bool manual = mode == "manual" || (mode != "auto" && Application.isBatchMode);
            cam.enabled = !manual;

            int renders = 0;
            void OnBegin(ScriptableRenderContext ctx, Camera c) { if (c == cam) renders++; }
            RenderPipelineManager.beginCameraRendering += OnBegin;

            int savedVSync = QualitySettings.vSyncCount, savedTarget = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;

            var rDraw = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);
            var rSet = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);
            var rTri = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count", 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);

            var frameMs = new double[MeasuredFrames];
            var tickMs = new double[MeasuredFrames];
            double draws = 0, sets = 0, tris = 0;
            int wrong = 0, rendersAtStart = 0, rendersLast = 0;
            try
            {
                for (int f = 0; f < WarmUpFrames + MeasuredFrames; f++)
                {
                    yield return null;
                    if (f == WarmUpFrames) rendersAtStart = rendersLast = renders;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    reg.Tick(Time.deltaTime);
                    sw.Stop();
                    if (manual) cam.Render();
                    for (int e = 0; e < extraRendersPerFrame; e++) cam.Render();
                    if (f >= WarmUpFrames)
                    {
                        int k = f - WarmUpFrames;
                        // The renders of the previous frame were counted when it ended; this resume is the start of the next.
                        if (k > 0 && renders - rendersLast != 1) wrong++;
                        rendersLast = renders;
                        frameMs[k] = Time.unscaledDeltaTime * 1000.0;
                        tickMs[k] = sw.Elapsed.TotalMilliseconds;
                        if (rDraw.Valid) draws += rDraw.LastValue;
                        if (rSet.Valid) sets += rSet.LastValue;
                        if (rTri.Valid) tris += rTri.LastValue;
                    }
                }
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= OnBegin;
                rDraw.Dispose(); rSet.Dispose(); rTri.Dispose();
                QualitySettings.vSyncCount = savedVSync;
                Application.targetFrameRate = savedTarget;
            }

            // A picture of the benchmark view (picture.png), so a change to the rendering can be compared by eye and by pixels.
            try
            {
                cam.enabled = false;
                cam.Render();
                var prev = RenderTexture.active;
                RenderTexture.active = target;
                var shot = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                shot.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                RenderTexture.active = prev;
                File.WriteAllBytes(Path.Combine(dir, "picture.png"), shot.EncodeToPNG());
                UnityEngine.Object.Destroy(shot);
            }
            catch (Exception e) { Debug.LogWarning("[ScenePerformance] no picture: " + e.Message); }

            var sorted = frameMs.OrderBy(v => v).ToArray();
            double Pct(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var r = new Result
            {
                date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                unity_version = Application.unityVersion,
                git_revision = Environment.GetEnvironmentVariable(GitRevisionVariable) ?? "unknown",
                setup = setup,
                variant = variant,
                ssao = !ssaoSet ? "no SSAO feature" : ssao ? "on" : "off",
                pictured_objects = mixed ? Enumerable.Range(1, N).Count(i => HasPicture((ulong)i)) : 0,
                model_objects = mixed ? Enumerable.Range(1, N).Count(i => HasModel((ulong)i)) : 0,
                render_mode = manual ? "manual (one Camera.Render per frame)" : "automatic (engine, end of frame)",
                device_name = SystemInfo.graphicsDeviceName,
                device_type = SystemInfo.graphicsDeviceType.ToString(),
                device_version = SystemInfo.graphicsDeviceVersion,
                graphics_api = SystemInfo.graphicsDeviceType.ToString(),
                software_renderer = IsSoftwareRenderer(SystemInfo.graphicsDeviceName),
                graphics_multithreaded = SystemInfo.graphicsMultiThreaded,
                processor = SystemInfo.processorType,
                processor_threads = SystemInfo.processorCount,
                system_memory_mb = SystemInfo.systemMemorySize,
                msaa_pipeline_asset = pipeline != null ? pipeline.msaaSampleCount : -1,
                mean_ms = frameMs.Average(), median_ms = Pct(0.5), p95_ms = Pct(0.95), p99_ms = Pct(0.99), max_ms = sorted[sorted.Length - 1],
                frames_over_16_7ms = frameMs.Count(v => v > 1000.0 / 60.0),
                draw_calls = draws / MeasuredFrames, setpass_calls = sets / MeasuredFrames, triangles = tris / MeasuredFrames,
                tick_ms_mean = tickMs.Average(),
                camera_renders_per_frame = (renders - rendersAtStart) / (double)(manual ? MeasuredFrames : MeasuredFrames - 1), // an automatic render of the last frame happens after the loop
                frames_with_wrong_render_count = wrong,
                other_enabled_cameras = Camera.allCameras.Count(c => c != cam),
            };
            var problems = new List<string>();
            if (wrong > 0 || Math.Abs(r.camera_renders_per_frame - 1) > 1e-9)
                problems.Add("the camera did not render exactly once per frame: " + r.camera_renders_per_frame.ToString("F3", CultureInfo.InvariantCulture)
                    + " per frame on average, " + wrong + " frame(s) off");
            if (frameMs.Any(v => v <= 0)) problems.Add("a measured frame has no time");
            r.passed = problems.Count == 0;
            r.failure = string.Join("; ", problems);
            if (extraRendersPerFrame > 0) r.setup += " (deliberate extra renders: " + extraRendersPerFrame + ")";

            string F(double d) => d.ToString("F2", CultureInfo.InvariantCulture);
            var s = new StringBuilder();
            s.AppendLine("Scene performance (R7.3, H1): 10,000 objects on a graphics device");
            s.AppendLine("Date: " + r.date + ", git " + r.git_revision + ", setup " + r.setup + ", render " + r.render_mode);
            s.AppendLine("Hardware: " + r.processor + " (" + r.processor_threads + " threads, " + r.system_memory_mb + " MB RAM)");
            s.AppendLine("Graphics: " + r.device_name + " / " + r.device_version + " (" + r.graphics_api + ", software renderer: " + r.software_renderer + ")");
            s.AppendLine("Unity: " + r.unity_version + ", vsync off, targetFrameRate uncapped");
            s.AppendLine("Scene: " + N + " objects (all six shapes, five materials), ground 512 m, time of day 14; variant " + r.variant
                + "; SSAO " + r.ssao + (mixed ? " (" + r.pictured_objects + " with one of " + BenchmarkAssets.Pictures + " pictures, " + r.model_objects + " models with one of " + BenchmarkAssets.Models + " embedded images)" : ""));
            s.AppendLine("Camera: 70 deg, " + Width + "x" + Height + ", " + Msaa + "x MSAA (pipeline asset " + r.msaa_pipeline_asset + "x), at (0, 12, -90) looking at (0, 1, 10), rendered once per frame (" + r.render_mode + ") to a texture");
            s.AppendLine("Measured: " + MeasuredFrames + " frames after " + WarmUpFrames + " warm-up frames");
            s.AppendLine("Frame time ms: mean " + F(r.mean_ms) + ", median " + F(r.median_ms) + ", p95 " + F(r.p95_ms) + ", p99 " + F(r.p99_ms) + ", max " + F(r.max_ms));
            s.AppendLine("Frames slower than 16.7 ms (60 fps): " + r.frames_over_16_7ms + " of " + MeasuredFrames);
            s.AppendLine("Per frame: draw calls " + F(r.draw_calls) + ", SetPass calls " + F(r.setpass_calls) + ", triangles " + F(r.triangles));
            s.AppendLine("Camera renders per frame: " + r.camera_renders_per_frame.ToString("F3", CultureInfo.InvariantCulture) + " (frames off: " + wrong + ", other enabled cameras: " + r.other_enabled_cameras + ")");
            s.AppendLine("CPU ms per frame (ObjectRegistry.Tick only; the render is not included): mean " + F(r.tick_ms_mean) + ", max " + F(tickMs.Max()));
            s.AppendLine("Result: " + (r.passed ? "ok" : "FAILED: " + r.failure));
            File.WriteAllText(Path.Combine(dir, "summary.txt"), s.ToString());
            File.WriteAllText(Path.Combine(dir, "results.json"), JsonUtility.ToJson(r, true));
            var csv = new StringBuilder("frame,frame_ms,cpu_ms\n");
            for (int k = 0; k < MeasuredFrames; k++)
                csv.Append(k).Append(',').Append(frameMs[k].ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                   .Append(tickMs[k].ToString("F3", CultureInfo.InvariantCulture)).Append('\n');
            File.WriteAllText(Path.Combine(dir, "frames.csv"), csv.ToString());
            Debug.Log("[ScenePerformance]\n" + s);

            reg.Clear();
            env.Clear();
            if (mixed) { TextureAssets.Clear(); MeshAssets.Clear(); }
            AmbientOcclusion.Restore();
            UnityEngine.Object.Destroy(camGo);
            target.Release();
            UnityEngine.Object.Destroy(target);
            UnityEngine.Object.Destroy(root);
            done(r);
        }
    }
}
