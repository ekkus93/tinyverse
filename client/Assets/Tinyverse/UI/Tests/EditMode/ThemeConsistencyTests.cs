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

        static readonly int[] Strengths = { 5, 10, 20, 40, 60, 85 };

        static Dictionary<string, string> PaletteVariables()
        {
            string theme = File.ReadAllText(StyleSheets().First(p => Path.GetFileName(p) == "Theme.uss"));
            string root = Regex.Match(theme, @":root\s*\{([^}]*)\}").Groups[1].Value;
            root = Regex.Replace(root, @"/\*.*?\*/", "", RegexOptions.Singleline);
            return Regex.Matches(root, @"(--tv-[a-z0-9-]+)\s*:\s*(rgba?\([^)]*\))").Cast<Match>()
                .ToDictionary(m => m.Groups[1].Value, m => Regex.Replace(m.Groups[2].Value, @"\s+", ""));
        }

        static double ToLinear(double c)
        {
            c /= 255.0;
            return c <= 0.04045 ? c / 12.92 : System.Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        // The alpha that, blended in linear light, makes the colour over the background look as it would
        // mixed in at this strength in sRGB: least squares over the three channels (see Theme.uss).
        static double LinearAlpha(int[] colour, int[] over, double strength)
        {
            double num = 0, den = 0;
            for (int i = 0; i < 3; i++)
            {
                double target = ToLinear(over[i] + strength * (colour[i] - over[i]));
                double c = ToLinear(colour[i]), b = ToLinear(over[i]);
                num += (target - b) * (c - b);
                den += (c - b) * (c - b);
            }
            return num / den;
        }

        [Test]
        public void ThePaletteIsThirteenColoursAtFixedStrengths()
        {
            var vars = PaletteVariables();
            var bases = vars.Where(v => v.Value.StartsWith("rgb(")).ToDictionary(v => v.Key, v => v.Value);
            Assert.That(bases.Keys, Is.EquivalentTo(new[]
            {
                "--tv-ink", "--tv-black", "--tv-white", "--tv-text", "--tv-text-dim", "--tv-text-faint",
                "--tv-blue", "--tv-amber", "--tv-green", "--tv-red", "--tv-purple", "--tv-orange", "--tv-teal",
            }));
            var wrong = new List<string>();
            foreach (var v in vars.Where(v => v.Value.StartsWith("rgba(")))
            {
                // --tv-<colour>-<strength> is the colour at that strength, exactly.
                var m = Regex.Match(v.Key, @"^(--tv-[a-z]+)-(\d+)$");
                if (!m.Success || !bases.TryGetValue(m.Groups[1].Value, out string baseValue))
                {
                    wrong.Add(v.Key + " is not <palette colour>-<strength>");
                    continue;
                }
                int strength = int.Parse(m.Groups[2].Value);
                string rgb = baseValue.Substring(4, baseValue.Length - 5);
                var colour = rgb.Split(',').Select(int.Parse).ToArray();
                var over = m.Groups[1].Value == "--tv-ink" ? new[] { 128, 128, 128 } : new[] { 12, 14, 20 };
                string expected = "rgba(" + rgb + "," + LinearAlpha(colour, over, strength / 100.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ")";
                if (!Strengths.Contains(strength)) wrong.Add(v.Key + ": " + strength + "% is not one of the strengths");
                else if (v.Value != expected) wrong.Add(v.Key + " is " + v.Value + ", not " + expected);
            }
            Assert.That(wrong, Is.Empty, string.Join("\n", wrong));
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
