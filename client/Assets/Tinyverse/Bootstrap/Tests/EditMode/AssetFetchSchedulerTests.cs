using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Tinyverse.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    public sealed class AssetFetchSchedulerTests
    {
        sealed class Request
        {
            public string Name;
            public double At;
            public CancellationToken Cancellation;
            public Action<AssetPayload> Ready;
            public Action<AssetFetchFailure> Failed;
            public bool Finished;
        }

        sealed class Fixture : IDisposable
        {
            public double Now;
            public bool Immediate;
            public int Active, Maximum;
            public readonly List<Request> Requests = new List<Request>();
            public readonly AssetFetchScheduler Scheduler;
            public Fixture() { Scheduler = new AssetFetchScheduler(() => Now, Send); }
            void Send(string name, CancellationToken token, Action<AssetPayload> ready, Action<AssetFetchFailure> failed)
            {
                var request = new Request { Name = name, At = Now, Cancellation = token, Ready = ready, Failed = failed };
                Requests.Add(request);
                Maximum = Math.Max(Maximum, ++Active);
                if (Immediate) Complete(request);
            }
            public void Complete(Request request, byte[] bytes = null)
            {
                request.Finished = true;
                Active--;
                request.Ready(new AssetPayload(bytes ?? new byte[] { 1 }));
            }
            public void Fail(Request request, bool retryable)
            {
                request.Finished = true;
                Active--;
                request.Failed(new AssetFetchFailure(retryable ? "rate limit or timeout" : "missing", retryable));
            }
            public void Dispose() { Scheduler.Dispose(); }
        }

        [Test]
        public void TwoHundredNamesRespectTheTokenBucketAndFinishWithoutEdits()
        {
            using var f = new Fixture { Immediate = true };
            int ready = 0;
            for (int i = 0; i < 200; i++) f.Scheduler.Queue("asset-" + i, false, _ => ready++, null);
            for (int step = 0; step <= 1400 && ready < 200; step++)
            {
                f.Now = step / 100.0;
                f.Scheduler.Tick();
            }
            Assert.AreEqual(200, ready);
            Assert.AreEqual(200, f.Requests.Count);
            Assert.AreEqual(8, f.Requests.Count(r => r.At == 0));
            for (int i = 0; i < f.Requests.Count; i++)
                Assert.LessOrEqual(i + 1, AssetFetchScheduler.Burst + f.Requests[i].At * AssetFetchScheduler.StartsPerSecond + 1e-8);
        }

        [Test]
        public void PendingRepliesNeverExceedFourInFlight()
        {
            using var f = new Fixture();
            for (int i = 0; i < 20; i++) f.Scheduler.Queue("asset-" + i, false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(4, f.Requests.Count);
            Assert.AreEqual(4, f.Scheduler.InFlight);
            for (int step = 0; step < 100; step++)
            {
                foreach (var request in f.Requests.Where(r => !r.Finished).ToArray()) f.Complete(request);
                f.Now += 0.05;
                f.Scheduler.Tick();
            }
            Assert.AreEqual(20, f.Requests.Count);
            Assert.AreEqual(4, f.Maximum);
            Assert.AreEqual(0, f.Scheduler.InFlight);
        }

        [Test]
        public void NamesShareBytesAcrossConsumersAndLateCacheHits()
        {
            using var f = new Fixture();
            var bytes = new byte[] { 3, 2, 1 };
            var received = new List<byte[]>();
            f.Scheduler.Queue("shared", false, p => received.Add(p.Bytes), null);
            f.Scheduler.Queue("shared", true, p => received.Add(p.Bytes), null);
            f.Scheduler.Tick();
            Assert.AreEqual(1, f.Requests.Count);
            f.Complete(f.Requests[0], bytes);
            Assert.AreEqual(2, received.Count);
            Assert.IsTrue(received.All(b => ReferenceEquals(bytes, b)));
            Assert.AreEqual(AssetFetchState.Ready, f.Scheduler.StateOf("shared"));
            Assert.AreEqual(1, f.Requests.Count);
        }

        [Test]
        public void ReadyEntriesDropTheirBytesAndALateConsumerFetchesAgain()
        {
            using var f = new Fixture();
            byte[] seen = null;
            f.Scheduler.Queue("once", false, p => seen = p.Bytes, null);
            f.Scheduler.Tick();
            var bytes = new byte[] { 9 };
            f.Complete(f.Requests[0], bytes);
            Assert.AreSame(bytes, seen, "listeners still receive the bytes");
            byte[] late = null;
            f.Scheduler.Queue("once", false, p => late = p.Bytes, null);
            Assert.IsNull(late, "the scheduler no longer holds the bytes");
            f.Scheduler.Tick();
            Assert.AreEqual(2, f.Requests.Count, "a consumer that arrives late asks again instead of getting null bytes");
            var fresh = new byte[] { 8 };
            f.Complete(f.Requests[1], fresh);
            Assert.AreSame(fresh, late);
        }

        [Test]
        public void RateLimitsAndTimeoutsGetExactlyFourPacedRetries()
        {
            using var f = new Fixture();
            int failed = 0;
            f.Scheduler.Queue("busy", false, null, _ => failed++);
            double[] starts = { 0, 0.25, 0.75, 1.75, 3.75 };
            for (int attempt = 0; attempt < starts.Length; attempt++)
            {
                if (attempt > 0)
                {
                    f.Now = starts[attempt] - 0.000001;
                    f.Scheduler.Tick();
                    Assert.AreEqual(attempt, f.Requests.Count);
                }
                f.Now = starts[attempt];
                f.Scheduler.Tick();
                Assert.AreEqual(attempt + 1, f.Requests.Count);
                f.Fail(f.Requests.Last(), retryable: true);
            }
            Assert.AreEqual(1, failed);
            Assert.AreEqual(AssetFetchState.TerminalFailed, f.Scheduler.StateOf("busy"));
            f.Now = 100;
            f.Scheduler.Tick();
            f.Scheduler.Queue("busy", false, null, _ => failed++);
            Assert.AreEqual(5, f.Requests.Count);
            Assert.AreEqual(2, failed, "late consumers receive the same terminal result");
        }

        [Test]
        public void PermanentRefusalsDoNotRetryAndResetAllowsAFreshAttempt()
        {
            using var f = new Fixture();
            int failures = 0;
            f.Scheduler.Queue("missing", false, null, _ => failures++);
            f.Scheduler.Tick();
            f.Fail(f.Requests[0], retryable: false);
            f.Now = 20;
            f.Scheduler.Tick();
            Assert.AreEqual(1, failures);
            Assert.AreEqual(1, f.Requests.Count);
            f.Scheduler.Reset();
            f.Scheduler.Queue("missing", false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(2, f.Requests.Count);
        }

        [Test]
        public void TerrainGoesFirstAndOrdinaryAssetsAreNotStarved()
        {
            using var f = new Fixture();
            for (int i = 0; i < 200; i++) f.Scheduler.Queue("picture-" + i, false, null, null);
            for (int i = 0; i < 3; i++) f.Scheduler.Queue("terrain-" + i, true, null, null);
            f.Scheduler.Tick();
            Assert.That(f.Requests.Select(r => r.Name), Is.EqualTo(new[] { "terrain-0", "terrain-1", "picture-0", "terrain-2" }));
        }

        [Test]
        public void OldGenerationRepliesCannotPopulateAWorldThatReusesTheName()
        {
            using var f = new Fixture();
            int oldReady = 0;
            byte[] actual = null;
            f.Scheduler.Queue("same", false, _ => oldReady++, null);
            f.Scheduler.Tick();
            var old = f.Requests[0];
            f.Scheduler.Reset();
            Assert.IsFalse(old.Cancellation.IsCancellationRequested, "the same connection is still answering it");
            f.Scheduler.Queue("same", false, p => actual = p.Bytes, null);
            f.Scheduler.Tick();
            old.Ready(new AssetPayload(new byte[] { 1 }));
            old.Failed(new AssetFetchFailure("late timeout", true));
            Assert.AreEqual(0, oldReady);
            Assert.IsNull(actual);
            Assert.AreEqual(1, f.Scheduler.InFlight, "the old request settled, the new one is in flight");
            var fresh = new byte[] { 2 };
            f.Complete(f.Requests[1], fresh);
            Assert.AreSame(fresh, actual);
            Assert.AreEqual(0, f.Scheduler.InFlight);
        }

        [Test]
        public void DisposalCancelsPendingWorkAndIgnoresLaterReplies()
        {
            using var f = new Fixture();
            int called = 0;
            f.Scheduler.Queue("first", false, _ => called++, _ => called++);
            f.Scheduler.Tick();
            f.Scheduler.Queue("queued", false, _ => called++, _ => called++);
            f.Scheduler.Dispose();
            Assert.IsTrue(f.Requests[0].Cancellation.IsCancellationRequested);
            f.Requests[0].Ready(new AssetPayload(new byte[] { 1 }));
            f.Scheduler.Tick();
            Assert.AreEqual(0, called);
            Assert.AreEqual(0, f.Scheduler.Count);
            Assert.AreEqual(1, f.Requests.Count);
        }

        [Test]
        public void ConnectionLossIsARetryableFailureLikeATimeout()
        {
            var lost = WorldSession.FailureOf(new TinyverseConnectionException("closed"));
            Assert.IsTrue(lost.HasValue);
            Assert.IsTrue(lost.Value.Retryable);
            Assert.IsTrue(WorldSession.FailureOf(new TimeoutException()).Value.Retryable);
            Assert.IsFalse(WorldSession.FailureOf(new OperationCanceledException()).Value.Retryable);
            Assert.IsNull(WorldSession.FailureOf(new InvalidOperationException()), "a bug is not a request outcome");
        }

        [Test]
        public void OldGenerationRequestsKeepTheirSlotsUntilTheySettle()
        {
            using var f = new Fixture();
            for (int i = 0; i < 4; i++) f.Scheduler.Queue("old-" + i, false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(4, f.Requests.Count);
            f.Scheduler.Reset();
            Assert.AreEqual(4, f.Scheduler.InFlight, "the server is still answering them");
            for (int i = 0; i < 4; i++) f.Scheduler.Queue("new-" + i, false, null, null);
            f.Now = 5;
            f.Scheduler.Tick();
            Assert.AreEqual(4, f.Requests.Count, "no slot is free");
            f.Complete(f.Requests[0]); // its reply arrives and is discarded
            Assert.AreEqual(3, f.Scheduler.InFlight);
            f.Scheduler.Tick();
            Assert.AreEqual(5, f.Requests.Count);
            Assert.AreEqual("new-0", f.Requests[4].Name);
            Assert.AreEqual(4, f.Scheduler.InFlight);
            f.Requests[1].Failed(new AssetFetchFailure("again", true)); // a second result of a settled slot is ignored
            f.Requests[1].Failed(new AssetFetchFailure("again", true));
            Assert.AreEqual(3, f.Scheduler.InFlight, "a request settles once");
        }

        [Test]
        public void ASameConnectionResetKeepsTheTokenBucketButANewConnectionRefillsIt()
        {
            using var f = new Fixture { Immediate = true };
            for (int i = 0; i < 30; i++) f.Scheduler.Queue("a-" + i, false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(8, f.Requests.Count);
            f.Scheduler.Reset();
            for (int i = 0; i < 30; i++) f.Scheduler.Queue("b-" + i, false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(8, f.Requests.Count, "the budget is spent; a Welcome does not refill it");
            f.Now = 0.25; // three starts' worth
            f.Scheduler.Tick();
            Assert.AreEqual(11, f.Requests.Count);
            f.Scheduler.Reset(newConnection: true);
            for (int i = 0; i < 30; i++) f.Scheduler.Queue("c-" + i, false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(19, f.Requests.Count, "a new connection starts with a full burst");
        }

        [Test]
        public void ANewConnectionCancelsAndFreesOldRequestsWhoseLateRepliesAreIgnored()
        {
            using var f = new Fixture();
            for (int i = 0; i < 4; i++) f.Scheduler.Queue("old-" + i, false, null, null);
            f.Scheduler.Tick();
            var old = f.Requests.ToArray();
            f.Scheduler.Reset(newConnection: true);
            Assert.IsTrue(old[0].Cancellation.IsCancellationRequested);
            Assert.AreEqual(0, f.Scheduler.InFlight);
            f.Scheduler.Queue("new", false, null, null);
            f.Scheduler.Tick();
            Assert.AreEqual(1, f.Scheduler.InFlight);
            foreach (var r in old) r.Failed(new AssetFetchFailure("cancelled"));
            Assert.AreEqual(1, f.Scheduler.InFlight, "a request of the old connection does not free a new slot");
        }

        [Test]
        public void AThrowingListenerDoesNotSkipTheOthersOnSuccessOrFailure()
        {
            using var f = new Fixture();
            var called = new List<string>();
            f.Scheduler.Queue("x", false, _ => called.Add("r1"), _ => called.Add("f1"));
            f.Scheduler.Queue("x", false, _ => throw new InvalidOperationException("boom-ready"), _ => throw new InvalidOperationException("boom-failed"));
            f.Scheduler.Queue("x", false, _ => called.Add("r3"), _ => called.Add("f3"));
            f.Scheduler.Tick();
            LogAssert.Expect(LogType.Exception, new Regex("boom-ready"));
            f.Complete(f.Requests[0]);
            CollectionAssert.AreEqual(new[] { "r1", "r3" }, called);

            called.Clear();
            f.Scheduler.Queue("y", false, _ => called.Add("r1"), _ => called.Add("f1"));
            f.Scheduler.Queue("y", false, null, _ => throw new InvalidOperationException("boom-failed"));
            f.Scheduler.Queue("y", false, _ => called.Add("r3"), _ => called.Add("f3"));
            f.Scheduler.Tick();
            LogAssert.Expect(LogType.Exception, new Regex("boom-failed"));
            f.Fail(f.Requests[1], retryable: false);
            CollectionAssert.AreEqual(new[] { "f1", "f3" }, called);
        }

        [Test]
        public void ASessionThatEndsDuringTheCallsStopsTheRemainingListeners()
        {
            using var f = new Fixture();
            var called = new List<string>();
            f.Scheduler.Queue("t", true, _ => { called.Add("first"); f.Scheduler.Reset(newConnection: true); }, null);
            f.Scheduler.Queue("t", false, _ => called.Add("second"), null);
            f.Scheduler.Tick();
            f.Complete(f.Requests[0]);
            CollectionAssert.AreEqual(new[] { "first" }, called);

            called.Clear();
            f.Scheduler.Queue("u", true, null, _ => { called.Add("first"); f.Scheduler.Dispose(); });
            f.Scheduler.Queue("u", false, null, _ => called.Add("second"));
            f.Scheduler.Tick();
            f.Fail(f.Requests[1], retryable: false);
            CollectionAssert.AreEqual(new[] { "first" }, called);
        }

        [Test]
        public void AClockThatStepsBackIsNotCreditedTwice()
        {
            using var f = new Fixture { Immediate = true };
            for (int i = 0; i < 60; i++) f.Scheduler.Queue("n-" + i, false, null, null);
            f.Now = 10;
            f.Scheduler.Tick();
            Assert.AreEqual(8, f.Requests.Count, "the burst, nothing more");
            f.Now = 5;
            f.Scheduler.Tick();
            f.Now = 10;
            f.Scheduler.Tick();
            Assert.AreEqual(8, f.Requests.Count, "the interval from 5 to 10 was already credited");
            f.Now = 10.25;
            f.Scheduler.Tick();
            Assert.AreEqual(11, f.Requests.Count);
        }

        [Test]
        public void TwoHundredNamesWithHeldRepliesAreBoundByTheFourInFlightLimit()
        {
            using var f = new Fixture();
            int ready = 0;
            for (int i = 0; i < 200; i++) f.Scheduler.Queue("asset-" + i, false, _ => ready++, null);
            double hold = 0.5; // four slots over half a second is 8/s, below the bucket's 15/s
            int step = 0;
            for (; step <= 6000 && ready < 200; step++)
            {
                f.Now = step / 100.0;
                foreach (var r in f.Requests.Where(r => !r.Finished && f.Now - r.At >= hold).ToArray()) f.Complete(r);
                f.Scheduler.Tick();
                Assert.LessOrEqual(f.Scheduler.InFlight, AssetFetchScheduler.MaxInFlight);
            }
            Assert.AreEqual(200, ready);
            Assert.AreEqual(4, f.Maximum);
            Assert.GreaterOrEqual(f.Now, 24.0, "200 requests, four at a time, half a second each: the bucket alone would take 13 s");
        }
    }
}
