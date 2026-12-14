using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Tinyverse.Host.Internal;
using UnityEngine;

namespace Tinyverse.Host
{
    /// <summary>What <c>invite create --json</c> printed. The link holds the invite code: show it once, never log it.</summary>
    public sealed class InviteCreated
    {
        public InviteCreated(string id, string link, string expires, long expiresMs)
        {
            Id = id ?? "";
            Link = link ?? "";
            Expires = expires ?? "";
            ExpiresMs = expiresMs;
        }

        public string Id { get; }
        public string Link { get; }
        public string Expires { get; }
        public long ExpiresMs { get; }

        public override string ToString() => $"InviteCreated(id={Id})";
    }

    /// <summary>One entry of <c>invite list --json</c>. The server never lists the codes.</summary>
    public sealed class InviteInfo
    {
        public InviteInfo(string id, string note, string role, long createdMs, long expiresMs, string state, long stateAtMs, string redeemedBy)
        {
            Id = id ?? "";
            Note = note ?? "";
            Role = role ?? "";
            CreatedMs = createdMs;
            ExpiresMs = expiresMs;
            State = state ?? "";
            StateAtMs = stateAtMs;
            RedeemedBy = redeemedBy ?? "";
        }

        public string Id { get; }
        public string Note { get; }
        public string Role { get; }
        public long CreatedMs { get; }
        public long ExpiresMs { get; }
        /// <summary><c>open</c>, <c>redeemed</c>, <c>revoked</c> or <c>expired</c>.</summary>
        public string State { get; }
        public long StateAtMs { get; }
        /// <summary>The display name (or id) of the user who redeemed it; empty otherwise.</summary>
        public string RedeemedBy { get; }

        public bool IsOpen => State == "open";
    }

    /// <summary>
    /// The server binary's <c>invite create | list | revoke</c> commands, run on a world folder (also while the
    /// world is being served: the store is shared). Failures are <see cref="HostException"/>s whose message is the
    /// server's own sentence.
    /// </summary>
    public static class InviteCommands
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

        /// <summary>Makes an invite. <paramref name="role"/> is <c>visitor</c> or <c>builder</c>; <paramref name="address"/> is <c>host[:port]</c>.</summary>
        public static async Task<InviteCreated> CreateAsync(string serverBinaryPath, string worldDirectory, string note, string role,
            string address, string expires = "7d", CancellationToken cancellationToken = default)
        {
            var args = new List<string> { "invite", "create", worldDirectory, "--json", "--expires", expires };
            if (!string.IsNullOrWhiteSpace(note)) { args.Add("--note"); args.Add(note.Trim()); }
            if (!string.IsNullOrWhiteSpace(role)) { args.Add("--role"); args.Add(role.Trim()); }
            if (!string.IsNullOrWhiteSpace(address)) { args.Add("--address"); args.Add(address.Trim()); }
            var lines = await RunAsync(serverBinaryPath, args, "make the invite", cancellationToken).ConfigureAwait(false);
            foreach (string l in lines)
                if (l.TrimStart().StartsWith("{", StringComparison.Ordinal)) return ParseCreated(l);
            throw new HostException(HostErrorKind.LaunchFailed, "The server printed no invite.");
        }

        public static async Task<IReadOnlyList<InviteInfo>> ListAsync(string serverBinaryPath, string worldDirectory,
            CancellationToken cancellationToken = default)
        {
            var lines = await RunAsync(serverBinaryPath, new[] { "invite", "list", worldDirectory, "--json" }, "list the invites", cancellationToken)
                .ConfigureAwait(false);
            foreach (string l in lines)
                if (l.TrimStart().StartsWith("{", StringComparison.Ordinal)) return ParseList(l);
            throw new HostException(HostErrorKind.LaunchFailed, "The server printed no invite list.");
        }

        public static async Task RevokeAsync(string serverBinaryPath, string worldDirectory, string id,
            CancellationToken cancellationToken = default)
        {
            await RunAsync(serverBinaryPath, new[] { "invite", "revoke", worldDirectory, id }, "revoke the invite", cancellationToken)
                .ConfigureAwait(false);
        }

