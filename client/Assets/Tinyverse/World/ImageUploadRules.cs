using System.IO;
using System.Text;

namespace Tinyverse.World
{
    /// <summary>
    /// The checks a picture passes before it is uploaded from the build panel (SPEC 21.1). The server checks the upload
    /// again, including its role and image format, and has the final say; these checks only give a reason before
    /// anything is sent. Pure string and length rules, so they need no Unity or I/O.
    /// </summary>
    public static class ImageUploadRules
    {
        /// <summary>Largest picture the server accepts (<c>Limits.max_asset_bytes</c>).</summary>
        public const int MaxBytes = 512 * 1024;

        /// <summary>Longest asset name.</summary>
        public const int MaxNameLength = 32;

        /// <summary>Whether a name is 1 to 32 characters of <c>a-z</c>, <c>0-9</c>, <c>_</c> and <c>-</c> (SPEC 21.1).</summary>
        public static bool ValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) return false;
            foreach (char c in name)
                if (!IsNameChar(c)) return false;
            return true;
        }

        /// <summary>
        /// A name taken from a file name: the file name without its extension, in lower case, with every other
        /// character turned into <c>-</c> (runs collapsed, ends trimmed) and at most 32 characters. Empty if nothing
        /// usable is left, so the caller must ask for a name then.
        /// </summary>
        public static string NameFromFile(string path)
        {
            string stem = string.IsNullOrEmpty(path) ? "" : Path.GetFileNameWithoutExtension(path);
            var name = new StringBuilder();
            foreach (char c in stem.ToLowerInvariant())
            {
                if (IsNameChar(c)) name.Append(c);
                else if (name.Length > 0 && name[name.Length - 1] != '-') name.Append('-');
            }
            string text = name.ToString().Trim('-');
            if (text.Length > MaxNameLength) text = text.Substring(0, MaxNameLength).TrimEnd('-');
            return text;
        }

        /// <summary>The reason a name cannot be used, or null if it can.</summary>
        public static string CheckName(string name) =>
            ValidName(name) ? null : "A picture name is 1 to 32 characters: a-z, 0-9, _ and -.";

        /// <summary>The reason a file of this length cannot be uploaded, or null if it can.</summary>
        public static string CheckSize(long bytes)
        {
            if (bytes <= 0) return "The file is empty.";
            if (bytes > MaxBytes) return $"The picture is {(bytes + 1023) / 1024} KiB; the limit is {MaxBytes / 1024} KiB.";
            return null;
        }

        static bool IsNameChar(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
    }
}
