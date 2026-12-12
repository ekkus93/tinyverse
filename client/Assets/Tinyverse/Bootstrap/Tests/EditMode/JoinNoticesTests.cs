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
        public void APersonsJoinShowsAtOnceAndTheirLeaveAfterTheReturnWindow()
        {
            var n = new JoinNotices();
            Assert.That(n.Joined(1, "us", "Sue", false, 0, lines), Is.EqualTo("Sue joined."));
            Assert.That(n.Left(1, "us", "Sue", 0.5), Is.Null, "not at once");
            n.Tick(0.5 + JoinNotices.ReturnWindow - 0.1, lines);
            Assert.That(lines, Is.Empty);
            n.Tick(0.5 + JoinNotices.ReturnWindow, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Sue left." }));
            lines.Clear();
            n.Tick(100, lines);
            Assert.That(lines, Is.Empty, "shown once");
        }

        [Test]
        public void SomeoneWhoComesBackWithinTheWindowShowsNeitherLine()
        {
            var n = new JoinNotices();
            n.Joined(1, "up", "Phone", false, 0, lines);
            Assert.That(n.Left(1, "up", "Phone", 10), Is.Null);
            Assert.That(n.Joined(2, "up", "Phone", false, 12, lines), Is.Null, "the return is not announced");
            n.Tick(100, lines);
            Assert.That(lines, Is.Empty, "nor the leave");
        }

        [Test]
        public void AnotherUserJoiningDoesNotCancelALeave()
        {
            var n = new JoinNotices();
            n.Left(1, "ua", "Ann", 0);
            Assert.That(n.Joined(2, "ub", "Bob", false, 1, lines), Is.EqualTo("Bob joined."));
            n.Tick(100, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Ann left." }));
        }

        [Test]
        public void SomeoneWhoComesBackAfterTheWindowIsAnnouncedAgain()
        {
            var n = new JoinNotices();
            n.Left(1, "up", "Phone", 0);
            n.Tick(JoinNotices.ReturnWindow, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Phone left." }));
            Assert.That(n.Joined(2, "up", "Phone", false, JoinNotices.ReturnWindow + 1, lines), Is.EqualTo("Phone joined."));
        }

        [Test]
        public void AnAgentThatLeavesQuicklyShowsNothing()
        {
            var n = new JoinNotices();
            Assert.That(n.Joined(2, "u2", "tv-cli", true, 10, lines), Is.Null);
            n.Tick(11, lines);
            Assert.That(lines, Is.Empty);
            Assert.That(n.Left(2, "u2", "tv-cli", 11.5), Is.Null);
            n.Tick(20, lines);
            Assert.That(lines, Is.Empty, "the join never shows");
        }

        [Test]
        public void AnAgentThatStaysShowsItsJoinAfterTheDelayAndItsLeave()
        {
            var n = new JoinNotices();
            n.Joined(3, "u3", "Greeter", true, 10, lines);
            n.Tick(10 + JoinNotices.AgentDelay - 0.1, lines);
            Assert.That(lines, Is.Empty);
            n.Tick(10 + JoinNotices.AgentDelay, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Greeter joined (AI agent)." }));
            lines.Clear();
            n.Tick(30, lines);
            Assert.That(lines, Is.Empty, "shown once");
            Assert.That(n.Left(3, "u3", "Greeter", 40), Is.Null);
            n.Tick(40 + JoinNotices.ReturnWindow, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Greeter left." }));
        }

        [Test]
        public void WaitingJoinsShowInTheOrderTheyCame()
        {
            var n = new JoinNotices();
            n.Joined(5, "u5", "B", true, 2, lines);
            n.Joined(4, "u4", "A", true, 1, lines);
            n.Tick(10, lines);
            Assert.That(lines, Is.EqualTo(new[] { "A joined (AI agent).", "B joined (AI agent)." }));
        }

        // Return timing: the result must not depend on whether a Tick ran before the join.
        static readonly double Deadline = 10 + JoinNotices.ReturnWindow;

        List<string> ReturnAt(double joinAt, double? tickAt)
        {
            var n = new JoinNotices();
            n.Joined(1, "up", "Phone", false, 0, lines);
            n.Left(1, "up", "Phone", 10);
            if (tickAt != null) n.Tick(tickAt.Value, lines);
            var all = new List<string>(lines);
            lines.Clear();
            var join = n.Joined(2, "up", "Phone", false, joinAt, lines);
            all.AddRange(lines);
            if (join != null) all.Add(join);
            lines.Clear();
            n.Tick(joinAt + 100, lines);
            all.AddRange(lines);
            return all;
        }

        [Test]
        public void AReturnJustBeforeTheDeadlineWithoutATickIsSilent() =>
            Assert.That(ReturnAt(Deadline - 0.01, null), Is.Empty);

        [Test]
        public void AReturnExactlyAtTheDeadlineWithoutATickAnnouncesTheLeaveThenTheJoinOnce() =>
            Assert.That(ReturnAt(Deadline, null), Is.EqualTo(new[] { "Phone left.", "Phone joined." }));

        [Test]
        public void AReturnJustAfterTheDeadlineWithoutATickAnnouncesTheLeaveThenTheJoinOnce() =>
            Assert.That(ReturnAt(Deadline + 0.01, null), Is.EqualTo(new[] { "Phone left.", "Phone joined." }));

        [Test]
        public void AReturnAfterTheDeadlineGivesTheSameLinesWhetherOrNotATickRanFirst()
        {
            double at = Deadline + 1;
            var untickedFirst = ReturnAt(at, null);
            Assert.That(ReturnAt(at, Deadline - 1), Is.EqualTo(untickedFirst), "tick at 29 s");
            Assert.That(ReturnAt(at, Deadline), Is.EqualTo(untickedFirst), "tick at 30 s");
            Assert.That(untickedFirst, Is.EqualTo(new[] { "Phone left.", "Phone joined." }));
        }

        [Test]
        public void AnAgentReturningAfterTheDeadlineAnnouncesTheLeaveAndDelaysItsJoin()
        {
            var n = new JoinNotices();
            n.Left(1, "ua", "Bot", 10);
            Assert.That(n.Joined(2, "ua", "Bot", true, Deadline + 1, lines), Is.Null);
            Assert.That(lines, Is.EqualTo(new[] { "Bot left." }));
            lines.Clear();
            n.Tick(Deadline + 1 + JoinNotices.AgentDelay, lines);
            Assert.That(lines, Is.EqualTo(new[] { "Bot joined (AI agent)." }));
        }

        [Test]
        public void ALeaveOfSomeoneUnknownShowsNothing()
        {
            Assert.That(new JoinNotices().Left(9, "u9", null, 0), Is.Null);
        }
    }
}
