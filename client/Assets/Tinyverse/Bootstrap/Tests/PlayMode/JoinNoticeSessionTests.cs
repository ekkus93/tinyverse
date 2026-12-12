using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Join and leave lines in chat: a quick AI agent visit (a one-shot tv-cli command) leaves none, nor
    /// does someone leaving and coming straight back (a phone reconnecting after a file pick).</summary>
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

        void Join(ulong id, string name, P.ClientKind kind, string user = null) =>
            h.Server.Send(new P.ServerMessage { AvatarJoined = new P.AvatarJoined { Avatar = new P.AvatarInfo { Id = id, UserId = user ?? "u-" + id, Name = name, Kind = kind, Transform = new P.AvatarTransform() } } });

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
            yield return Wait.For(() => Says("Greeter left."), (float)JoinNotices.ReturnWindow + 5f, "the leave line");
        }

        [UnityTest]
        public IEnumerator APersonIsAnnouncedAtOnce()
        {
            Join(42, "Sue", P.ClientKind.Human);
            yield return Wait.For(() => Says("Sue joined."), 2f, "the join line");
            Leave(42);
            yield return Wait.For(() => Says("Sue left."), (float)JoinNotices.ReturnWindow + 5f, "the leave line");
        }

        [UnityTest]
        public IEnumerator SomeoneWhoComesStraightBackIsNotAnnouncedAgain()
        {
            Join(43, "Phone", P.ClientKind.Human, "u-phone");
            yield return Wait.For(() => Says("Phone joined."), 2f, "the first join line");
            int before = h.Session.Notices.Count(n => n.Contains("Phone"));
            Leave(43);
            yield return Wait.For(() => !h.Session.RemoteAvatars.ContainsKey(43), 5f, "the old avatar gone");
            Join(44, "Phone", P.ClientKind.Human, "u-phone");
            yield return Wait.For(() => h.Session.RemoteAvatars.ContainsKey(44), 5f, "the new avatar present");
            float until = Time.unscaledTime + (float)JoinNotices.ReturnWindow + 0.5f;
            while (Time.unscaledTime < until) yield return null;
            Assert.That(h.Session.Notices.Count(n => n.Contains("Phone")), Is.EqualTo(before), "no leave or join line");
        }

        [UnityTest]
        public IEnumerator SomeoneWhoComesBackAfterTheWindowIsAnnouncedOnceEachInOrder()
        {
            Join(45, "Late", P.ClientKind.Human, "u-late");
            yield return Wait.For(() => Says("Late joined."), 2f, "the first join line");
            Leave(45);
            yield return Wait.For(() => !h.Session.RemoteAvatars.ContainsKey(45), 5f, "the old avatar gone");
            yield return Wait.For(() => Says("Late left."), (float)JoinNotices.ReturnWindow + 5f, "the leave line");
            Join(46, "Late", P.ClientKind.Human, "u-late");
            yield return Wait.For(() => h.Session.Notices.Count(n => n.Contains("Late joined.")) == 2, 5f, "the second join line");
            var lateLines = h.Session.Notices.Where(n => n.Contains("Late")).ToArray();
            Assert.That(lateLines.Length, Is.EqualTo(3), string.Join(" | ", lateLines));
            Assert.That(lateLines[0], Does.Contain("Late joined."));
            Assert.That(lateLines[1], Does.Contain("Late left."));
            Assert.That(lateLines[2], Does.Contain("Late joined."));
        }
    }
}
