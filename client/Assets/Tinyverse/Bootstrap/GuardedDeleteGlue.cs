using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Tinyverse.Building;
using Tinyverse.Net;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The deletions the build history asks for (undo of a create or duplicate, redo of a delete): sent guarded, so
    /// that exactly the recorded members go or nothing does, and settled against the registry when the server does
    /// not answer.
    /// </summary>
    internal sealed class GuardedDeleteGlue
    {
        readonly TinyverseConnection conn;
        readonly ISessionView view;
        readonly ObjectRegistry objects;
        readonly SessionRequests requests;
        readonly Func<BuildController> build;
        readonly Action<ulong> beforeObjectDelete;

        public GuardedDeleteGlue(TinyverseConnection conn, ISessionView view, ObjectRegistry objects, SessionRequests requests,
            Func<BuildController> build, Action<ulong> beforeObjectDelete)
        {
            this.conn = conn;
            this.view = view;
            this.objects = objects;
            this.requests = requests;
            this.build = build;
            this.beforeObjectDelete = beforeObjectDelete;
        }

        /// <summary>
        /// Undo of a create or duplicate, redo of a delete: removes exactly the recorded members, or nothing. An
        /// ordinary ObjectDelete is never the fallback: it would delete whatever group the object is in now, and a
        /// server without the guard answers BAD_REQUEST and deletes nothing.
        /// </summary>
        public void OnRequested(ulong anchor, IReadOnlyList<ulong> expected)
        {
            // The server refuses a set without the anchor with the same INVALID_ARGUMENT as a changed group; never send
            // one, so that code answering this request always means "the group changed".
            if (!expected.Contains(anchor))
            {
                build()?.NotifyGuardedDeleteRefused(anchor, "Nothing was deleted: the undo history lost track of these objects.");
                return;
            }
            foreach (var member in expected) beforeObjectDelete(member);
            Send(anchor, new List<ulong>(expected));
        }

        /// <summary>
        /// How long an unanswered guarded delete waits for the registry to settle (a later request answered, or a
        /// fresh snapshot after a reconnect) before it is put back as "not known".
        /// </summary>
        public TimeSpan SettleTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>The radius of the Observe sent as a barrier: the reply's content is not used, so keep it small.</summary>
        const float BarrierRadius = 0.01f;

        async void Send(ulong anchor, List<ulong> expected)
        {
            var guarded = new P.ObjectDeleteGuarded { Id = anchor };
            guarded.ExpectedIds.AddRange(expected);
            var message = new P.ClientMessage { ObjectDeleteGuarded = guarded };
            int welcome = view.WelcomeCount;
            if (!requests.CanAdmit)
            {
                build()?.NotifyGuardedDeleteRefused(anchor, "Nothing was deleted: " + SessionRequests.BusyMessage);
                return;
            }
            Task<P.ServerMessage> task = conn.RequestAsync(message);
            if (task.IsFaulted)
            {
                // Never sent (not connected): certainly nothing was deleted.
                build()?.NotifyGuardedDeleteRefused(anchor, "Nothing was deleted: not connected to the server.");
                return;
            }
            uint seq = message.Seq;
            requests.Handled.Add(seq);
            // A refusal that arrives after the timeout is still the answer; the generic error toast stays quiet for it.
            P.Error late = null;
            bool replyMayStillCome = false;
            Action<P.Error, uint> onLate = (e, replyTo) => { if (replyTo == seq) late = e; };
            conn.Error += onLate;
            try
            {
                GuardedDeleteOutcome unanswered;
                bool answered = false;
                try
                {
                    await task;
                    if (view.IsDisposed || build() == null) return;
                    // The objects' deletion arrives as events and settles the history once all are gone.
                    if (build().NotifyGuardedDeleteAnswered(anchor)) return;
                    // Its removals are still on their way: wait for them, bounded.
                    var wait = System.Diagnostics.Stopwatch.StartNew();
                    while (!view.IsDisposed && build() != null && wait.Elapsed < SettleTimeout)
                    {
                        await Task.Delay(50);
                        if (view.IsDisposed || build() == null) return;
                        if (build().NotifyGuardedDeleteAnswered(anchor)) return;
                    }
                    answered = true;
                    unanswered = GuardedDeleteOutcome.NoAnswer;
                }
                catch (TinyverseServerException e)
                {
                    if (view.IsDisposed) return;
                    build()?.NotifyGuardedDeleteRefused(anchor, Refusal(P.ClientMessage.BodyOneofCase.ObjectDeleteGuarded, e.Code, e.ServerMessage));
                    return;
                }
                catch (TimeoutException) { unanswered = GuardedDeleteOutcome.NoAnswer; replyMayStillCome = true; }
                catch (TinyverseConnectionException) { unanswered = GuardedDeleteOutcome.ConnectionLost; }
                catch (Exception e)
                {
                    if (view.IsDisposed) return;
                    build()?.NotifyGuardedDeleteRefused(anchor, "Nothing was deleted: " + e.Message);
                    return;
                }
                if (view.IsDisposed || build() == null || !build().NotifyGuardedDeleteUnanswered(anchor)) return;
                Debug.Log($"[Session] guarded delete of {anchor} {(answered ? "answered, removals missing" : "unanswered")} ({unanswered}); waiting for the registry to settle");

                var outcome = await Settle(expected, welcome);
                if (view.IsDisposed || build() == null) return;
                if (late != null && !answered)
                    build().NotifyGuardedDeleteRefused(anchor, Refusal(P.ClientMessage.BodyOneofCase.ObjectDeleteGuarded, late.Code, late.Message));
                // After a refusal the steps are already back and this does nothing; otherwise it decides.
                build().NotifyGuardedDeleteSettled(anchor, outcome, answered);
            }
            finally
            {
                conn.Error -= onLate;
                requests.Release(seq, replyMayStillCome);
            }
        }

        /// <summary>
        /// After a guarded delete got no answer, waits until the registry is known to be current, then says whether
        /// the objects are gone. Current means: a request sent after the guarded delete on the same connection was
        /// answered (the server handles one connection's requests in order and writes their events and replies in
        /// that order, so the deletion's events or refusal came first), or, after a reconnect, the new snapshot is
        /// complete. Bounded by <see cref="SettleTimeout"/>.
        /// </summary>
        async Task<GuardedDeleteOutcome> Settle(List<ulong> expected, int welcome)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var bound = SettleTimeout;
            bool lost = false;
            while (!view.IsDisposed && clock.Elapsed < bound)
            {
                if (view.WelcomeCount != welcome)
                {
                    // Reconnected: the old connection's answers are gone, but the new snapshot is a fresh confirmation.
                    lost = true;
                    if (view.SnapshotComplete && conn.State == Net.ConnectionState.Connected) return Present(expected);
                }
                else if (conn.State == Net.ConnectionState.Connected)
                {
                    try
                    {
                        // Observe goes through the world (Ping is answered without it), so its answer comes after the delete's.
                        await conn.RequestAsync(new P.ClientMessage { Observe = new P.Observe { Radius = BarrierRadius } }, bound - clock.Elapsed);
                        return Present(expected);
                    }
                    catch (TinyverseServerException e) when (e.Code == P.ErrorCode.RateLimited) { } // refused before the world: ask again
                    catch (TinyverseServerException) { return Present(expected); } // the world answered
                    catch (TimeoutException) { break; }
                    catch (TinyverseConnectionException) { lost = true; }
                }
                else lost = true;
                await Task.Delay(100);
            }
            return lost ? GuardedDeleteOutcome.ConnectionLost : GuardedDeleteOutcome.NoAnswer;
        }

        GuardedDeleteOutcome Present(List<ulong> expected)
        {
            // The guarded delete removes all of them or none: any left means it did not happen.
            foreach (var id in expected)
                if (objects.Contains(id)) return GuardedDeleteOutcome.StillThere;
            return GuardedDeleteOutcome.Deleted;
        }

        /// <summary>
        /// What a refused history deletion tells the user, decided by the request kind and the error code, never the
        /// message text; the server's message follows as detail. An INVALID_ARGUMENT answering an
        /// <c>ObjectDeleteGuarded</c> means its group is no longer the expected set (the only other cause, a set
        /// without the anchor, is never sent). BAD_REQUEST is a server that does not know the message.
        /// </summary>
        public static string Refusal(P.ClientMessage.BodyOneofCase kind, P.ErrorCode code, string message)
        {
            string detail = string.IsNullOrWhiteSpace(message) ? "" : " (" + message.Trim() + ")";
            if (kind == P.ClientMessage.BodyOneofCase.ObjectDeleteGuarded && code == P.ErrorCode.InvalidArgument)
                return "Can't undo or redo this: the objects' link group changed since (someone linked or unlinked them). Nothing was deleted." + detail;
            if (kind == P.ClientMessage.BodyOneofCase.ObjectDeleteGuarded && code == P.ErrorCode.BadRequest)
                return "This server is too old to undo or redo a creation or deletion safely, so nothing was deleted. Ask its owner to update it." + detail;
            return "Nothing was deleted: " + ErrorText.Describe(code, message);
        }
    }
}
