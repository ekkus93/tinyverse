# Frame-time benchmark

One documented command measures how fast the client draws the 10,000-object scene
(G1 in `TODO_REVIEW_FOLLOWUP.md`, H1 and H2 in `TODO_FOLLOWUP_FINDINGS.md`):

    scripts/bench.sh --runs 3

## The qualifying setup

- A **development Linux player** built from an empty scene by
  `client/Assets/Tinyverse/World/Benchmark/Editor/BenchmarkBuild.cs`. The benchmark creates its world
  from code (`World/Benchmark/SceneBenchmark.cs`), so nothing of the application runs beside it, and the
  project's scene and settings are untouched. A development build is needed for the draw-call counters.
- Run with `-batchmode -force-vulkan` on the **AMD GPU** (RADV, Renoir) with the RDP display `:10`
  (`DISPLAY` and `XAUTHORITY` default to it).
- Scene: 10,000 objects (six shapes, five materials), ground 512 m. View: 1280x720 render texture, 4x MSAA,
  70 degree camera at (0, 12, -90) looking at (0, 1, 10), vsync off, frame rate uncapped. 120 warm-up and 900
  measured frames.
- The camera is rendered **exactly once per frame**. The count is taken from
  `RenderPipelineManager.beginCameraRendering` for the benchmark camera; a run in which any measured frame did
  not render exactly once fails, and `bench.sh` then prints no verdict. (`TINYVERSE_PERF_EXTRA_RENDERS=1` adds a
  render per frame to show this: the run reports 2.000 renders per frame and fails.)

### Why a player, why batch mode, why a manual render

- A player is what users run; the editor adds its own overhead (scene and game views, profiler hooks).
- A windowed player cannot present on the RDP display: Vulkan reports "No DRI3 support detected" and the X
  connection dies, and OpenGL there is llvmpipe (software). The console display `:0` used for R7.3 no longer
  exists after a reboot. In `-batchmode` the player creates the GPU device but has no window, so it renders no
  camera by itself. The benchmark therefore disables its camera and makes one `Camera.Render` per frame in that
  mode (recorded as `render_mode`). With a window, or in the editor's play mode, the camera stays enabled and
  the engine renders it once at the end of the frame, as in the game (`TINYVERSE_PERF_RENDER=auto|manual`
  overrides). The draw submission, which is what limits the frame (CPU-bound, G1), is the same code either way;
  the render is not timed separately, so the figure is the whole frame.
- The same benchmark runs in the editor: `ScenePerformanceTests` (PlayMode) calls it with the camera
  rendered automatically. Use that when a player build is not possible; the editor must then use Vulkan as well
  (`-force-vulkan`, not `-nographics`), on a display where that works.

## Variants and switches

- `scripts/bench.sh --variant mixed` runs the same scene with 10% of the objects (every tenth id) carrying one of six
  generated pictures and 5% (ids 7 mod 20) a generated cube model with its own embedded image (one of four), so a scene
  rich in pictures is measured too (`World/Benchmark/BenchmarkAssets.cs`). `results.json` and the run line carry the
  variant; `plain` is the default and the figure all earlier results are compared with.
- Ambient occlusion is off in the benchmark, as it is in the client by default (`AmbientOcclusion.SetEnabled`).
  `TINYVERSE_BENCH_SSAO=1` switches it on to measure its cost; `results.json` records `ssao`.
- Every run writes `picture.png`, one render of the benchmark view after the measurement, to compare a rendering change
  by pixels. Profiling by markers is done in the editor with `ScenePerformanceProfileTests`
  (`TINYVERSE_PERF_DIR=... TINYVERSE_PROF_VARIANTS=baseline TINYVERSE_PROF_TOP=300`); its `hierarchy.txt` lists the
  render-graph passes. (The Unity profiler cannot record from the batch-mode player: it crashes taking a screenshot.)

## On a phone

The benchmark player is Linux only. On Android the same view is measured in the app itself: build a development APK
(`TINYVERSE_ANDROID_DEVELOPMENT=1 scripts/package-android.sh`), start it with
`adb shell "am start -n net.tinyverse.app/com.unity3d.player.UnityPlayerGameActivity -e tinyverse '--benchmark-view 75'"`
(add `-e unity -force-gles30` for GLES3), and join a world holding the benchmark layout. Once the world has arrived the
camera holds the benchmark's pose for that many seconds with the UI hidden, and the log line
`[Bootstrap] benchmark view on …` gives the API, resolution, quality level, render scale and MSAA. Count presented
frames with `dumpsys SurfaceFlinger --timestats` meanwhile. Release builds ignore the option.

## Quiet machine

`bench.sh` refuses to start (exit 3) when another Unity editor or player or a cargo/rustc process is running
(it lists them; its own process tree is excluded) unless `--force` is given, which marks the result
"quiet: NO (forced)". It also refuses when the 1-minute load average is above `BENCH_MAX_LOAD` (default 2.0),
whatever causes it: a Chromium build or another project's test suite biases the numbers as much as cargo does.
It prints processes using more than half a core and writes the load average before and after each run to
`load.txt`. A forced or loaded run is not a verdict; repeat it on a quiet machine.

## Software renderers

When the device name matches llvmpipe, softpipe, lavapipe, SwiftShader or "Software" (or the run reports
`software_renderer`), `bench.sh` prints "no verdict" and exits 1. OpenGL on the RDP display is llvmpipe; its
times say nothing about the game.

## What is recorded

Per run, in `tmp/bench/<date>-<revision>/run<k>/`: `summary.txt` (human), `results.json` (machine-readable: mean,
median, p95, p99, max, frames over 16.7 ms, draw calls, SetPass calls, triangles, camera renders per frame,
frames with a wrong render count, Unity version, device name/type/version, graphics API, resolution, MSAA of the
render texture and of the pipeline asset, warm-up and sample counts, git revision, setup, render mode, CPU and
memory), `frames.csv` (frame time and `ObjectRegistry.Tick` time per frame), `load.txt`, `player.log`.
`bench.sh` prints one line per run and, for several runs, the spread of the means. The revision is
`<hash>-dirty` when `client/` has uncommitted changes.

## Reading the results

- The 60 fps criterion: mean and p95 under 16.7 ms and no more than a few of the 900 frames over it.
- Draw calls and SetPass calls say how well the scene batches; at about 8,100 draw calls the frame is
  CPU-bound in draw submission (G1), so the frame time follows the CPU, not the GPU.
- Compare runs only with the same device, API, setup and a similar load. Runs on one machine differ by a few
  percent; the spread line shows by how much.
- R7.3's 464.83 ms was measured with **two renders per frame** (the camera's own render plus `Camera.Render`)
  in the editor on the console display, so it must not be compared with these numbers; the two-render
  figure is also kept as the `control-double-render` variant of `ScenePerformanceProfileTests`.
- `ScenePerformanceProfileTests` (G1's variants, `TINYVERSE_PERF_DIR`, `TINYVERSE_PROF_VARIANTS`) is for
  finding where the time goes in the editor; its `baseline` variant is the single render. It checks the render
  count of every variant too.
