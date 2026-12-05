using System;
using System.Collections.Generic;
using System.Threading;

namespace Tinyverse.Bootstrap
{
    public enum AssetFetchState { Queued, InFlight, RetryWait, Ready, TerminalFailed }

    public readonly struct AssetPayload
    {
        public readonly byte[] Bytes;
        public AssetPayload(byte[] bytes) { Bytes = bytes; }
    }

    public readonly struct AssetFetchFailure
    {
        public readonly bool Retryable;
        public readonly string Message;
        public AssetFetchFailure(string message, bool retryable = false) { Message = message; Retryable = retryable; }
    }

    /// <summary>Main-thread, generation-scoped raw asset cache and paced request queue.</summary>
    public sealed class AssetFetchScheduler : IDisposable
    {
        public const int MaxInFlight = 4;
        public const double StartsPerSecond = 15, Burst = 8;
        static readonly double[] Backoff = { 0.25, 0.5, 1, 2 };
        public delegate void Fetch(string name, CancellationToken cancellation,
            Action<AssetPayload> ready, Action<AssetFetchFailure> failed);

        sealed class Entry
        {
            public string Name;
            public bool Priority;
            public long Order;
            public int Attempts;
            public double RetryAt;
            public AssetFetchState State;
            public AssetPayload Payload;
            public AssetFetchFailure Failure;
            public readonly List<(Action<AssetPayload> ready, Action<AssetFetchFailure> failed)> Waiters =
                new List<(Action<AssetPayload>, Action<AssetFetchFailure>)>();
        }

        readonly Func<double> clock;
        readonly Fetch fetch;
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        CancellationTokenSource cancellation = new CancellationTokenSource();
        double tokens = Burst, last;
        long order;
        int generation, priorityStarts;
        bool disposed, pumping;
        public int InFlight { get; private set; }
        public int Count => entries.Count;
        public AssetFetchState? StateOf(string name) => entries.TryGetValue(name, out var e) ? e.State : (AssetFetchState?)null;

        public AssetFetchScheduler(Func<double> clock, Fetch fetch)
        {
            this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
            this.fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
            last = clock();
        }

        public void Queue(string name, bool terrain, Action<AssetPayload> ready, Action<AssetFetchFailure> failed)
        {
            if (disposed) return;
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("An asset needs a name.", nameof(name));
            if (!entries.TryGetValue(name, out var e))
            {
                e = new Entry { Name = name, Order = order++, State = AssetFetchState.Queued };
                entries.Add(name, e);
            }
            e.Priority |= terrain;
            if (e.State == AssetFetchState.Ready) ready?.Invoke(e.Payload);
            else if (e.State == AssetFetchState.TerminalFailed) failed?.Invoke(e.Failure);
            else e.Waiters.Add((ready, failed));
        }

        public void Tick()
        {
            if (disposed || pumping) return;
            pumping = true;
            try
            {
                double now = clock();
                tokens = Math.Min(Burst, tokens + Math.Max(0, now - last) * StartsPerSecond);
                last = now;
                while (!disposed && InFlight < MaxInFlight && tokens >= 1)
                {
                    Entry urgent = null, ordinary = null;
                    foreach (var e in entries.Values)
                    {
                        if (e.State != AssetFetchState.Queued && e.State != AssetFetchState.RetryWait) continue;
                        if (e.RetryAt > now) continue;
                        if (e.Priority) { if (urgent == null || e.Order < urgent.Order) urgent = e; }
                        else if (ordinary == null || e.Order < ordinary.Order) ordinary = e;
                    }
                    // Ground gets priority, with an ordinary request at least every third start.
                    var next = urgent != null && (ordinary == null || priorityStarts < 2) ? urgent : ordinary;
                    if (next == null) break;
                    priorityStarts = next.Priority ? priorityStarts + 1 : 0;
                    tokens--;
                    InFlight++;
                    next.Attempts++;
                    next.State = AssetFetchState.InFlight;
                    int epoch = generation;
                    fetch(next.Name, cancellation.Token,
                        payload => Complete(next, epoch, payload), failure => Fail(next, epoch, failure));
                }
            }
            finally { pumping = false; }
        }

        void Complete(Entry e, int epoch, AssetPayload payload)
        {
            if (disposed || epoch != generation || e.State != AssetFetchState.InFlight) return;
            InFlight--;
            e.State = AssetFetchState.Ready;
            e.Payload = payload;
            var listeners = e.Waiters.ToArray();
            e.Waiters.Clear();
            foreach (var listener in listeners) listener.ready?.Invoke(payload);
        }

        void Fail(Entry e, int epoch, AssetFetchFailure failure)
        {
            if (disposed || epoch != generation || e.State != AssetFetchState.InFlight) return;
            InFlight--;
            if (failure.Retryable && e.Attempts <= Backoff.Length)
            {
                e.RetryAt = clock() + Backoff[e.Attempts - 1];
                e.State = AssetFetchState.RetryWait;
                return;
            }
            e.State = AssetFetchState.TerminalFailed;
            e.Failure = failure;
            var listeners = e.Waiters.ToArray();
            e.Waiters.Clear();
            foreach (var listener in listeners) listener.failed?.Invoke(failure);
        }

        public void Reset()
        {
            if (disposed) return;
            Clear();
            cancellation = new CancellationTokenSource();
        }

        void Clear()
        {
            generation++;
            cancellation.Cancel();
            cancellation.Dispose();
            entries.Clear();
            InFlight = priorityStarts = 0;
            order = 0;
            tokens = Burst;
            last = clock();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Clear();
        }
    }
}
