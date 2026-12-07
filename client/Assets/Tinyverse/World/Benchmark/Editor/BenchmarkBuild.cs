#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Tinyverse.World.BenchmarkEditor
{
    /// <summary>
    /// Builds the benchmark player: a development Linux build of an empty scene (the benchmark creates its own
    /// world from code), so nothing of the application runs beside it. Called by <c>scripts/bench.sh</c> with
    /// <c>-executeMethod Tinyverse.World.BenchmarkEditor.BenchmarkBuild.Build</c>; the output path comes from
    /// <c>TINYVERSE_BENCH_PLAYER</c>. It does not touch the project's scene or build settings.
    /// </summary>
    public static class BenchmarkBuild
    {
        const string ScenePath = "Assets/Tinyverse/World/Benchmark/BenchmarkEmpty.unity";

        public static void Build()
        {
            int code = 1;
            try
            {
                string output = Environment.GetEnvironmentVariable("TINYVERSE_BENCH_PLAYER");
                if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("set TINYVERSE_BENCH_PLAYER to the player's output path");
                output = Path.GetFullPath(output);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(scene, ScenePath);
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = output,
                    target = BuildTarget.StandaloneLinux64,
                    targetGroup = BuildTargetGroup.Standalone,
                    options = BuildOptions.Development,
                });
                Debug.Log("[BenchmarkBuild] " + report.summary.result + ": " + report.summary.outputPath + ", " + report.summary.totalErrors + " errors");
                code = report.summary.result == BuildResult.Succeeded ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                AssetDatabase.DeleteAsset(ScenePath);
            }
            EditorApplication.Exit(code);
        }
    }
}
#endif
