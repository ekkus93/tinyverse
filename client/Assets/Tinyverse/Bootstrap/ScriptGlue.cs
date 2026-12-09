using System;
using System.Collections.Generic;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Touching objects and scripting: clicking touchable objects outside build mode, the script editor ⇄ network, and
    /// notices about scripts that failed while running.
    /// </summary>
    internal sealed class ScriptGlue
    {
        /// <summary>
        /// An outstanding ScriptGet or ScriptSet: the object it is about, whether it changes the script, and whether
        /// it is the glue's own (a fetch before a delete, a restore after an undo) rather than the editor's.
        /// </summary>
        readonly struct ScriptRequest
        {
            public readonly ulong ObjectId;
            public readonly bool IsSet;
            public readonly bool Background;

            public ScriptRequest(ulong objectId, bool isSet, bool background = false)
            {
                ObjectId = objectId;
                IsSet = isSet;
                Background = background;
            }
        }

        readonly TinyverseConnection conn;
        readonly UIRoot ui;
        readonly ISessionView view;
        readonly ObjectRegistry objects;
        readonly WornAvatars worn;
        readonly Action<string, ToastKind> toast;
        readonly Func<bool> touchAllowed;

        /// <summary>
        /// Script sources by object id, as the server last answered our own requests. Kept after an object is
        /// deleted (ids are never reused) so undoing the deletion can give the script back.
        /// </summary>
        readonly Dictionary<ulong, string> scriptSources = new Dictionary<ulong, string>();

        /// <summary>Script requests by seq. Their answer (ScriptInfo or Error) carries the seq as reply_to.</summary>
        readonly Dictionary<uint, ScriptRequest> scriptRequests = new Dictionary<uint, ScriptRequest>();
        /// <summary>Touches by seq, until their Ack or Error.</summary>
        readonly Dictionary<uint, ulong> touchRequests = new Dictionary<uint, ulong>();

        TouchController touch;
        GatedTouchInput touchInput;

        public ScriptGlue(TinyverseConnection conn, UIRoot ui, Camera camera, Transform root, ISessionView view, ObjectRegistry objects,
            WornAvatars worn, Subscriptions subs, Action<string, ToastKind> toast, Func<bool> touchAllowed,
            Tinyverse.World.ITouchInput inputOverride, TouchscreenGlue touchscreen)
        {
            this.conn = conn;
            this.ui = ui;
            this.view = view;
            this.objects = objects;
            this.worn = worn;
            this.toast = toast;
            this.touchAllowed = touchAllowed;
            subs.On<Action<P.ScriptInfo, uint>>(h => conn.ScriptInfo += h, h => conn.ScriptInfo -= h, OnScriptInfo);
            subs.On<Action<P.ServerMessage>>(h => conn.MessageReceived += h, h => conn.MessageReceived -= h, OnAnyMessage);

            if (camera != null)
            {
                var ownedTouchInput = inputOverride == null ? new InputSystemTouchInput() : null;
                touchscreen.TapTouchInput = ownedTouchInput;
                touchInput = new GatedTouchInput(inputOverride ?? ownedTouchInput, inputOverride == null,
                    p => ui != null && ui.IsPointerOverUIAt(p));
                touch = TouchController.Create(objects, camera, touchInput);
                touch.transform.SetParent(root, false);
                touch.ReferencePosition = () => view.LocalAvatar != null ? view.LocalAvatar.transform.position : camera.transform.position;
                touch.IsPointerBlocked = () => ui != null && (ui.IsTextInputFocused || ui.IsModalOpen || ui.Screen != UIScreen.Hud);
                touch.Touched += OnTouched;
                touch.WornTouched += OnWornTouched;
                touch.WornResolver = worn.TryResolve;
                touch.enabled = false;
            }

            if (ui == null) return;
            var editor = ui.Build.Script;
            subs.On<Action<ulong>>(h => editor.ScriptRequested += h, h => editor.ScriptRequested -= h,
                id => SendScriptRequest(id, new P.ClientMessage { ScriptGet = new P.ScriptGet { ObjectId = id } }, false));
            subs.On<Action<ulong, string>>(h => editor.SaveRequested += h, h => editor.SaveRequested -= h,
                (id, source) => SendScriptRequest(id, new P.ClientMessage { ScriptSet = new P.ScriptSet { ObjectId = id, Source = source ?? "" } }, true));
            subs.On<Action<ulong>>(h => editor.RemoveRequested += h, h => editor.RemoveRequested -= h,
                id => SendScriptRequest(id, new P.ClientMessage { ScriptSet = new P.ScriptSet { ObjectId = id, Source = "" } }, true));
        }

        /// <summary>Clicking touchable objects outside build mode; null without a camera.</summary>
        public TouchController Touch => touch;

        /// <summary>The host has scripting switched on in this world (from the latest Welcome).</summary>
        public bool ScriptsEnabled => view.Welcome?.World?.ScriptsEnabled ?? false;

        /// <summary>Touches sent to the server so far.</summary>
        public int TouchesSent { get; private set; }

        /// <summary>Script requests (get, save, remove) still waiting for their answer.</summary>
        public int PendingScriptRequests => scriptRequests.Count;

        /// <summary>Failures of running scripts pushed by the server so far.</summary>
        public int ScriptFailuresPushed { get; private set; }

        /// <summary>The script source of an object as last fetched or saved by this client, or null.</summary>
        public string KnownScriptSource(ulong id) => scriptSources.TryGetValue(id, out var s) ? s : null;

        public void Welcomed(P.Welcome w)
        {
            // Answers to requests of the previous connection never come: forget them.
            scriptRequests.Clear();
            touchRequests.Clear();
            var limits = w.Limits;
            if (touch != null)
                touch.TouchDistance = limits != null && limits.TouchRadius > 0f ? limits.TouchRadius : TouchController.DefaultTouchDistance;
            if (ui == null) return;
            var editor = ui.Build.Script;
            editor.MaxScriptBytes = limits != null ? (int)Math.Min(limits.MaxScriptBytes, int.MaxValue) : 0;
            editor.ScriptingEnabled = w.World?.ScriptsEnabled ?? false;
        }

        // ---------------------------------------------------------------- touch

        void OnTouched(ulong id) => SendTouch(id, 0);

        /// <summary>Sends a touch; for a worn item, <paramref name="member"/> is the member touched (SPEC 19.6.1).</summary>
        void SendTouch(ulong id, uint member)
        {
            if (!touchAllowed()) return;
            uint seq = conn.TouchObject(id, member);
            if (seq == 0)
            {
                toast("Not connected: the touch was not sent.", ToastKind.Warning);
                return;
            }
            touchRequests[seq] = id;
            TouchesSent++;
        }

        /// <summary>A click on a worn item: sent with the item's id, only if its script reacts to touches.</summary>
        void OnWornTouched(ulong itemId, uint member)
        {
            if (!WornAvatars.CanTouch(worn.FindWorn(itemId))) return;
            SendTouch(itemId, member);
        }

        void OnAnyMessage(P.ServerMessage m)
        {
            if (m.ReplyTo == 0 || m.BodyCase != P.ServerMessage.BodyOneofCase.Ack) return;
            touchRequests.Remove(m.ReplyTo);
        }

        /// <summary>The name to show for an object: its name, or "object N".</summary>
        public string ObjectLabel(ulong id)
        {
            if (objects.TryGet(id, out var d) && !string.IsNullOrWhiteSpace(d.Name)) return d.Name.Trim();
            var item = worn.FindWorn(id);
            return item != null && !string.IsNullOrWhiteSpace(item.Name) ? item.Name.Trim() : $"object {id}";
        }

        // ---------------------------------------------------------------- scripts

        void SendScriptRequest(ulong id, P.ClientMessage message, bool isSet, bool background = false)
        {
            uint seq = conn.Send(message);
            if (seq == 0)
            {
                if (background) return;
                // Not connected. A load waits for the reconnect, which starts the editor afresh; a save or
                // remove is given back to the editor so nothing seems to have happened.
                if (isSet) ui?.Build.Script.ShowRefusal(id, "Not connected: the script was not sent. Try again when the connection is back.");
                return;
            }
            scriptRequests[seq] = new ScriptRequest(id, isSet, background);
        }

        /// <summary>
        /// Called just before a delete of the object is sent: a scripted object's source is fetched first (the server
        /// answers in order, so the answer comes before the deletion) and kept for undo.
        /// </summary>
        public void BeforeObjectDelete(ulong id)
        {
            // Scripted, or one whose script we set ourselves (the server's flag may not have arrived yet).
            if ((objects.TryGet(id, out var d) && d.Scripted) || scriptSources.ContainsKey(id))
                SendScriptRequest(id, new P.ClientMessage { ScriptGet = new P.ScriptGet { ObjectId = id } }, false, background: true);
            else
                scriptSources.Remove(id);
        }

        /// <summary>An undo or redo recreated a scripted object: give it its script again.</summary>
        public void RestoreScript(ulong id, string source)
        {
            if (string.IsNullOrEmpty(source)) return;
            scriptSources[id] = source;
            SendScriptRequest(id, new P.ClientMessage { ScriptSet = new P.ScriptSet { ObjectId = id, Source = source } }, true, background: true);
        }

        void RememberScript(ulong id, string source)
        {
            if (string.IsNullOrEmpty(source)) scriptSources.Remove(id);
            else scriptSources[id] = source;
        }

        void OnScriptInfo(P.ScriptInfo info, uint replyTo)
        {
            if (info == null) return;
            var state = ProtoConvert.ToUI(info.State);
            var editor = ui?.Build.Script;
            if (replyTo != 0)
            {
                // Only answers to our own requests of this connection; the editor ignores one for an object it
                // no longer shows.
                if (!scriptRequests.TryGetValue(replyTo, out var request)) return;
                scriptRequests.Remove(replyTo);
                RememberScript(info.ObjectId, info.Source);
                if (!request.Background) editor?.ShowScript(info.ObjectId, info.Source, state, info.Error, (int)info.ErrorLine);
                return;
            }

            // Pushed: a running script of one of our objects failed (or the world refused something it asked for).
            ScriptFailuresPushed++;
            bool shown = editor != null && editor.ObjectId == info.ObjectId &&
                         editor.ShowScript(info.ObjectId, info.Source, state, info.Error, (int)info.ErrorLine);
            if (shown && state == ScriptState.Failed) return;
            string notice = ScriptNotice(ObjectLabel(info.ObjectId), state, info.Error, (int)info.ErrorLine);
            if (notice != null) toast(notice, ToastKind.Warning);
        }

        /// <summary>The notice for a pushed ScriptInfo, or null when there is nothing to say.</summary>
        public static string ScriptNotice(string objectName, ScriptState state, string error, int line)
        {
            string at = line > 0 ? $" (line {line})" : "";
            string what = string.IsNullOrWhiteSpace(error) ? null : error.Trim();
            if (state == ScriptState.Failed)
                return $"The script of {objectName} stopped: {what ?? "it failed"}{at}. Select it in build mode to fix it.";
            if (what == null) return null;
            return $"The script of {objectName}: {what}{at}";
        }

        /// <summary>Handles an Error answering a touch or script request; false if it answers neither.</summary>
        public bool HandleError(P.Error e, uint replyTo)
        {
            if (touchRequests.TryGetValue(replyTo, out var touched))
            {
                touchRequests.Remove(replyTo);
                toast(TouchRefusal(e.Code, e.Message, ObjectLabel(touched)), ToastKind.Warning);
                return true;
            }
            if (scriptRequests.TryGetValue(replyTo, out var r))
            {
                scriptRequests.Remove(replyTo);
                string text = ErrorText.Describe(e.Code, e.Message);
                if (r.Background)
                {
                    // A fetch before a delete may be refused (not allowed to read it): undo then brings the object
                    // back without its script. A refused restore is worth saying.
                    if (r.IsSet) toast($"The script of {ObjectLabel(r.ObjectId)} could not be restored: {text}", ToastKind.Warning);
                    return true;
                }
                bool shown = ui != null && ui.Build.Script.ShowRefusal(r.ObjectId, text);
                // A refused save for an object no longer in the editor would otherwise go unnoticed.
                if (!shown && r.IsSet) toast($"The script of {ObjectLabel(r.ObjectId)} was not saved: {text}", ToastKind.Warning);
                return true;
            }
            return false;
        }

        /// <summary>A short sentence for a refused touch.</summary>
        public static string TouchRefusal(P.ErrorCode code, string serverMessage, string objectName)
        {
            string m = serverMessage ?? "";
            switch (code)
            {
                case P.ErrorCode.InvalidArgument:
                    if (m.IndexOf("far", StringComparison.OrdinalIgnoreCase) >= 0)
                        return $"{objectName} is too far away. Walk closer to touch it.";
                    return $"{objectName} does not react to touches.";
                case P.ErrorCode.NotFound: return "That object is gone.";
                case P.ErrorCode.RateLimited: return "Slow down a little: too many touches.";
                default: return ErrorText.Describe(code, serverMessage);
            }
        }

        public void Tick()
        {
            if (touch == null) return;
            bool on = touchAllowed();
            if (touch.enabled != on) touch.enabled = on;
        }

        public void Dispose()
        {
            if (touch != null)
            {
                touch.Touched -= OnTouched;
                touch.WornTouched -= OnWornTouched;
                touch.enabled = false;
                UnityEngine.Object.Destroy(touch.gameObject);
                touch = null;
            }
            touchInput?.Dispose();
            touchInput = null;
            scriptRequests.Clear();
            scriptSources.Clear();
            touchRequests.Clear();
        }
    }

    /// <summary>
    /// The touch controller's input, minus what the UI owns: no pointer while it is over interactive UI (checked at
    /// the frame's own pointer position, so a scripted pointer works too).
    /// </summary>
    public sealed class GatedTouchInput : ITouchInput, IDisposable
    {
        readonly ITouchInput inner;
        readonly bool owned;
        readonly Func<Vector2, bool> overUI;

        public GatedTouchInput(ITouchInput inner, bool owned, Func<Vector2, bool> overUI)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.owned = owned;
            this.overUI = overUI;
        }

        public ITouchInput Inner => inner;

        public TouchInputFrame Poll()
        {
            var f = inner.Poll();
            if (f.HasPointer && overUI != null && overUI(f.Pointer))
            {
                f.HasPointer = false;
                f.PrimaryPressed = false;
            }
            return f;
        }

        public void Dispose()
        {
            if (owned && inner is IDisposable d) d.Dispose();
        }
    }
}
