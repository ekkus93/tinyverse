using System;
using System.Globalization;
using System.Text;

namespace Tinyverse.UI
{
    /// <summary>Text arithmetic for the code editor: sizes, lines and edits. Pure, so it is tested in EditMode.</summary>
    public static class ScriptText
    {
        /// <summary>The script size limit the server uses unless it says otherwise (SPEC 14.5).</summary>
        public const int DefaultMaxBytes = 16 * 1024;

        /// <summary>What the Tab key inserts.</summary>
        public const string Indent = "  ";

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>The size of the text as the server counts it: UTF-8 bytes.</summary>
        public static int ByteCount(string text) => string.IsNullOrEmpty(text) ? 0 : Utf8.GetByteCount(text);

        /// <summary>"812 B", "3.4 KB", "16 KB".</summary>
        public static string FormatBytes(int bytes)
        {
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            float kb = bytes / 1024f;
            string s = kb >= 10f || Math.Abs(kb - Math.Round(kb)) < 0.05f
                ? Math.Round(kb).ToString("0", CultureInfo.InvariantCulture)
                : kb.ToString("0.0", CultureInfo.InvariantCulture);
            return s + " KB";
        }

        /// <summary>"3.4 KB of 16 KB".</summary>
        public static string FormatSize(int bytes, int maxBytes) => FormatBytes(bytes) + " of " + FormatBytes(maxBytes);

        /// <summary>Number of lines (an empty text has one).</summary>
        public static int LineCount(string text)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            int n = 1;
            foreach (char c in text) if (c == '\n') n++;
            return n;
        }

        /// <summary>The 1-based line that a character index falls on.</summary>
        public static int LineOfIndex(string text, int index)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            index = Math.Max(0, Math.Min(index, text.Length));
            int line = 1;
            for (int i = 0; i < index; i++) if (text[i] == '\n') line++;
            return line;
        }

        /// <summary>The 0-based column of a character index within its line.</summary>
        public static int ColumnOfIndex(string text, int index)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            index = Math.Max(0, Math.Min(index, text.Length));
            int start = text.LastIndexOf('\n', Math.Max(0, index - 1));
            if (index == 0 || start < 0) return index;
            return index - start - 1;
        }

        /// <summary>The character index where a 1-based line starts; clamped to the first and last lines.</summary>
        public static int IndexOfLine(string text, int line)
        {
            if (string.IsNullOrEmpty(text) || line <= 1) return 0;
            int current = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\n') continue;
                if (++current == line) return i + 1;
            }
            // Past the end: the start of the last line.
            int last = text.LastIndexOf('\n');
            return last < 0 ? 0 : last + 1;
        }

        /// <summary>The character index where a 1-based line ends (before its newline).</summary>
        public static int EndOfLine(string text, int line)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int start = IndexOfLine(text, line);
            int nl = text.IndexOf('\n', start);
            return nl < 0 ? text.Length : nl;
        }

        /// <summary>"1\n2\n…\n<paramref name="lines"/>" for the gutter.</summary>
        public static string LineNumbers(int lines)
        {
            var sb = new StringBuilder(lines * 3);
            for (int i = 1; i <= Math.Max(1, lines); i++)
            {
                if (i > 1) sb.Append('\n');
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>Replaces the selection [a, b) (in either order) with <paramref name="insert"/>; returns the new text and caret.</summary>
        public static string Replace(string text, int a, int b, string insert, out int caret)
        {
            text ??= "";
            insert ??= "";
            int start = Math.Max(0, Math.Min(Math.Min(a, b), text.Length));
            int end = Math.Max(0, Math.Min(Math.Max(a, b), text.Length));
            caret = start + insert.Length;
            return text.Substring(0, start) + insert + text.Substring(end);
        }

        /// <summary>Line endings as the editor keeps them: CRLF and a lone CR become LF, so lines match the gutter.</summary>
        public static string Normalise(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.IndexOf('\r') < 0) return text;
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }
    }
}
