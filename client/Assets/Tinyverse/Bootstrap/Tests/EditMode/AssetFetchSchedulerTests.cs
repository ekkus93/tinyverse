using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;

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
            f.Scheduler.Queue("shared", false, p => received.Add(p.Bytes), null);
            Assert.AreEqual(3, received.Count);
            Assert.IsTrue(received.All(b => ReferenceEquals(bytes, b)));
            Assert.AreEqual(AssetFetchState.Ready, f.Scheduler.StateOf("shared"));
            Assert.AreEqual(1, f.Requests.Count);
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
            Assert.IsTrue(old.Cancellation.IsCancellationRequested);
            f.Scheduler.Queue("same", false, p => actual = p.Bytes, null);
            f.Scheduler.Tick();
            old.Ready(new AssetPayload(new byte[] { 1 }));
            old.Failed(new AssetFetchFailure("late timeout", true));
            Assert.AreEqual(0, oldReady);
            Assert.IsNull(actual);
            Assert.AreEqual(1, f.Scheduler.InFlight);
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
    }
}
