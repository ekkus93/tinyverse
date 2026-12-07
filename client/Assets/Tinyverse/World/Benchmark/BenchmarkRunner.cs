using System;
using System.Collections;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// Entry point of the benchmark player: with <c>-tv-bench &lt;dir&gt;</c> on the command line, runs
    /// <see cref="SceneBenchmark"/> once the first scene has loaded, writes the results to the folder and quits
    /// (exit code 0 when the run passed, 1 otherwise). Without the flag it does nothing. The player is built
    /// by <c>scripts/bench.sh</c> from a scene that holds nothing else.
    /// </summary>
    public sealed class BenchmarkRunner : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Start()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-tv-bench");
            if (i < 0 || i + 1 >= args.Length) return;
            var go = new GameObject("BenchmarkRunner");
            DontDestroyOnLoad(go);
            go.AddComponent<BenchmarkRunner>().StartCoroutine(Go(args[i + 1]));
        }

        static IEnumerator Go(string dir)
        {
            SceneBenchmark.Result result = null;
            // TINYVERSE_PERF_EXTRA_RENDERS=1 adds a render per frame, to show that the render-count check fails the run.
            int extra = int.TryParse(Environment.GetEnvironmentVariable("TINYVERSE_PERF_EXTRA_RENDERS"), out var x) ? x : 0;
            yield return SceneBenchmark.Run(dir, "player", r => result = r, extra);
            Application.Quit(result != null && result.passed ? 0 : 1);
        }
    }
}
