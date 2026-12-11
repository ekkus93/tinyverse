using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Join and leave lines in chat: a quick AI agent visit (a one-shot tv-cli command) leaves none.</summary>
    public sealed class JoinNoticeSessionTests
    {
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            yield return h.Join();
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        void Join(ulong id, string name, P.ClientKind kind) =>
            h.Server.Send(new P.ServerMessage { AvatarJoined = new P.AvatarJoined { Avatar = new P.AvatarInfo { Id = id, UserId = "u-" + id, Name = name, Kind = kind, Transform = new P.AvatarTransform() } } });

        void Leave(ulong id) => h.Server.Send(new P.ServerMessage { AvatarLeft = new P.AvatarLeft { AvatarId = id } });

        bool Says(string text) => h.Session.Notices.Any(n => n.Contains(text));

        [UnityTest]
        public IEnumerator AQuickAgentVisitLeavesNoLines()
        {
            Join(40, "tv-cli", P.ClientKind.Agent);
            yield return Wait.For(() => h.Session.RemoteAvatars.ContainsKey(40), 5f, "the agent present");
            Leave(40);
            yield return Wait.For(() => !h.Session.RemoteAvatars.ContainsKey(40), 5f, "the agent gone");
            float until = Time.unscaledTime + (float)JoinNotices.AgentDelay + 0.5f;
            while (Time.unscaledTime < until) yield return null;
            Assert.That(Says("tv-cli"), Is.False, "neither a join nor a leave line");
        }

        [UnityTest]
        public IEnumerator AnAgentThatStaysIsAnnouncedAfterTheDelay()
        {
            Join(41, "Greeter", P.ClientKind.Agent);
            yield return Wait.For(() => h.Session.RemoteAvatars.ContainsKey(41), 5f, "the agent present");
            Assert.That(Says("Greeter joined"), Is.False, "not at once");
            yield return Wait.For(() => Says("Greeter joined (AI agent)."), (float)JoinNotices.AgentDelay + 5f, "the join line");
            Leave(41);
            yield return Wait.For(() => Says("Greeter left."), 5f, "the leave line");
        }

        [UnityTest]
        public IEnumerator APersonIsAnnouncedAtOnce()
        {
            Join(42, "Sue", P.ClientKind.Human);
            yield return Wait.For(() => Says("Sue joined."), 2f, "the join line");
            Leave(42);
            yield return Wait.For(() => Says("Sue left."), 2f, "the leave line");
        }
    }
}
