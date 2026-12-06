using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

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

        /// <summary>One started request. It holds its in-flight slot until it settles, even after a reset.</summary>
        sealed class Slot
        {
            public int Connection, Generation;
            public bool Settled;
        }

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
        int generation, connection, priorityStarts, current, stale;
        bool disposed, pumping;
        /// <summary>Requests started and not yet settled, including those of an older generation.</summary>
        public int InFlight => current + stale;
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
            if (e.State == AssetFetchState.Ready && e.Payload.Bytes == null)
            {
                // The bytes were dropped after the last listener ran; a late consumer starts a fresh fetch.
                e.State = AssetFetchState.Queued;
                e.Attempts = 0;
                e.RetryAt = 0;
                e.Order = order++;
                e.Waiters.Add((ready, failed));
            }
            else if (e.State == AssetFetchState.Ready) ready?.Invoke(e.Payload);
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
                last = Math.Max(last, now); // a clock that steps back must not credit the same interval twice
                while (!disposed && current + stale < MaxInFlight && tokens >= 1)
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
                    current++;
                    next.Attempts++;
                    next.State = AssetFetchState.InFlight;
                    var slot = new Slot { Connection = connection, Generation = generation };
                    fetch(next.Name, cancellation.Token,
                        payload => Complete(next, slot, payload), failure => Fail(next, slot, failure));
                }
            }
            finally { pumping = false; }
        }

        /// <summary>Settles a slot once. Returns true when the result belongs to the current generation.</summary>
        bool Settle(Slot slot)
        {
            if (disposed || slot.Settled) return false;
            slot.Settled = true;
            if (slot.Connection != connection) return false; // the reset already released this slot
            if (slot.Generation != generation) { stale--; return false; }
            current--;
            return true;
        }

        void Complete(Entry e, Slot slot, AssetPayload payload)
        {
            if (!Settle(slot) || e.State != AssetFetchState.InFlight) return;
            int epoch = generation;
            e.State = AssetFetchState.Ready;
            e.Payload = payload;
            var listeners = e.Waiters.ToArray();
            e.Waiters.Clear();
            foreach (var listener in listeners)
            {
                if (disposed || epoch != generation) return; // the session ended or reset during the calls
                try { listener.ready?.Invoke(payload); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
            if (!disposed && epoch == generation) e.Payload = default;
        }

        void Fail(Entry e, Slot slot, AssetFetchFailure failure)
        {
            if (!Settle(slot) || e.State != AssetFetchState.InFlight) return;
            int epoch = generation;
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
            foreach (var listener in listeners)
            {
                if (disposed || epoch != generation) return;
                try { listener.failed?.Invoke(failure); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        /// <summary>
        /// Discards every entry and starts a new generation. On the same connection (<paramref name="newConnection"/>
        /// false) requests already sent keep their slots until they settle and the token bucket carries over, because
        /// the server still counts them. A new connection cancels them and starts with a full burst.
        /// </summary>
        public void Reset(bool newConnection = false)
        {
            if (disposed) return;
            Clear(newConnection);
            if (newConnection) cancellation = new CancellationTokenSource();
        }

        void Clear(bool newConnection)
        {
            generation++;
            entries.Clear();
            stale += current;
            current = 0;
            priorityStarts = 0;
            order = 0;
            if (!newConnection) return;
            connection++;
            stale = 0;
            cancellation.Cancel();
            cancellation.Dispose();
            tokens = Burst;
            last = clock();
        }

        public void Dispose()
        {
            if (disposed) return;
            Clear(true);
            disposed = true;
        }
    }
}
