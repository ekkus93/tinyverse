using NUnit.Framework;

namespace Tinyverse.UI.Tests
{
    public class ScriptTextTests
    {
        [Test]
        public void ByteCountIsUtf8()
        {
            Assert.That(ScriptText.ByteCount(null), Is.EqualTo(0));
            Assert.That(ScriptText.ByteCount(""), Is.EqualTo(0));
            Assert.That(ScriptText.ByteCount("abc"), Is.EqualTo(3));
            Assert.That(ScriptText.ByteCount("é"), Is.EqualTo(2));
            Assert.That(ScriptText.ByteCount("€"), Is.EqualTo(3));
            Assert.That(ScriptText.ByteCount("\U0001F600"), Is.EqualTo(4), "a surrogate pair is one 4-byte character");
            Assert.That(ScriptText.ByteCount("a\nb"), Is.EqualTo(3));
            Assert.That(ScriptText.DefaultMaxBytes, Is.EqualTo(16384));
        }

        [Test]
        public void FormatsSizes()
        {
            Assert.That(ScriptText.FormatBytes(0), Is.EqualTo("0 B"));
            Assert.That(ScriptText.FormatBytes(1023), Is.EqualTo("1023 B"));
            Assert.That(ScriptText.FormatBytes(1024), Is.EqualTo("1 KB"));
            Assert.That(ScriptText.FormatBytes(3482), Is.EqualTo("3.4 KB"));
            Assert.That(ScriptText.FormatBytes(16384), Is.EqualTo("16 KB"));
            Assert.That(ScriptText.FormatBytes(16385), Is.EqualTo("16 KB"));
            Assert.That(ScriptText.FormatSize(812, 16384), Is.EqualTo("812 B of 16 KB"));
        }

        [Test]
        public void LinesAndColumns()
        {
            const string t = "ab\ncd\n\nefg";
            Assert.That(ScriptText.LineCount(""), Is.EqualTo(1));
            Assert.That(ScriptText.LineCount(t), Is.EqualTo(4));
            Assert.That(ScriptText.LineCount("x\n"), Is.EqualTo(2), "a trailing newline starts a line");

            Assert.That(ScriptText.LineOfIndex(t, 0), Is.EqualTo(1));
            Assert.That(ScriptText.LineOfIndex(t, 2), Is.EqualTo(1), "on the newline");
            Assert.That(ScriptText.LineOfIndex(t, 3), Is.EqualTo(2));
            Assert.That(ScriptText.LineOfIndex(t, 6), Is.EqualTo(3));
            Assert.That(ScriptText.LineOfIndex(t, 99), Is.EqualTo(4), "clamped");

            Assert.That(ScriptText.ColumnOfIndex(t, 0), Is.EqualTo(0));
            Assert.That(ScriptText.ColumnOfIndex(t, 2), Is.EqualTo(2));
            Assert.That(ScriptText.ColumnOfIndex(t, 3), Is.EqualTo(0));
            Assert.That(ScriptText.ColumnOfIndex(t, 4), Is.EqualTo(1));
            Assert.That(ScriptText.ColumnOfIndex(t, 6), Is.EqualTo(0), "an empty line");
            Assert.That(ScriptText.ColumnOfIndex(t, t.Length), Is.EqualTo(3));

            Assert.That(ScriptText.IndexOfLine(t, 1), Is.EqualTo(0));
            Assert.That(ScriptText.IndexOfLine(t, 2), Is.EqualTo(3));
            Assert.That(ScriptText.IndexOfLine(t, 3), Is.EqualTo(6));
            Assert.That(ScriptText.IndexOfLine(t, 4), Is.EqualTo(7));
            Assert.That(ScriptText.IndexOfLine(t, 40), Is.EqualTo(7), "past the end: the last line");
            Assert.That(ScriptText.IndexOfLine(t, 0), Is.EqualTo(0));
            Assert.That(ScriptText.EndOfLine(t, 2), Is.EqualTo(5));
            Assert.That(ScriptText.EndOfLine(t, 4), Is.EqualTo(t.Length));

            for (int line = 1; line <= 4; line++)
                Assert.That(ScriptText.LineOfIndex(t, ScriptText.IndexOfLine(t, line)), Is.EqualTo(line), "round trip " + line);
        }

        [Test]
        public void GutterNumbers()
        {
            Assert.That(ScriptText.LineNumbers(1), Is.EqualTo("1"));
            Assert.That(ScriptText.LineNumbers(3), Is.EqualTo("1\n2\n3"));
            Assert.That(ScriptText.LineNumbers(0), Is.EqualTo("1"));
        }

        [Test]
        public void ReplaceSelection()
        {
            Assert.That(ScriptText.Replace("abcd", 1, 1, "  ", out int c), Is.EqualTo("a  bcd"));
            Assert.That(c, Is.EqualTo(3));
            Assert.That(ScriptText.Replace("abcd", 3, 1, "X", out c), Is.EqualTo("aXd"), "selection either way round");
            Assert.That(c, Is.EqualTo(2));
            Assert.That(ScriptText.Replace(null, 5, 9, "x", out c), Is.EqualTo("x"));
            Assert.That(c, Is.EqualTo(1));
        }

        [Test]
        public void NormalisesLineEndingsOnly()
        {
            Assert.That(ScriptText.Normalise("a\r\nb\rc\n"), Is.EqualTo("a\nb\nc\n"));
            Assert.That(ScriptText.Normalise("s = \"\ta\""), Is.EqualTo("s = \"\ta\""), "tabs are left alone (they may be in strings)");
            Assert.That(ScriptText.Normalise(null), Is.EqualTo(""));
        }

        [Test]
        public void SnippetsUseTheScriptApi()
        {
            Assert.That(ScriptSnippets.All.Count, Is.InRange(2, 3));
            foreach (var s in ScriptSnippets.All)
            {
                Assert.That(s.Title, Is.Not.Empty);
                Assert.That(s.Source, Does.Contain("function on_"), s.Title + " defines an event");
                Assert.That(ScriptText.ByteCount(s.Source), Is.LessThan(ScriptText.DefaultMaxBytes));
                Assert.That(s.Source, Does.Not.Contain("\t").And.Not.Contain("\r"));
                // Balanced blocks: every function/if has an end (a cheap check that the snippet is not cut off).
                int opens = Count(s.Source, "function ") + Count(s.Source, " then\n");
                Assert.That(Count(s.Source, "end\n"), Is.EqualTo(opens), s.Title + " blocks are closed");
                foreach (var forbidden in new[] { "io.", "os.", "require", "load(" })
                    Assert.That(s.Source, Does.Not.Contain(forbidden));
            }
            Assert.That(ScriptSnippets.Reference, Does.Contain("on_touch(who)").And.Contain("self:set_text").And.Contain("store.get"));
        }

        static int Count(string s, string what)
        {
            int n = 0;
            for (int i = s.IndexOf(what, System.StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + what.Length, System.StringComparison.Ordinal)) n++;
            return n;
        }
    }
}