        static async Task<List<string>> RunAsync(string serverBinaryPath, IList<string> args, string what, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(serverBinaryPath)) throw new ArgumentException("A server binary is required.", nameof(serverBinaryPath));
            var lines = new List<string>();
            ChildProcess child;
            try
            {
                child = await ChildProcess.Launch(serverBinaryPath, args, null, l => { lock (lines) lines.Add(l ?? ""); }, "tinyverse-server-invite")
                    .ConfigureAwait(false);
            }
            catch (Exception e)
            {
                throw new HostException(HostErrorKind.LaunchFailed, $"Could not {what}: {e.Message}");
            }
            var wait = Task.Delay(DefaultTimeout, ct);
            if (await Task.WhenAny(child.Exited, wait).ConfigureAwait(false) != child.Exited)
            {
                child.Kill();
                ct.ThrowIfCancellationRequested();
                throw new HostException(HostErrorKind.LaunchFailed, $"The server did not {what} in time.");
            }
            int code = await child.Exited.ConfigureAwait(false);
            List<string> output;
            lock (lines) output = new List<string>(lines);
            if (code != 0) throw new HostException(HostErrorKind.LaunchFailed, Sentence(output, $"The server could not {what} (exit code {code})."), null, code);
            return output;
        }

        /// <summary>The server's complaint ("Error: …") as a sentence, or the fallback.</summary>
        internal static string Sentence(IReadOnlyList<string> output, string fallback)
        {
            for (int i = output.Count - 1; i >= 0; i--)
            {
                string t = (output[i] ?? "").Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)) t = t.Substring(6).Trim();
                if (t.Length == 0) continue;
                t = char.ToUpperInvariant(t[0]) + t.Substring(1);
                return t.EndsWith(".", StringComparison.Ordinal) ? t : t + ".";
            }
            return fallback;
        }

        /// <summary>Parses <c>{"id", "link", "expires", "expires_ms"}</c>. Throws <see cref="FormatException"/> on bad JSON.</summary>
        public static InviteCreated ParseCreated(string json)
        {
            CreatedJson j;
            try { j = JsonUtility.FromJson<CreatedJson>(json ?? ""); }
            catch (Exception e) { throw new FormatException("Not an invite: " + e.Message, e); }
            if (j == null || string.IsNullOrEmpty(j.link)) throw new FormatException("The invite has no link.");
            return new InviteCreated(j.id, j.link, j.expires, j.expires_ms);
        }

        /// <summary>Parses <c>{"invites": [{id, note, role, created_ms, expires_ms, state, state_at_ms, redeemed_by}]}</c>.</summary>
        public static IReadOnlyList<InviteInfo> ParseList(string json)
        {
            ListJson j;
            try { j = JsonUtility.FromJson<ListJson>(json ?? ""); }
            catch (Exception e) { throw new FormatException("Not an invite list: " + e.Message, e); }
            var result = new List<InviteInfo>();
            if (j?.invites == null) return result;
            foreach (var i in j.invites)
            {
                if (i == null || string.IsNullOrEmpty(i.id)) continue;
                string by = i.redeemed_by == null ? "" : !string.IsNullOrEmpty(i.redeemed_by.name) ? i.redeemed_by.name : i.redeemed_by.id ?? "";
                result.Add(new InviteInfo(i.id, i.note, i.role, i.created_ms, i.expires_ms, i.state, i.state_at_ms, by));
            }
            return result;
        }

#pragma warning disable 0649 // assigned by JsonUtility
        [Serializable]
        sealed class CreatedJson
        {
            public string id;
            public string link;
            public string expires;
            public long expires_ms;
        }

        [Serializable]
        sealed class ListJson
        {
            public ItemJson[] invites;
        }

        [Serializable]
        sealed class ItemJson
        {
            public string id;
            public string note;
            public string role;
            public long created_ms;
            public long expires_ms;
            public string state;
            public long state_at_ms;
            public UserJson redeemed_by;
        }

        [Serializable]
        sealed class UserJson
        {
            public string id;
            public string name;
        }
#pragma warning restore 0649
    }
}
