using System.Collections.Generic;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Decides which join and leave lines go to chat. A person's join shows at once. An AI agent's join waits a few
    /// seconds: if the agent leaves before then, neither line shows, so a one-shot command (<c>tv-cli look</c>,
    /// <c>tv-cli say</c>) that joins, does one thing and leaves does not fill the chat. A leave waits a few seconds
    /// too: if the same user joins again before then (a phone reconnecting after a file pick, a dropped connection),
    /// neither the leave nor the join shows.
    /// </summary>
    public sealed class JoinNotices
    {
        /// <summary>How long an agent's join waits before it shows, in seconds.</summary>
        public const double AgentDelay = 3.0;

        /// <summary>How long a leave waits for the same user to come back before it shows, in seconds.</summary>
        public const double ReturnWindow = 30.0;

        readonly Dictionary<ulong, (string Name, double At)> pending = new Dictionary<ulong, (string, double)>();
        readonly Dictionary<string, (string Name, double At)> leaving = new Dictionary<string, (string, double)>();
        readonly List<(double At, string Line)> due = new List<(double, string)>();
        readonly List<ulong> dueJoins = new List<ulong>();
        readonly List<string> dueLeaves = new List<string>();

        /// <summary>
        /// The line to show now for a join, or null if it waits or is a return. The decision uses <paramref name="now"/>
        /// and the stored deadline, not whether <see cref="Tick"/> has run: a same-user return before the deadline
        /// cancels the leave and shows nothing; at or after it the expired leave line is added to
        /// <paramref name="lines"/> (to show before the returned join line) and the join follows the normal policy.
        /// </summary>
        public string Joined(ulong id, string userId, string name, bool agent, double now, List<string> lines)
        {
            if (!string.IsNullOrEmpty(userId) && leaving.TryGetValue(userId, out var gone))
            {
                leaving.Remove(userId);
                if (now < gone.At) return null; // back in time: nothing to say
                lines.Add($"{gone.Name} left.");
            }
            if (!agent) return $"{name} joined.";
            pending[id] = (name, now + AgentDelay);
            return null;
        }

        /// <summary>
        /// The line to show now for a leave, or null if it waits. An agent that leaves before its join deadline shows
        /// nothing. One that leaves at or after the deadline has its join added to <paramref name="lines"/> (exactly
        /// once, whether or not <see cref="Tick"/> ran in between: the decision uses <paramref name="now"/> and the
        /// stored deadline), then the leave follows the normal policy: it waits <see cref="ReturnWindow"/> and shows
        /// from <see cref="Tick"/>.
        /// </summary>
        public string Left(ulong id, string userId, string name, double now, List<string> lines)
        {
            if (pending.TryGetValue(id, out var waiting))
            {
                pending.Remove(id);
                if (now < waiting.At) return null; // a short visit: neither line shows
                lines.Add($"{waiting.Name} joined (AI agent).");
                name ??= waiting.Name;
            }
            if (name == null) return null;
            if (string.IsNullOrEmpty(userId)) return $"{name} left.";
            leaving[userId] = (name, now + ReturnWindow);
            return null;
        }

        /// <summary>Adds the joins and leaves that have waited long enough to <paramref name="lines"/>, oldest first.</summary>
        public void Tick(double now, List<string> lines)
        {
            if (pending.Count == 0 && leaving.Count == 0) return;
            due.Clear();
            dueJoins.Clear();
            dueLeaves.Clear();
            foreach (var kv in pending)
                if (now >= kv.Value.At)
                {
                    dueJoins.Add(kv.Key);
                    due.Add((kv.Value.At - AgentDelay, $"{kv.Value.Name} joined (AI agent)."));
                }
            foreach (var kv in leaving)
                if (now >= kv.Value.At)
                {
                    dueLeaves.Add(kv.Key);
                    due.Add((kv.Value.At - ReturnWindow, $"{kv.Value.Name} left."));
                }
            foreach (var id in dueJoins) pending.Remove(id);
            foreach (var u in dueLeaves) leaving.Remove(u);
            due.Sort((a, b) => a.At.CompareTo(b.At));
            foreach (var d in due) lines.Add(d.Line);
        }

        /// <summary>Forgets every waiting line (the session ended).</summary>
        public void Clear()
        {
            pending.Clear();
            leaving.Clear();
        }
    }
}
