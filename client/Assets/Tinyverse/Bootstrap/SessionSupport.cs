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

        // Requests that have ended, by a reply, a timeout, a cancellation or a lost link (SPEC_ANDROID_REVIEW_FOLLOWUP
        // AR1). A reply that comes after its request ended belongs to that request and is dropped quietly, so a late
        // refusal reaches neither the error toast nor a retry. The newest MaxSettled are kept, and the set is cleared
        // when the link changes: a new link never answers the old one's seqs.
        const int MaxSettled = 256;
        readonly HashSet<uint> settled = new HashSet<uint>();
        readonly Queue<uint> settledOrder = new Queue<uint>();

        public SessionRequests(TinyverseConnection conn, ISessionView view, Action<string, ToastKind> toast)
        {
            this.conn = conn;
            this.view = view;
            this.toast = toast;
        }

        /// <summary>Ends a request claimed in <see cref="Handled"/>: a reply that still comes for it is dropped.</summary>
        public void Release(uint seq)
        {
            if (seq == 0) return;
            Handled.Remove(seq);
            if (!settled.Add(seq)) return;
            settledOrder.Enqueue(seq);
            if (settledOrder.Count > MaxSettled) settled.Remove(settledOrder.Dequeue());
        }

        /// <summary>Whether <paramref name="seq"/> is a request that has already ended.</summary>
        public bool IsSettled(uint seq) => seq != 0 && settled.Contains(seq);

        /// <summary>Forgets the ended requests, when the link they belonged to is gone.</summary>
        public void ForgetSettled()
        {
            settled.Clear();
            settledOrder.Clear();
        }

        /// <summary>How many ended requests are remembered (for tests).</summary>
        public int SettledCount => settled.Count;

        /// <summary>
        /// Sends a request and reports a refusal through <paramref name="onError"/> (default: a toast)
        /// instead of the generic error toast.
        /// </summary>
        public async void Request(P.ClientMessage message, Action<P.ServerMessage> onReply, Action<string> onError = null, Func<P.ErrorCode, string, string> describe = null)
        {
            Task<P.ServerMessage> task = conn.RequestAsync(message);
            uint seq = message.Seq;
            if (seq != 0) Handled.Add(seq);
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
                if (view.IsDisposed) return;
                string text = e is TimeoutException ? "The server did not answer in time." : e.Message;
                if (onError != null) onError(text);
                else toast(text, ToastKind.Error);
            }
            finally
            {
                Release(seq);
            }
        }
    }
}
