using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Profiling of the 10,000-object scene (G1), measurement only. Builds the scene of <see cref="ScenePerformanceTests"/>
    /// once and runs a list of variants of how it is drawn (one render per frame as the baseline, plus a double-render control, MSAA, shadows, resolution,
    /// renderers on or off), recording per frame the frame time, CPU time of the manual render, render statistics and
    /// <see cref="FrameTimingManager"/> timings. Enabled by <c>TINYVERSE_PERF_DIR</c>; <c>TINYVERSE_PROF_VARIANTS</c>
    /// (comma-separated names, default all) selects variants; <c>TINYVERSE_PROF_MARKERS</c> lists profiler marker names
    /// to sum per frame; <c>TINYVERSE_PROF_DUMP_MARKERS=1</c> writes every available marker name to <c>markers.txt</c>.
    /// Writes <c>profile.csv</c> (one row per variant) and <c>profile_frames_&lt;variant&gt;.csv</c>.
    /// </summary>
    public class ScenePerformanceProfileTests
    {
        const int N = 10000;

        class Variant
        {
            public string Name;
            public bool AutoRender = true;      // the camera renders itself at the end of the frame (what a player does)
            public bool ManualRender;           // plus an explicit Camera.Render call from Update (the double-render control)
            public int Msaa = 4;
            public bool Shadows = true;
            public bool RenderersOn = true;
            public bool CastShadows = true;
            public int Width = 1280, Height = 720;
            public int Warm = 40, Frames = 200;
            // Diagnostics, applied cumulatively in list order (a run that selects a subset sees only its own).
            public bool ProbesOff;              // reflectionProbeUsage Off on every prim
            public bool NoPropertyBlock;        // clears every prim's MaterialPropertyBlock (colours are lost)
            public bool OneMaterial, OneMesh;   // all prims share one material / one mesh (property blocks kept)
            public bool UseTexInBlock;          // as InstancedOnlyBlock plus the non-instanced _UseTex float, as ObjectRegistry.ApplyProperties writes
            public bool InstancedOnlyBlock;     // per-object colour blocks that set only the instanced properties (no _UseTex)
            public bool Homogeneous;            // one mesh and one material for all prims, one shared property block
        }

        static readonly Variant[] All =
        {
            // The baseline is one render per frame, as the player does and as ScenePerformanceTests measures (H1).
            new Variant { Name = "baseline", Warm = 120, Frames = 900 },
            new Variant { Name = "single-manual", AutoRender = false, ManualRender = true },
            // Control only: the harness of R7.3 rendered twice per frame (the camera's own render plus Camera.Render).
            new Variant { Name = "control-double-render", AutoRender = true, ManualRender = true, Warm = 120, Frames = 900 },
            new Variant { Name = "auto-msaa1", Msaa = 1 },
            new Variant { Name = "auto-noshadows", Shadows = false },
            new Variant { Name = "auto-nocast", CastShadows = false },
            new Variant { Name = "auto-noshadows-msaa1", Shadows = false, Msaa = 1 },
            new Variant { Name = "auto-640x360", Width = 640, Height = 360 },
            new Variant { Name = "auto-probes-off", ProbesOff = true },
            new Variant { Name = "auto-one-material", OneMaterial = true },
            new Variant { Name = "auto-one-mesh", OneMesh = true },
            new Variant { Name = "auto-pb-with-usetex", InstancedOnlyBlock = true, UseTexInBlock = true },
            new Variant { Name = "auto-pb-instanced-only", InstancedOnlyBlock = true, Warm = 120, Frames = 900 },
            new Variant { Name = "auto-no-propblock", ProbesOff = true, NoPropertyBlock = true },
            new Variant { Name = "auto-homogeneous", ProbesOff = true, Homogeneous = true },
            new Variant { Name = "auto-renderers-off", RenderersOn = false },
        };

        GameObject root;
        ObjectRegistry reg;
        WorldEnvironment env;
        GameObject camGo;
        RenderTexture target;
        int cameraRenders;
        readonly Dictionary<MeshRenderer, Material> origMat = new Dictionary<MeshRenderer, Material>();
        readonly Dictionary<MeshRenderer, Mesh> origMesh = new Dictionary<MeshRenderer, Mesh>();

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("ProfWorld");
            reg = new ObjectRegistry(root.transform);
        }

        [TearDown]
        public void TearDown()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            reg?.Clear();
            env?.Clear();
            env = null;
            if (camGo != null) UnityEngine.Object.Destroy(camGo);
            if (target != null) { target.Release(); UnityEngine.Object.Destroy(target); target = null; }
            if (root != null) UnityEngine.Object.Destroy(root);
        }

        void OnBeginCamera(ScriptableRenderContext ctx, Camera c) { if (c == camGo.GetComponent<Camera>()) cameraRenders++; }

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

