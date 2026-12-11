using System.Collections.Generic;
using NUnit.Framework;

namespace Tinyverse.Bootstrap.Tests
{
    public sealed class JoinNoticesTests
    {
        readonly List<string> lines = new List<string>();

        [SetUp]
        public void SetUp() => lines.Clear();

        [Test]
        public void APersonJoiningAndLeavingShowsAtOnce()
        {
            var n = new JoinNotices();
            Assert.That(n.Joined(1, "Sue", false, 0), Is.EqualTo("Sue joined."));
            Assert.That(n.Left(1, "Sue", 0.5), Is.EqualTo("Sue left."));
        }

        [Test]
        public void AnAgentThatLeavesQuicklyShowsNothing()
        {
            var n = new JoinNotices();
            Assert.That(n.Joined(2, "tv-cli", true, 10), Is.Null);
            n.Tick(11, lines);
            Assert.That(lines, Is.Empty);
            Assert.That(n.Left(2, "tv-cli", 11.5), Is.Null);
            n.Tick(20, lines);
            Assert.That(lines, Is.Empty, "the join never shows");
        }

        [Test]
        public void AnAgentThatStaysShowsItsJoinAfterTheDelayAndItsLeave()
        {
            var n = new JoinNotices();
            n.Joined(3, "Greeter", true, 10);
            n.Tick(10 + JoinNotices.AgentDelay - 0.1, lines);
            Assert.That(lines, Is.Empty);
            n.Tick(10 + JoinNotices.AgentDelay, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Greeter joined (AI agent)." }));
            lines.Clear();
            n.Tick(30, lines);
            Assert.That(lines, Is.Empty, "shown once");
            Assert.That(n.Left(3, "Greeter", 40), Is.EqualTo("Greeter left."));
        }

        [Test]
        public void WaitingJoinsShowInTheOrderTheyCame()
        {
            var n = new JoinNotices();
            n.Joined(5, "B", true, 2);
            n.Joined(4, "A", true, 1);
            n.Tick(10, lines);
            Assert.That(lines, Is.EqualTo(new[] { "A joined (AI agent).", "B joined (AI agent)." }));
        }

        [Test]
        public void ALeaveOfSomeoneUnknownShowsNothing()
        {
            Assert.That(new JoinNotices().Left(9, null, 0), Is.Null);
        }
    }
}
