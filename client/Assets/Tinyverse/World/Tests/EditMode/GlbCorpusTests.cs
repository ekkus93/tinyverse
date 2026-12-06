using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Object = UnityEngine.Object;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Runs every file of the hostile corpus shared with the server (server/crates/tv-server/tests/fixtures/glb/, SPEC
    /// review fixes 2.3) through <see cref="GlbLoader"/> and checks the manifest's expected result. The server's Rust
    /// tests run the same files, so the two validators must agree.
    /// </summary>
    public class GlbCorpusTests
    {
        const string Relative = "server/crates/tv-server/tests/fixtures/glb";

        /// <summary>The corpus folder, found by walking up from the Unity project to the repository root.</summary>
        public static string CorpusDirectory()
        {
            var dir = new DirectoryInfo(UnityEngine.Application.dataPath);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, Relative);
                if (File.Exists(Path.Combine(candidate, "manifest.json"))) return candidate;
                dir = dir.Parent;
            }
            throw new FileNotFoundException("the shared GLB corpus (" + Relative + ") was not found above the project");
        }

        public static List<(string file, string expect, string reason)> Manifest()
        {
            var list = new List<(string, string, string)>();
            var entries = (List<object>)MiniJson.Parse(File.ReadAllText(Path.Combine(CorpusDirectory(), "manifest.json")));
            foreach (Dictionary<string, object> e in entries)
                list.Add(((string)e["file"], (string)e["expect"], e.TryGetValue("reason", out var r) ? (string)r : null));
            return list;
        }

        [Test]
        public void EveryCorpusFileGivesTheManifestResult()
        {
            string dir = CorpusDirectory();
            var manifest = Manifest();
            Assert.GreaterOrEqual(manifest.Count, 60, "the corpus is missing files");
            var wrong = new List<string>();
            foreach (var (file, expect, reason) in manifest)
            {
                var bytes = File.ReadAllBytes(Path.Combine(dir, file));
                var clock = Stopwatch.StartNew();
                var result = GlbLoader.Load(bytes, out string why);
                Assert.Less(clock.ElapsedMilliseconds, 2000, file + " took too long");
                bool admitted = result != null;
                if (result != null) Object.DestroyImmediate(result.Mesh);
                if (admitted != (expect == "admit")) wrong.Add($"{file}: expected {expect}, got {(admitted ? "admit" : "refuse (" + why + ")")}");
                else if (!admitted && reason != null && (why == null || why.IndexOf(reason, System.StringComparison.OrdinalIgnoreCase) < 0))
                    wrong.Add($"{file}: refused with \"{why}\", expected it to mention \"{reason}\"");
            }
            Assert.IsEmpty(wrong, string.Join("\n", wrong));
        }
    }
}