#if UNITY_EDITOR
        // Aggregates the profiler's hierarchy of every thread over the recorded frames and writes the heaviest markers.
        static void DumpHierarchy(string path, string variant)
        {
            int first = UnityEditorInternal.ProfilerDriver.firstFrameIndex, last = UnityEditorInternal.ProfilerDriver.lastFrameIndex;
            var sb = new StringBuilder();
            sb.AppendLine("variant " + variant + ", frames " + first + ".." + last);
            for (int thread = 0; thread < 64; thread++)
            {
                var acc = new Dictionary<string, double[]>(); // total ms, self ms, calls
                string tname = null;
                int frames = 0;
                for (int fr = first; fr <= last; fr++)
                {
                    using (var view = UnityEditorInternal.ProfilerDriver.GetHierarchyFrameDataView(fr, thread,
                        UnityEditor.Profiling.HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName, UnityEditor.Profiling.HierarchyFrameDataView.columnTotalTime, false))
                    {
                        if (view == null || !view.valid) continue;
                        tname = view.threadName;
                        frames++;
                        var stack = new Stack<(int id, string path, int depth)>();
                        stack.Push((view.GetRootItemID(), "", 0));
                        var kids = new List<int>();
                        while (stack.Count > 0)
                        {
                            var (id, p, d) = stack.Pop();
                            kids.Clear();
                            view.GetItemChildren(id, kids);
                            foreach (var c in kids)
                            {
                                string name = view.GetItemName(c);
                                string cp = d < 11 ? p + "/" + name : p;
                                string key = d < 11 ? cp : "(deep) " + name;
                                if (!acc.TryGetValue(key, out var a)) acc[key] = a = new double[3];
                                a[0] += view.GetItemColumnDataAsFloat(c, UnityEditor.Profiling.HierarchyFrameDataView.columnTotalTime);
                                a[1] += view.GetItemColumnDataAsFloat(c, UnityEditor.Profiling.HierarchyFrameDataView.columnSelfTime);
                                a[2] += view.GetItemColumnDataAsFloat(c, UnityEditor.Profiling.HierarchyFrameDataView.columnCalls);
                                stack.Push((c, cp, d + 1));
                            }
                        }
                    }
                }
                if (frames == 0 || tname == null) continue;
                sb.AppendLine().AppendLine("== thread " + thread + " '" + tname + "' (" + frames + " frames), per-frame ms: total / self / calls");
                foreach (var kv in acc.OrderByDescending(x => x.Value[1]).Take(25))
                    sb.AppendLine("  self " + (kv.Value[1] / frames).ToString("F2", CultureInfo.InvariantCulture) + "  total " + (kv.Value[0] / frames).ToString("F2", CultureInfo.InvariantCulture)
                        + "  calls " + (kv.Value[2] / frames).ToString("F0", CultureInfo.InvariantCulture) + "  " + kv.Key);
                sb.AppendLine("  -- tree, depth <= 10, total > 0.15 ms");
                foreach (var kv in acc.Where(x => !x.Key.StartsWith("(deep)") && x.Key.Count(ch => ch == '/') <= 10 && x.Value[0] / frames > 0.15).OrderBy(x => x.Key, StringComparer.Ordinal))
                    sb.AppendLine("  total " + (kv.Value[0] / frames).ToString("F2", CultureInfo.InvariantCulture) + "  self " + (kv.Value[1] / frames).ToString("F2", CultureInfo.InvariantCulture)
                        + "  calls " + (kv.Value[2] / frames).ToString("F0", CultureInfo.InvariantCulture) + "  " + kv.Key);
            }
            File.AppendAllText(path, sb.ToString() + "\n");
        }
