using System;
using System.Globalization;

namespace Tinyverse.Net
{
    /// <summary>
    /// Turns what a person types into a canonical WebSocket URL:
    /// <c>192.168.1.5</c> → <c>ws://192.168.1.5:7878/ws</c>, <c>myhost:9000</c> → <c>ws://myhost:9000/ws</c>,
    /// <c>ws://host/ws</c> → <c>ws://host:7878/ws</c>. The scheme <c>wss</c> is kept;
    /// <c>http</c>/<c>https</c> are read as <c>ws</c>/<c>wss</c>. Default port 7878 for both.
    /// An empty path becomes <c>/ws</c>; any other path is kept. A certificate pin
    /// <c>#sha256=&lt;hex&gt;</c> (see <see cref="CertificatePin"/>) is kept, in lower case without colons,
    /// and implies <c>wss</c> when no scheme is given.
    /// </summary>
    public static class WorldAddress
    {
        public const int DefaultPort = 7878;
        public const string DefaultPath = "/ws";

        /// <summary>The key of an invite in the fragment: <c>&amp;invite=tvinv_…</c>.</summary>
        public const string InviteKey = "invite=";

        /// <summary>What every invite code starts with.</summary>
        public const string InvitePrefix = "tvinv_";

        /// <summary>
        /// Returns false with a sentence for the person in <paramref name="error"/>. An invite in the address is
        /// accepted and dropped: the canonical URL never holds it (see the overload with <c>invite</c>).
        /// </summary>
        public static bool TryNormalize(string input, out string url, out string error) =>
            TryNormalize(input, out url, out _, out error);

