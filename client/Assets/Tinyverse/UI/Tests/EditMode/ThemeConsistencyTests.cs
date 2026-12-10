using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.UI.Tests
{
    /// <summary>
    /// Every colour and font size in the UI's stylesheets comes from the theme (Theme.uss :root), so the Linux and
    /// Android apps share one palette and one type scale. A stylesheet that writes a colour or a pixel font size of
    /// its own fails here, except for the few rules that picture content rather than style the UI (listed below).
    /// </summary>
    public sealed class ThemeConsistencyTests
    {
        // Rules that draw what something looks like, not UI chrome: the material previews, the colour picker's
        // cursors over the colours themselves, and the faint accent and world glows behind the front-end screens.
        static readonly string[] PictureSelectors =
        {
            ".tv-material__",
            ".tv-color__sv-cursor",
            ".tv-color__hue-cursor",
            ".tv-screen__glow",
        };

        static readonly Regex Colour = new Regex(@"rgba?\([^)]*\)|#[0-9a-fA-F]{3,8}\b");
        static readonly Regex PixelFontSize = new Regex(@"font-size:\s*[0-9.]+px");

        sealed class Finding
        {
            public string File, Selector, Line;
            public override string ToString() => $"{File}: {Selector} {{ {Line} }}";
        }

        static IEnumerable<string> StyleSheets()
        {
            string root = Path.Combine(Application.dataPath, "Tinyverse");
            return Directory.GetFiles(root, "*.uss", SearchOption.AllDirectories)
                .Where(p => !p.Replace('\\', '/').Contains("/Tests/"))
                .OrderBy(p => p);
        }

        /// <summary>Each declaration outside :root, with the selector of its rule; comments removed.</summary>
        static IEnumerable<Finding> Declarations()
        {
            foreach (string path in StyleSheets())
            {
                string text = Regex.Replace(File.ReadAllText(path), @"/\*.*?\*/", "", RegexOptions.Singleline);
                foreach (Match rule in Regex.Matches(text, @"([^{}]+)\{([^{}]*)\}"))
                {
                    string selector = Regex.Replace(rule.Groups[1].Value, @"\s+", " ").Trim();
                    if (selector == ":root") continue;
                    foreach (string decl in rule.Groups[2].Value.Split(';'))
                    {
                        string line = decl.Trim();
                        if (line.Length > 0)
                            yield return new Finding { File = Path.GetFileName(path), Selector = selector, Line = line };
                    }
                }
            }
        }

        static bool Transparent(string colour) => Regex.IsMatch(colour, @"^rgba\(\s*\d+\s*,\s*\d+\s*,\s*\d+\s*,\s*0(\.0*)?\s*\)$");

        [Test]
        public void TheStyleSheetsAreFound()
        {
            var names = StyleSheets().Select(Path.GetFileName).ToList();
            Assert.That(names, Does.Contain("Theme.uss"));
            Assert.That(names.Count, Is.GreaterThanOrEqualTo(9), string.Join(", ", names));
        }

        [Test]
        public void EveryColourComesFromThePalette()
        {
            var stray = Declarations()
                .Where(d => !PictureSelectors.Any(s => d.Selector.Contains(s)))
                .Where(d => Colour.Matches(d.Line).Cast<Match>().Any(m => !Transparent(m.Value)))
                .Select(d => d.ToString())
                .ToList();
            Assert.That(stray, Is.Empty, "use a --tv- colour from Theme.uss (add one there if the palette lacks it):\n" + string.Join("\n", stray));
        }

        [Test]
        public void EveryFontSizeComesFromTheTypeScale()
        {
            var stray = Declarations()
                .Where(d => PixelFontSize.IsMatch(d.Line))
                .Select(d => d.ToString())
                .ToList();
            Assert.That(stray, Is.Empty, "use a --tv-font- size from Theme.uss:\n" + string.Join("\n", stray));
        }

        [Test]
        public void EveryVariableUsedIsDefined()
        {
            string theme = File.ReadAllText(StyleSheets().First(p => Path.GetFileName(p) == "Theme.uss"));
            var defined = new HashSet<string>(Regex.Matches(theme, @"(--tv-[a-z0-9-]+)\s*:").Cast<Match>().Select(m => m.Groups[1].Value));
            var missing = Declarations()
                .SelectMany(d => Regex.Matches(d.Line, @"var\((--tv-[a-z0-9-]+)").Cast<Match>().Select(m => (d, name: m.Groups[1].Value)))
                .Where(x => !defined.Contains(x.name))
                .Select(x => x.name + " in " + x.d)
                .Distinct()
                .ToList();
            Assert.That(missing, Is.Empty, string.Join("\n", missing));
        }
    }
}