#endif

        [UnityTest, Timeout(3600000)]
        public IEnumerator ProfileTenThousandObjects()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_PERF_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_PERF_DIR to record");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Directory.CreateDirectory(dir);

            if (Environment.GetEnvironmentVariable("TINYVERSE_PROF_DUMP_MARKERS") == "1")
            {
                var handles = new List<ProfilerRecorderHandle>();
                ProfilerRecorderHandle.GetAvailable(handles);
                File.WriteAllLines(Path.Combine(dir, "markers.txt"),
                    handles.Select(ProfilerRecorderHandle.GetDescription).Select(d => d.Category.Name + "\t" + d.Name + "\t" + d.UnitType).OrderBy(x => x));
            }

            var wanted = (Environment.GetEnvironmentVariable("TINYVERSE_PROF_VARIANTS") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var variants = All.Where(v => wanted.Length == 0 || wanted.Contains(v.Name)).ToArray();
            int topFrames = int.TryParse(Environment.GetEnvironmentVariable("TINYVERSE_PROF_TOP"), out var tf) ? tf : 0;
            var markerNames = (Environment.GetEnvironmentVariable("TINYVERSE_PROF_MARKERS") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);

            env = new WorldEnvironment(root.transform);
            env.Apply(new EnvironmentSettings { GroundSize = 512, TimeOfDay = 14, BoundsMin = new Vector3(-256, 0, -256), BoundsMax = new Vector3(256, 128, 256) });
            for (int i = 0; i < N; i++)
            {
                var pos = new Vector3((i % 100) * 2.5f - 125f, 1f + (i / 5000), (i / 100 % 50) * 2.5f - 62f);
                reg.Upsert(Prim((ulong)i + 1, pos, (PrimShape)(i % 6)));
            }
            Assert.That(reg.Count, Is.EqualTo(N));

            camGo = new GameObject("ProfCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 70f;
            cam.farClipPlane = 600f;
            camGo.transform.position = new Vector3(0f, 12f, -90f);
            camGo.transform.LookAt(new Vector3(0f, 1f, 10f));
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;

            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            var groundRenderers = renderers.Where(r => !r.gameObject.name.StartsWith("Prim ")).ToArray();
            Debug.Log("[Profile] renderers " + renderers.Length + " (non-prim " + groundRenderers.Length + "), device " + SystemInfo.graphicsDeviceName
                + " / " + SystemInfo.graphicsDeviceVersion + " type " + SystemInfo.graphicsDeviceType + " multithreaded " + SystemInfo.graphicsMultiThreaded
                + " frameTiming " + FrameTimingManager.IsFeatureEnabled() + " quality " + QualitySettings.names[QualitySettings.GetQualityLevel()]
                + " rp " + (GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "none"));

            int savedVSync = QualitySettings.vSyncCount, savedTarget = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            var failures = new List<string>();
            var summary = new StringBuilder("variant,frames,renders_per_frame,mean_ms,median_ms,p95_ms,p99_ms,max_ms,fps,slow_16.7,cpu_manual_mean_ms,draw_calls,batches,setpass,triangles,vertices,shadow_casters,main_thread_ms,render_thread_ms,ft_cpu_ms,ft_cpu_main_ms,ft_cpu_render_ms,ft_gpu_ms");
            foreach (var m in markerNames) summary.Append(',').Append(m.Replace(',', ';'));
            summary.Append('\n');
            try
            {
                foreach (var v in variants)
                {
                    // configure
                    if (target != null) { target.Release(); UnityEngine.Object.Destroy(target); }
                    target = new RenderTexture(v.Width, v.Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = v.Msaa };
                    cam.targetTexture = target;
                    cam.enabled = v.AutoRender;
                    if (env.Sun != null) env.Sun.shadows = v.Shadows ? LightShadows.Soft : LightShadows.None;
                    foreach (var r in renderers)
                    {
                        if (r == null) continue;
                        bool prim = r.gameObject.name.StartsWith("Prim ");
                        r.enabled = v.RenderersOn || !prim;
                        if (prim) r.shadowCastingMode = v.CastShadows && r.sharedMaterial != null && r.sharedMaterial.name != "PrimGlass" ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    }

                    var mpb = new MaterialPropertyBlock();
                    foreach (var r in renderers)
                    {
                        if (r == null || !r.gameObject.name.StartsWith("Prim ")) continue;
                        if (!origMat.ContainsKey(r)) { origMat[r] = r.sharedMaterial; origMesh[r] = r.GetComponent<MeshFilter>().sharedMesh; }
                        r.sharedMaterial = v.OneMaterial || v.Homogeneous ? PrimMaterials.Get(PrimMaterial.Matte) : origMat[r];
                        r.GetComponent<MeshFilter>().sharedMesh = v.OneMesh || v.Homogeneous ? PrimMeshes.Get(PrimShape.Box) : origMesh[r];
                        if (v.ProbesOff) r.reflectionProbeUsage = ReflectionProbeUsage.Off;
                        if (v.NoPropertyBlock) r.SetPropertyBlock(null);
                        if (v.InstancedOnlyBlock)
                        {
                            ulong id = ulong.Parse(r.gameObject.name.Substring(5));
                            mpb.Clear();
                            mpb.SetVector(PrimMaterials.ColorId, PrimMaterials.ToShaderColor(Prim(id, Vector3.zero, PrimShape.Box).Color));
                            mpb.SetFloat(PrimMaterials.HighlightId, 0f);
                            if (v.UseTexInBlock) mpb.SetFloat("_UseTex", 0f);
                            r.SetPropertyBlock(mpb);
                        }
                        if (v.Homogeneous)
                        {
                            mpb.Clear();
                            mpb.SetVector(PrimMaterials.ColorId, Vector4.one);
                            mpb.SetFloat(PrimMaterials.HighlightId, 0f);
                            r.SetPropertyBlock(mpb);
                        }
                    }

                    var rec = new Dictionary<string, ProfilerRecorder>();
                    ProfilerRecorder Start(ProfilerCategory c, string n)
                    {
                        var pr = ProfilerRecorder.StartNew(c, n, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);
                        rec[c.Name + "/" + n] = pr;
                        return pr;
                    }
                    var rDraw = Start(ProfilerCategory.Render, "Draw Calls Count");
                    var rBatch = Start(ProfilerCategory.Render, "Batches Count");
                    var rSet = Start(ProfilerCategory.Render, "SetPass Calls Count");
                    var rTri = Start(ProfilerCategory.Render, "Triangles Count");
                    var rVert = Start(ProfilerCategory.Render, "Vertices Count");
                    var rShadow = Start(ProfilerCategory.Render, "Shadow Casters Count");
                    var rMain = Start(ProfilerCategory.Internal, "Main Thread");
                    var rRender = Start(ProfilerCategory.Internal, "Render Thread");
                    var rMarkers = markerNames.Select(n => ProfilerRecorder.StartNew(ProfilerCategory.Internal, n, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame)).ToArray();
                    var rMarkersR = markerNames.Select(n => ProfilerRecorder.StartNew(ProfilerCategory.Render, n, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame)).ToArray();
                    var rMarkersS = markerNames.Select(n => ProfilerRecorder.StartNew(ProfilerCategory.Scripts, n, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame)).ToArray();

                    var ft = new FrameTiming[1];
                    int total = v.Warm + v.Frames;
                    var frameMs = new double[v.Frames];
                    var cpuManual = new double[v.Frames];
                    var stats = new double[v.Frames, 8];
                    var ftv = new double[v.Frames, 4];
                    var mk = new double[v.Frames, markerNames.Length];
                    int rendersAtStart = 0;
                    string rawPath = null;
                    for (int f = 0; f < total; f++)
                    {
                        yield return null;
                        if (f == v.Warm) rendersAtStart = cameraRenders;
#if UNITY_EDITOR
                        if (topFrames > 0 && f == v.Warm)
                        {
                            rawPath = Path.Combine(dir, "capture_" + v.Name + ".raw");
                            UnityEngine.Profiling.Profiler.logFile = rawPath;
                            UnityEngine.Profiling.Profiler.enableBinaryLog = true;
                            UnityEngine.Profiling.Profiler.enabled = true;
                        }
                        if (topFrames > 0 && f == v.Warm + topFrames)
                        {
                            UnityEngine.Profiling.Profiler.enabled = false;
                            UnityEngine.Profiling.Profiler.enableBinaryLog = false;
                            UnityEngine.Profiling.Profiler.logFile = "";
                            UnityEditorInternal.ProfilerDriver.ClearAllFrames();
                            UnityEditorInternal.ProfilerDriver.LoadProfile(rawPath, false);
                            DumpHierarchy(Path.Combine(dir, "hierarchy.txt"), v.Name);
                        }
#endif
                        FrameTimingManager.CaptureFrameTimings();
                        uint got = FrameTimingManager.GetLatestTimings(1, ft);
                        double manualMs = 0;
                        if (v.ManualRender)
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            reg.Tick(Time.deltaTime);
                            cam.Render();
                            sw.Stop();
                            manualMs = sw.Elapsed.TotalMilliseconds;
                        }
                        if (f >= v.Warm)
                        {
                            int k = f - v.Warm;
                            frameMs[k] = Time.unscaledDeltaTime * 1000.0;
                            cpuManual[k] = manualMs;
                            stats[k, 0] = rDraw.LastValue; stats[k, 1] = rBatch.LastValue; stats[k, 2] = rSet.LastValue;
                            stats[k, 3] = rTri.LastValue; stats[k, 4] = rVert.LastValue; stats[k, 5] = rShadow.LastValue;
                            stats[k, 6] = rMain.LastValue / 1e6; stats[k, 7] = rRender.LastValue / 1e6;
                            if (got > 0) { ftv[k, 0] = ft[0].cpuFrameTime; ftv[k, 1] = ft[0].cpuMainThreadFrameTime; ftv[k, 2] = ft[0].cpuRenderThreadFrameTime; ftv[k, 3] = ft[0].gpuFrameTime; }
                            for (int m = 0; m < markerNames.Length; m++)
                                mk[k, m] = Math.Max(rMarkers[m].Valid ? rMarkers[m].LastValue : 0, Math.Max(rMarkersR[m].Valid ? rMarkersR[m].LastValue : 0, rMarkersS[m].Valid ? rMarkersS[m].LastValue : 0)) / 1e6;
                        }
                    }
                    double rpf = (cameraRenders - rendersAtStart) / (double)(v.Frames - 1); // the last frame's render is not counted yet
                    foreach (var pr in rec.Values) pr.Dispose();
                    foreach (var pr in rMarkers) pr.Dispose();
                    foreach (var pr in rMarkersR) pr.Dispose();
                    foreach (var pr in rMarkersS) pr.Dispose();

                    var sorted = frameMs.OrderBy(x => x).ToArray();
                    double Pct(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
                    double Mean(int col) { double s = 0; for (int k = 0; k < v.Frames; k++) s += stats[k, col]; return s / v.Frames; }
                    double FtMean(int col) { double s = 0; for (int k = 0; k < v.Frames; k++) s += ftv[k, col]; return s / v.Frames; }
                    string F(double d) => d.ToString("F2", CultureInfo.InvariantCulture);
                    double mean = frameMs.Average();
                    summary.Append(v.Name).Append(',').Append(v.Frames).Append(',').Append(F(rpf)).Append(',').Append(F(mean)).Append(',').Append(F(Pct(0.5))).Append(',')
                        .Append(F(Pct(0.95))).Append(',').Append(F(Pct(0.99))).Append(',').Append(F(sorted[sorted.Length - 1])).Append(',').Append(F(1000.0 / mean)).Append(',')
                        .Append(frameMs.Count(x => x > 1000.0 / 60.0)).Append(',').Append(F(cpuManual.Average()));
                    for (int c = 0; c < 8; c++) summary.Append(',').Append(F(Mean(c)));
                    for (int c = 0; c < 4; c++) summary.Append(',').Append(F(FtMean(c)));
                    for (int m = 0; m < markerNames.Length; m++) { double s = 0; for (int k = 0; k < v.Frames; k++) s += mk[k, m]; summary.Append(',').Append(F(s / v.Frames)); }
                    summary.Append('\n');
                    File.WriteAllText(Path.Combine(dir, "profile.csv"), summary.ToString());

                    var csv = new StringBuilder("frame,frame_ms,cpu_manual_ms,draw_calls,batches,setpass,triangles,vertices,shadow_casters,main_thread_ms,render_thread_ms,ft_cpu,ft_cpu_main,ft_cpu_render,ft_gpu\n");
                    for (int k = 0; k < v.Frames; k++)
                    {
                        csv.Append(k).Append(',').Append(F(frameMs[k])).Append(',').Append(F(cpuManual[k]));
                        for (int c = 0; c < 8; c++) csv.Append(',').Append(F(stats[k, c]));
                        for (int c = 0; c < 4; c++) csv.Append(',').Append(F(ftv[k, c]));
                        csv.Append('\n');
                    }
                    File.WriteAllText(Path.Combine(dir, "profile_frames_" + v.Name + ".csv"), csv.ToString());
                    int expected = (v.AutoRender ? 1 : 0) + (v.ManualRender ? 1 : 0);
                    if (Math.Abs(rpf - expected) > 0.01) failures.Add(v.Name + ": " + F(rpf) + " camera renders per frame, expected " + expected);
                    Debug.Log("[Profile] " + v.Name + " mean " + F(mean) + " ms, renders/frame " + F(rpf));
                }
            }
            finally
            {
                QualitySettings.vSyncCount = savedVSync;
                Application.targetFrameRate = savedTarget;
            }
            Assert.That(failures, Is.Empty, "camera renders per frame");
        }
    }
}
