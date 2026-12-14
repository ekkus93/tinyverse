using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The server's permission rules (SPEC 6, tv-world <c>objects.rs</c>), so the client can grey out
    /// what the server would refuse. The server stays authoritative.
    /// </summary>
    public static class Permissions
    {
        /// <summary>Builders and owners may create objects.</summary>
        public static bool CanBuild(P.Role role) => role == P.Role.Builder || role == P.Role.Owner;

        /// <summary>
        /// Edit or delete: owners always; builders their own objects and unlocked objects of others;
        /// visitors never.
        /// </summary>
        public static bool CanEdit(P.Role role, string userId, string objectOwnerId, bool locked)
        {
            switch (role)
            {
                case P.Role.Owner: return true;
                case P.Role.Builder: return IsOwn(userId, objectOwnerId) || !locked;
                default: return false;
            }
        }

        public static bool CanEdit(P.Role role, string userId, Tinyverse.World.PrimData data)
        {
            var origin = data.EffectiveOrigin;
            if (role == P.Role.Builder && !origin.Modify && !IsOwn(userId, origin.CreatorId)) return false;
            return CanEdit(role, userId, data.OwnerId, data.Locked);
        }

        public static bool CanDuplicate(P.Role role, string userId, Tinyverse.World.PrimData data) =>
            CanBuild(role) && (data.EffectiveOrigin.Copy || IsOwn(userId, data.EffectiveOrigin.CreatorId));

        public static bool CanRestoreOrigin(string userId, Tinyverse.World.PrimData data)
        {
            var origin = data.EffectiveOrigin;
            return IsOwn(userId, origin.CreatorId) && origin.Copy && origin.Transfer && origin.Modify;
        }

        /// <summary>Changing the locked flag: world owners, and the object's owner if they may edit at all.</summary>
        public static bool CanLock(P.Role role, string userId, string objectOwnerId) =>
            role == P.Role.Owner || (role == P.Role.Builder && IsOwn(userId, objectOwnerId));

        static bool IsOwn(string userId, string ownerId) => !string.IsNullOrEmpty(userId) && userId == ownerId;
    }

    /// <summary>Sentences for the person, one per <see cref="P.ErrorCode"/>.</summary>
    public static class ErrorText
    {
        public static string Describe(P.ErrorCode code)
        {
            switch (code)
            {
                case P.ErrorCode.BadRequest: return "The server did not understand that request.";
                case P.ErrorCode.UnsupportedVersion: return "This client is too old or too new for this world. Update Tinyverse.";
                case P.ErrorCode.AuthFailed: return "Wrong or missing password for this world.";
                case P.ErrorCode.InvalidToken: return "Your saved login for this world is no longer valid.";
                case P.ErrorCode.Banned: return "You are banned from this world.";
                case P.ErrorCode.WorldFull: return "This world is full. Try again later.";
                case P.ErrorCode.PermissionDenied: return "You are not allowed to do that here.";
                case P.ErrorCode.NotFound: return "That no longer exists.";
                case P.ErrorCode.InvalidArgument: return "That value is not allowed.";
                case P.ErrorCode.OutOfBounds: return "That is outside the world's bounds.";
                case P.ErrorCode.LimitExceeded: return "The world has reached a limit.";
                case P.ErrorCode.RateLimited: return "Slow down a little: too many requests.";
                case P.ErrorCode.Internal: return "The server had a problem with that request.";
                case P.ErrorCode.Script: return "Scripting is switched off in this world.";
                default: return "The server refused the request.";
            }
        }

        /// <summary>The sentence for the code, followed by the server's own explanation when it adds something. For a
        /// refused value the explanation is the whole message: "That value is not allowed." says nothing it does not.</summary>
        public static string Describe(P.ErrorCode code, string serverMessage)
        {
            string s = Describe(code);
            if (string.IsNullOrWhiteSpace(serverMessage)) return s;
            if (code == P.ErrorCode.InvalidArgument) return AsSentence(serverMessage);
            return s + " (" + serverMessage.Trim() + ")";
        }

        /// <summary>
        /// A refused connection. A password refusal says which of the two it is, from whether a password was sent,
        /// and leaves out the server's explanation, which only repeats it ("wrong password") or is written for agents.
        /// </summary>
        public static string DescribeConnect(P.ErrorCode code, string serverMessage, bool sentPassword, bool sentInvite = false)
        {
            // An invite that is spent, revoked, expired or made up: the server says the same for all of them.
            if (code == P.ErrorCode.InvalidToken && sentInvite)
                return "This invite has been used or has expired. Ask the host for a new invite link.";
            // A world in internet mode lets strangers in only by invite; a password does not help.
            if (code == P.ErrorCode.AuthFailed && IsInviteOnly(serverMessage))
                return "This world lets people in from the internet only by invite. Ask the host for an invite link.";
            if (code == P.ErrorCode.AuthFailed)
                return sentPassword
                    ? "Wrong password for this world."
                    : "This world needs a password. Enter it under Password.";
            return Describe(code, serverMessage);
        }

        /// <summary>Whether a refusal is the server's internet-mode one ("… only by invite; ask the host for an invite link").</summary>
        public static bool IsInviteOnly(string serverMessage) =>
            serverMessage != null && serverMessage.IndexOf("only by invite", System.StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The text with a capital first letter and a closing full stop.</summary>
        static string AsSentence(string text)
        {
            string t = text.Trim();
            if (char.IsLower(t[0])) t = char.ToUpperInvariant(t[0]) + t.Substring(1);
            char last = t[t.Length - 1];
            return last == '.' || last == '!' || last == '?' ? t : t + ".";
        }
    }
}
