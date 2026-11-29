using System;
using System.Collections.Generic;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    // The scripting half of the session: touching objects, the script editor ⇄ network, and notices
    // about scripts that failed while running.
    public sealed partial class WorldSession
    {
        /// <summary>An outstanding ScriptGet or ScriptSet: the object it is about and whether it changes the script.</summary>
        readonly struct ScriptRequest
        {
            public readonly ulong ObjectId;
            public readonly bool IsSet;

            public ScriptRequest(ulong objectId, bool isSet)
            {
                ObjectId = objectId;
                IsSet = isSet;
            }
        }

        /// <summary>Script requests by seq. Their answer (ScriptInfo or Error) carries the seq as reply_to.</summary>
        readonly Dictionary<uint, ScriptRequest> scriptRequests = new Dictionary<uint, ScriptRequest>();
        /// <summary>Touches by seq, until their Ack or Error.</summary>
        readonly Dictionary<uint, ulong> touchRequests = new Dictionary<uint, ulong>();

        TouchController touch;
        GatedTouchInput touchInput;

        /// <summary>Clicking touchable objects outside build mode; null without a camera.</summary>
        public TouchController Touch => touch;

        /// <summary>The host has scripting switched on in this world (from the latest Welcome).</summary>
        public bool ScriptsEnabled => Welcome?.World?.ScriptsEnabled ?? false;

        /// <summary>Touches sent to the server so far.</summary>
        public int TouchesSent { get; private set; }

        /// <summary>Script requests (get, save, remove) still waiting for their answer.</summary>
        public int PendingScriptRequests => scriptRequests.Count;

        /// <summary>Failures of running scripts pushed by the server so far.</summary>
        public int ScriptFailuresPushed { get; private set; }

        void WireScripts()
        {
            On<Action<P.ScriptInfo, uint>>(h => conn.ScriptInfo += h, h => conn.ScriptInfo -= h, OnScriptInfo);
            On<Action<P.ServerMessage>>(h => conn.MessageReceived += h, h => conn.MessageReceived -= h, OnAnyMessage);

            // Floating text faces and is sized for the view camera.
            Objects.TextSettings.Camera = camera;

            if (camera != null)
            {
                touchInput = new GatedTouchInput(options.TouchInput ?? new InputSystemTouchInput(), options.TouchInput == null,
                    p => ui != null && ui.IsPointerOverUIAt(p));
                touch = TouchController.Create(Objects, camera, touchInput);
                touch.transform.SetParent(root.transform, false);
                touch.ReferencePosition = () => LocalAvatar != null ? LocalAvatar.transform.position : camera.transform.position;
                touch.IsPointerBlocked = () => ui != null && (ui.IsTextInputFocused || ui.IsModalOpen || ui.Screen != UIScreen.Hud);
                touch.Touched += OnTouched;
                touch.enabled = false;
            }

            if (ui == null) return;
            var editor = ui.Build.Script;
            UIOn<Action<ulong>>(h => editor.ScriptRequested += h, h => editor.ScriptRequested -= h,
                id => SendScriptRequest(id, new P.ClientMessage { ScriptGet = new P.ScriptGet { ObjectId = id } }, false));
            UIOn<Action<ulong, string>>(h => editor.SaveRequested += h, h => editor.SaveRequested -= h,
                (id, source) => SendScriptRequest(id, new P.ClientMessage { ScriptSet = new P.ScriptSet { ObjectId = id, Source = source ?? "" } }, true));
            UIOn<Action<ulong>>(h => editor.RemoveRequested += h, h => editor.RemoveRequested -= h,
                id => SendScriptRequest(id, new P.ClientMessage { ScriptSet = new P.ScriptSet { ObjectId = id, Source = "" } }, true));
        }

        /// <summary>
        /// Whether clicking objects may touch them now: connected, the world loaded, the own avatar present,
        /// and not in build mode (where a click selects).
        /// </summary>
        public bool TouchAllowed =>
            !disposed && conn.State == Net.ConnectionState.Connected && SnapshotComplete && LocalAvatar != null && !BuildMode;

        void ScriptsWelcomed(P.Welcome w)
        {
            // Answers to requests of the previous connection never come: forget them.
            scriptRequests.Clear();
            touchRequests.Clear();
            var limits = w.Limits;
            if (touch != null)
                touch.TouchDistance = limits != null && limits.TouchRadius > 0f ? limits.TouchRadius : TouchController.DefaultTouchDistance;
            int maxText = limits != null && limits.MaxTextChars > 0 ? (int)limits.MaxTextChars : Building.BuildController.DefaultMaxTextLength;
            if (build != null) build.MaxTextLength = maxText;
            if (ui == null) return;
            ui.Build.MaxFloatingTextLength = maxText;
            var editor = ui.Build.Script;
            editor.MaxScriptBytes = limits != null ? (int)Math.Min(limits.MaxScriptBytes, int.MaxValue) : 0;
            editor.ScriptingEnabled = w.World?.ScriptsEnabled ?? false;
        }

        // ---------------------------------------------------------------- touch

        void OnTouched(ulong id)
        {
            if (!TouchAllowed) return;
            uint seq = conn.TouchObject(id);
            if (seq == 0)
            {
                Toast("Not connected: the touch was not sent.", ToastKind.Warning);
                return;
            }
            touchRequests[seq] = id;
            TouchesSent++;
        }

        void OnAnyMessage(P.ServerMessage m)
        {
            if (m.ReplyTo == 0 || m.BodyCase != P.ServerMessage.BodyOneofCase.Ack) return;
            if (!touchRequests.Remove(m.ReplyTo)) SeatsAck(m.ReplyTo);
        }

        /// <summary>The name to show for an object: its name, or "object N".</summary>
        public string ObjectLabel(ulong id) =>
            Objects.TryGet(id, out var d) && !string.IsNullOrWhiteSpace(d.Name) ? d.Name.Trim() : $"object {id}";

        // ---------------------------------------------------------------- scripts

        void SendScriptRequest(ulong id, P.ClientMessage message, bool isSet)
        {
            uint seq = conn.Send(message);
            if (seq == 0)
            {
                // Not connected. A load waits for the reconnect, which starts the editor afresh; a save or
                // remove is given back to the editor so nothing seems to have happened.
                if (isSet) ui?.Build.Script.ShowRefusal(id, "Not connected: the script was not sent. Try again when the connection is back.");
                return;
            }
            scriptRequests[seq] = new ScriptRequest(id, isSet);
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
                if (!scriptRequests.Remove(replyTo)) return;
                editor?.ShowScript(info.ObjectId, info.Source, state, info.Error, (int)info.ErrorLine);
                return;
            }

            // Pushed: a running script of one of our objects failed (or the world refused something it asked for).
            ScriptFailuresPushed++;
            bool shown = editor != null && editor.ObjectId == info.ObjectId &&
                         editor.ShowScript(info.ObjectId, info.Source, state, info.Error, (int)info.ErrorLine);
            if (shown && state == ScriptState.Failed) return;
            string notice = ScriptNotice(ObjectLabel(info.ObjectId), state, info.Error, (int)info.ErrorLine);
            if (notice != null) Toast(notice, ToastKind.Warning);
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
        bool ScriptsError(P.Error e, uint replyTo)
        {
            if (touchRequests.TryGetValue(replyTo, out var touched))
            {
                touchRequests.Remove(replyTo);
                Toast(TouchRefusal(e.Code, e.Message, ObjectLabel(touched)), ToastKind.Warning);
                return true;
            }
            if (scriptRequests.TryGetValue(replyTo, out var r))
            {
                scriptRequests.Remove(replyTo);
                string text = ErrorText.Describe(e.Code, e.Message);
                bool shown = ui != null && ui.Build.Script.ShowRefusal(r.ObjectId, text);
                // A refused save for an object no longer in the editor would otherwise go unnoticed.
                if (!shown && r.IsSet) Toast($"The script of {ObjectLabel(r.ObjectId)} was not saved: {text}", ToastKind.Warning);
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

        void ScriptsTick()
        {
            if (touch == null) return;
            bool on = TouchAllowed;
            if (touch.enabled != on) touch.enabled = on;
        }

        void ScriptsDispose()
        {
            if (touch != null)
            {
                touch.Touched -= OnTouched;
                touch.enabled = false;
                UnityEngine.Object.Destroy(touch.gameObject);
                touch = null;
            }
            touchInput?.Dispose();
            touchInput = null;
            scriptRequests.Clear();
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