        /// <summary>
        /// As above, and returns the invite code from <c>#sha256=&lt;hex&gt;&amp;invite=&lt;code&gt;</c> in
        /// <paramref name="invite"/> (null when there is none). The invite needs the fingerprint, and is never part
        /// of <paramref name="url"/>, which is what is stored, shown and used as the key of tokens and recent worlds.
        /// </summary>
        public static bool TryNormalize(string input, out string url, out string invite, out string error)
        {
            url = null;
            invite = null;
            error = null;
            // Zero-width spaces come along when an address shown with line-break hints is copied.
            string s = input?.Replace("​", "").Trim() ?? "";
            if (s.Length == 0) return Fail("Enter a world address, such as 192.168.1.5 or myhost:7878.", out error);
            foreach (char c in s)
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                    return Fail("A world address cannot contain spaces.", out error);

            // A certificate pin "#sha256=<hex>", then optionally "&invite=<code>" (see CertificatePin). It implies wss://.
            string pin = null;
            int hash = s.IndexOf('#');
            if (hash >= 0)
            {
                string fragment = s.Substring(hash + 1);
                string pinPart = null;
                string invitePart = null;
                foreach (string part in fragment.Split('&'))
                {
                    if (part.StartsWith(CertificatePin.FragmentPrefix, StringComparison.OrdinalIgnoreCase) && pinPart == null)
                        pinPart = part;
                    else if (part.StartsWith(InviteKey, StringComparison.OrdinalIgnoreCase) && invitePart == null)
                        invitePart = part.Substring(InviteKey.Length);
                    else
                        return Fail("The only things that may follow '#' in a world address are a certificate fingerprint, #sha256=…, and an invite after it, &invite=….", out error);
                }
                if (pinPart == null)
                    return Fail(invitePart != null
                        ? "An invite link must include the #sha256= certificate fingerprint."
                        : "The only things that may follow '#' in a world address are a certificate fingerprint, #sha256=…, and an invite after it, &invite=….", out error);
                if (!CertificatePin.TryParse(pinPart, out pin))
                    return Fail("The #sha256= fingerprint in the address must be 64 hex digits.", out error);
                if (invitePart != null)
                {
                    if (!IsInviteCode(invitePart))
                        return Fail("The invite in the address is not valid; ask the host for a new link.", out error);
                    invite = invitePart;
                }
                s = s.Substring(0, hash);
            }

            string scheme = pin != null ? "wss" : "ws";
            int sep = s.IndexOf("://", StringComparison.Ordinal);
            if (sep >= 0)
            {
                string given = s.Substring(0, sep).ToLowerInvariant();
                switch (given)
                {
                    case "ws":
                    case "http":
                        if (pin != null)
                            return Fail("A #sha256= certificate fingerprint only applies to wss:// addresses.", out error);
                        scheme = "ws";
                        break;
                    case "wss":
                    case "https":
                        scheme = "wss";
                        break;
                    default:
                        return Fail($"\"{given}://\" is not supported; use ws:// or leave it out.", out error);
                }
                s = s.Substring(sep + 3);
            }

            if (s.IndexOfAny(new[] { '?', '#' }) >= 0)
                return Fail("A world address cannot contain '?' or '#'.", out error);

            int slash = s.IndexOf('/');
            string authority = slash >= 0 ? s.Substring(0, slash) : s;
            string path = slash >= 0 ? s.Substring(slash) : "";
            if (authority.IndexOf('@') >= 0) return Fail("A world address cannot contain a user name ('@').", out error);

            string host;
            string portText = null;
            if (authority.StartsWith("[", StringComparison.Ordinal))
            {
                int close = authority.IndexOf(']');
                if (close < 0) return Fail("An IPv6 address is missing its closing ']'.", out error);
                host = authority.Substring(0, close + 1);
                string rest = authority.Substring(close + 1);
                if (rest.Length > 0)
                {
                    if (rest[0] != ':') return Fail($"Unexpected text after the address: \"{rest}\".", out error);
                    portText = rest.Substring(1);
                }
                if (Uri.CheckHostName(host.Substring(1, host.Length - 2)) != UriHostNameType.IPv6)
                    return Fail($"\"{host}\" is not a valid IPv6 address.", out error);
            }
            else
            {
                int colon = authority.IndexOf(':');
                if (colon >= 0 && authority.IndexOf(':', colon + 1) >= 0)
                    return Fail("Put an IPv6 address in brackets, e.g. [::1]:7878.", out error);
                host = colon >= 0 ? authority.Substring(0, colon) : authority;
                if (colon >= 0) portText = authority.Substring(colon + 1);
                if (host.Length == 0) return Fail("The address has no host name.", out error);
                var kind = Uri.CheckHostName(host);
                if (kind != UriHostNameType.Dns && kind != UriHostNameType.IPv4)
                    return Fail($"\"{host}\" is not a valid host name or IP address.", out error);
            }

            int port = DefaultPort;
            if (portText != null)
            {
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                    port < 1 || port > 65535)
                    return Fail($"\"{portText}\" is not a port number (1 to 65535).", out error);
            }

            if (path.Length == 0 || path == "/") path = DefaultPath;
            url = $"{scheme}://{host.ToLowerInvariant()}:{port.ToString(CultureInfo.InvariantCulture)}{path}";
            if (pin != null) url += "#" + CertificatePin.FragmentPrefix + pin;
            return true;
        }

        /// <summary>
        /// Whether the text looks like an invite code: <c>tvinv_</c> and then URL-safe base64 characters, of a sane
        /// length. The server decides whether it is a real one.
        /// </summary>
        public static bool IsInviteCode(string code)
        {
            if (code == null || code.Length < InvitePrefix.Length + 8 || code.Length > 200) return false;
            if (!code.StartsWith(InvitePrefix, StringComparison.Ordinal)) return false;
            for (int i = InvitePrefix.Length; i < code.Length; i++)
            {
                char c = code[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '=';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>Like <see cref="TryNormalize(string, out string, out string)"/> but throws <see cref="FormatException"/>.</summary>
        public static string Normalize(string input)
        {
            if (!TryNormalize(input, out var url, out var error)) throw new FormatException(error);
            return url;
        }

        static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }
    }
}
