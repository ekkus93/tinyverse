using System.Collections.Generic;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Which credential goes in <c>Hello.token</c>, in which order. An explicit token (the owner token of a world the
    /// client hosts) is the only one tried. Otherwise the token stored for the world comes first, as it has been
    /// redeemed already; an invite from the address is sent only when there is no stored token, or after the stored
    /// one is refused; and with neither, or with only a refused stored token, a plain join (name and password).
    /// A refused invite is final: the person came by a link, not a password.
    /// </summary>
    public static class JoinCredentials
    {
        /// <summary>The tokens to try in order; an empty string is a join without a token.</summary>
        public static IReadOnlyList<string> Plan(string explicitToken, string storedToken, string invite)
        {
            if (explicitToken != null) return new[] { explicitToken };
            var plan = new List<string>(2);
            bool stored = !string.IsNullOrEmpty(storedToken);
            bool hasInvite = !string.IsNullOrEmpty(invite);
            if (stored) plan.Add(storedToken);
            if (hasInvite) plan.Add(invite);
            if (!hasInvite) plan.Add("");
            // The plain join after a refused stored token is only worth trying once; with no stored token it is the only try.
            return plan;
        }
    }
}
