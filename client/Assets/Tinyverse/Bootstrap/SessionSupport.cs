using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Tinyverse.Avatars;
using Tinyverse.Net;
using Tinyverse.UI;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// What the glue classes may read of the session that owns them: its identity and role, the own avatar and the
    /// people. Read-only; the session itself decides when any of it changes.
    /// </summary>
    internal interface ISessionView
    {
        P.Welcome Welcome { get; }
        P.Role Role { get; }
        string UserId { get; }
        ulong OwnAvatarId { get; }
        string WorldName { get; }
        int WelcomeCount { get; }
        bool SnapshotComplete { get; }
        LocalAvatar LocalAvatar { get; }
        OrbitCamera Orbit { get; }
        IReadOnlyDictionary<ulong, RemoteAvatar> RemoteAvatars { get; }
        IReadOnlyDictionary<ulong, P.AvatarInfo> People { get; }
        /// <summary>The session has been disposed: replies still on their way must be dropped.</summary>
        bool IsDisposed { get; }
    }

    /// <summary>
    /// The event subscriptions of a session and its glue. They are all undone together, first thing when the session
    /// is disposed, before the connection is closed.
    /// </summary>
    internal sealed class Subscriptions
    {
        readonly List<Action> undo = new List<Action>();

        public void On<T>(Action<T> add, Action<T> remove, T handler)
        {
            add(handler);
            undo.Add(() => remove(handler));
        }

        /// <summary>Registers the undoing of a subscription that was made some other way.</summary>
        public void Add(Action remove) => undo.Add(remove);

        public void UnsubscribeAll()
        {
            foreach (var u in undo)
            {
                try { u(); } catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
            undo.Clear();
        }
    }

    /// <summary>
    /// Requests whose refusal is reported by the code awaiting them, not by the generic error toast: the session's
    /// error handler skips every seq in <see cref="Handled"/>.
    /// </summary>
    internal sealed class SessionRequests
    {
        readonly TinyverseConnection conn;
        readonly ISessionView view;
        readonly Action<string, ToastKind> toast;

        /// <summary>Seqs of requests whose errors are reported by the code awaiting them.</summary>
        public readonly HashSet<uint> Handled = new HashSet<uint>();

        // Requests that ended without their reply, by a timeout or a cancellation (SPEC_ANDROID_REVIEW_FOLLOWUP AR1,
        // SPEC_ANDROID_RELEASE_FIXES AF6). The reply may still come on this link, and it belongs to that request: it
        // is dropped quietly, so a late refusal reaches neither the error toast nor a retry. A request that was
        // answered (success or refusal) or lost with its link leaves nothing here, so ordinary settlements cannot
        // displace an entry. An entry goes when its reply arrives or the link ends. The bound is enforced at
        // admission (A5): a request is only sent while the claimed and the abandoned requests together are fewer
        // than MaxUnresolved, so no entry is ever evicted and every admitted request keeps its ownership until its
        // reply or the end of the link.
        public const int MaxUnresolved = 1024;
        readonly SortedSet<uint> abandoned = new SortedSet<uint>();

        public SessionRequests(TinyverseConnection conn, ISessionView view, Action<string, ToastKind> toast)
        {
            this.conn = conn;
            this.view = view;
            this.toast = toast;
        }

        /// <summary>Whether a request that ended with this exception can still be answered on the link.</summary>
        public static bool ReplyMayStillCome(Exception e) => e is TimeoutException || e is OperationCanceledException;

        /// <summary>
        /// Ends a request claimed in <see cref="Handled"/>. When it ended without its reply
        /// (<paramref name="replyMayStillCome"/>), the reply that still comes for it is dropped.
        /// </summary>
        public void Release(uint seq, bool replyMayStillCome = false)
        {
            if (seq == 0) return;
            Handled.Remove(seq);
            if (!replyMayStillCome) return;
            abandoned.Add(seq);
        }

        /// <summary>The message shown when a request is not sent because too many are still owed a reply.</summary>
        public const string BusyMessage = "Too many requests are waiting for the server. Wait a moment and try again.";

        /// <summary>
        /// Admission: whether one more request may be sent now. Callers check this before <c>RequestAsync</c> and,
        /// when false, report <see cref="BusyMessage"/> instead of sending. Requests in flight and requests that
        /// ended without their reply both count until they are answered or the link ends.
        /// </summary>
        public bool CanAdmit => Handled.Count + abandoned.Count < MaxUnresolved;

        /// <summary>Whether <paramref name="seq"/> is a request that ended without its reply.</summary>
        public bool IsAbandoned(uint seq) => seq != 0 && abandoned.Contains(seq);

        /// <summary>Its reply has come: forgets the request. True if it was one that ended without its reply.</summary>
        public bool Reclaim(uint seq) => seq != 0 && abandoned.Remove(seq);

        /// <summary>Forgets the unanswered requests, when the link they belonged to is gone.</summary>
        public void ForgetAbandoned() => abandoned.Clear();

        /// <summary>How many requests that ended without their reply are remembered (for tests).</summary>
        public int AbandonedCount => abandoned.Count;

        /// <summary>
        /// Sends a request and reports a refusal through <paramref name="onError"/> (default: a toast)
        /// instead of the generic error toast.
        /// </summary>
        public async void Request(P.ClientMessage message, Action<P.ServerMessage> onReply, Action<string> onError = null, Func<P.ErrorCode, string, string> describe = null)
        {
            if (!CanAdmit)
            {
                if (onError != null) onError(BusyMessage);
                else toast(BusyMessage, ToastKind.Error);
                return;
            }
            Task<P.ServerMessage> task = conn.RequestAsync(message);
            uint seq = message.Seq;
            if (seq != 0) Handled.Add(seq);
            bool replyMayStillCome = false;
            try
            {
                var reply = await task;
                if (view.IsDisposed) return;
                onReply?.Invoke(reply);
            }
            catch (TinyverseServerException e)
            {
                if (view.IsDisposed) return;
                string text = describe != null ? describe(e.Code, e.ServerMessage) : ErrorText.Describe(e.Code, e.ServerMessage);
                if (onError != null) onError(text);
                else toast(text, ToastKind.Error);
            }
            catch (Exception e)
            {
                replyMayStillCome = ReplyMayStillCome(e);
                if (view.IsDisposed) return;
                string text = e is TimeoutException ? "The server did not answer in time." : e.Message;
                if (onError != null) onError(text);
                else toast(text, ToastKind.Error);
            }
            finally
            {
                Release(seq, replyMayStillCome);
            }
        }
    }
}
