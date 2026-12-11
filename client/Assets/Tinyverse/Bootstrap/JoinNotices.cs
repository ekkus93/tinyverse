using System.Collections.Generic;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Decides which join and leave lines go to chat. A person's join shows at once. An AI agent's join waits a few
    /// seconds: if the agent leaves before then, neither line shows, so a one-shot command (<c>tv-cli look</c>,
    /// <c>tv-cli say</c>) that joins, does one thing and leaves does not fill the chat.
    /// </summary>
    public sealed class JoinNotices
    {
        /// <summary>How long an agent's join waits before it shows, in seconds.</summary>
        public const double AgentDelay = 3.0;

        readonly Dictionary<ulong, (string Name, double At)> pending = new Dictionary<ulong, (string, double)>();
        readonly List<ulong> due = new List<ulong>();

        /// <summary>The line to show now for a join, or null if it waits.</summary>
        public string Joined(ulong id, string name, bool agent, double now)
        {
            if (!agent) return $"{name} joined.";
            pending[id] = (name, now + AgentDelay);
            return null;
        }

        /// <summary>The line to show for a leave, or null if the join never showed (a quick agent visit).</summary>
        public string Left(ulong id, string name, double now)
        {
            if (pending.Remove(id)) return null;
            return name == null ? null : $"{name} left.";
        }

        /// <summary>Adds the agent joins that have waited long enough to <paramref name="lines"/>, oldest first.</summary>
        public void Tick(double now, List<string> lines)
        {
            if (pending.Count == 0) return;
            due.Clear();
            foreach (var kv in pending) if (now >= kv.Value.At) due.Add(kv.Key);
            due.Sort((a, b) => pending[a].At.CompareTo(pending[b].At));
            foreach (var id in due)
            {
                lines.Add($"{pending[id].Name} joined (AI agent).");
                pending.Remove(id);
            }
        }

        /// <summary>Forgets every waiting join (the session ended).</summary>
        public void Clear() => pending.Clear();
    }
}
