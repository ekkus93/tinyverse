using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Tinyverse.World
{
    /// <summary>
    /// A small JSON reader for the header of a GLB file (SPEC 22). Objects become <c>Dictionary&lt;string, object&gt;</c>,
    /// arrays <c>List&lt;object&gt;</c>, numbers <c>double</c>, and the rest string, bool or null. Throws on bad input.
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string text)
        {
            int at = 0;
            if (text == null) throw new FormatException("missing JSON");
            object value = ReadValue(text, ref at, 0);
            SkipSpace(text, ref at);
            if (at != text.Length) throw new FormatException("trailing text after the JSON value");
            return value;
        }

        static void SkipSpace(string s, ref int at)
        {
            while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
        }

        static object ReadValue(string s, ref int at, int depth)
        {
            if (depth > 64) throw new FormatException("JSON exceeds 64 nesting levels");
            SkipSpace(s, ref at);
            if (at >= s.Length) throw new FormatException("unexpected end of JSON");
            char c = s[at];
            switch (c)
            {
                case '{': return ReadObject(s, ref at, depth + 1);
                case '[': return ReadArray(s, ref at, depth + 1);
                case '"': return ReadString(s, ref at);
                case 't': Expect(s, ref at, "true"); return true;
                case 'f': Expect(s, ref at, "false"); return false;
                case 'n': Expect(s, ref at, "null"); return null;
                default: return ReadNumber(s, ref at);
            }
        }

        static void Expect(string s, ref int at, string word)
        {
            if (string.CompareOrdinal(s, at, word, 0, word.Length) != 0) throw new FormatException("bad JSON literal");
            at += word.Length;
        }

        static Dictionary<string, object> ReadObject(string s, ref int at, int depth)
        {
            var map = new Dictionary<string, object>();
            at++; // {
            SkipSpace(s, ref at);
            if (at < s.Length && s[at] == '}') { at++; return map; }
            while (true)
            {
                SkipSpace(s, ref at);
                if (at >= s.Length || s[at] != '"') throw new FormatException("expected a JSON key");
                string key = ReadString(s, ref at);
                SkipSpace(s, ref at);
                if (at >= s.Length || s[at] != ':') throw new FormatException("expected ':'");
                at++;
                if (map.ContainsKey(key)) throw new FormatException("duplicate JSON key");
                map[key] = ReadValue(s, ref at, depth);
                SkipSpace(s, ref at);
                if (at >= s.Length) throw new FormatException("unterminated JSON object");
                if (s[at] == ',') { at++; continue; }
                if (s[at] == '}') { at++; return map; }
                throw new FormatException("expected ',' or '}'");
            }
        }

        static List<object> ReadArray(string s, ref int at, int depth)
        {
            var list = new List<object>();
            at++; // [
            SkipSpace(s, ref at);
            if (at < s.Length && s[at] == ']') { at++; return list; }
            while (true)
            {
                list.Add(ReadValue(s, ref at, depth));
                SkipSpace(s, ref at);
                if (at >= s.Length) throw new FormatException("unterminated JSON array");
                if (s[at] == ',') { at++; continue; }
                if (s[at] == ']') { at++; return list; }
                throw new FormatException("expected ',' or ']'");
            }
        }

        static string ReadString(string s, ref int at)
        {
            var sb = new StringBuilder();
            at++; // opening quote
            while (at < s.Length)
            {
                char c = s[at++];
                if (c == '"') return sb.ToString();
                if (c < 32) throw new FormatException("unescaped control character");
                if (c != '\\') { sb.Append(c); continue; }
                if (at >= s.Length) break;
                char e = s[at++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (at + 4 > s.Length) throw new FormatException("bad \\u escape");
                        sb.Append((char)int.Parse(s.Substring(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        at += 4;
                        break;
                    default: throw new FormatException("bad JSON escape");
                }
            }
            throw new FormatException("unterminated JSON string");
        }

        static double ReadNumber(string s, ref int at)
        {
            int start = at;
            while (at < s.Length && "+-0123456789.eE".IndexOf(s[at]) >= 0) at++;
            if (at == start) throw new FormatException("unexpected character in JSON");
            double number = double.Parse(s.Substring(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            if (double.IsNaN(number) || double.IsInfinity(number)) throw new FormatException("non-finite JSON number");
            return number;
        }
    }
}
