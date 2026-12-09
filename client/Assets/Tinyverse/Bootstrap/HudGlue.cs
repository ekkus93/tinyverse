using System;
using System.Collections.Generic;
using System.Linq;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The HUD side of a session: chat, people, status bar, toasts, the view cube and moderation. Without a UI it
    /// still keeps <see cref="Notices"/>.
    /// </summary>
    internal sealed class HudGlue
    {
        readonly TinyverseConnection conn;
        readonly UIRoot ui;
        readonly ISessionView view;
        readonly SessionRequests requests;
        float statusTimer;
        bool joinedOnce;

        /// <summary>Toasts and system lines shown so far, newest last (for tests and logs).</summary>
        public readonly List<string> Notices = new List<string>();

        public HudGlue(TinyverseConnection conn, UIRoot ui, ISessionView view, Subscriptions subs, SessionRequests requests)
        {
            this.conn = conn;
            this.ui = ui;
            this.view = view;
            this.requests = requests;
            subs.On<Action<P.ChatMessage, uint>>(h => conn.ChatMessage += h, h => conn.ChatMessage -= h, (m, _) => OnChat(m.Entry));
            subs.On<Action<P.ChatHistory, uint>>(h => conn.ChatHistory += h, h => conn.ChatHistory -= h, (m, _) => OnChatHistory(m));
            subs.On<Action<int, TimeSpan>>(h => conn.ReconnectScheduled += h, h => conn.ReconnectScheduled -= h, OnReconnectScheduled);
            if (ui == null) return;
            subs.On<Action<string, ChatChannel>>(h => ui.Chat.Submitted += h, h => ui.Chat.Submitted -= h, OnChatSubmitted);
            subs.On<Action<PersonInfo>>(h => ui.People.KickRequested += h, h => ui.People.KickRequested -= h,
                p => Admin(new P.Admin { Kick = new P.Admin.Types.Kick { UserId = p.UserId, Reason = "Kicked by the host." } }, $"{p.Name} was kicked."));
            subs.On<Action<PersonInfo>>(h => ui.People.BanRequested += h, h => ui.People.BanRequested -= h,
                p => Admin(new P.Admin { Ban = new P.Admin.Types.Ban { UserId = p.UserId, Reason = "Banned by the host." } }, $"{p.Name} was banned."));
            subs.On<Action<PersonInfo, Role>>(h => ui.People.RoleChangeRequested += h, h => ui.People.RoleChangeRequested -= h,
                (p, r) => Admin(new P.Admin { SetRole = new P.Admin.Types.SetRole { UserId = p.UserId, Role = ProtoConvert.ToProto(r) } },
                    $"{p.Name} is now {r.ToString().ToLowerInvariant()}."));
            WireViewCube(subs);
        }

        // ---------------------------------------------------------------- view cube (SPEC 20)

        /// <summary>The view cube and its buttons drive the orbit camera, unless camera input is off (typing, menus).</summary>
        void WireViewCube(Subscriptions subs)
        {
            var cube = ui.ViewCube;
            subs.On<Action<Vector3>>(h => cube.DirectionClicked += h, h => cube.DirectionClicked -= h,
                d => { if (CameraControlsLive) view.Orbit.LookFrom(d); });
            subs.On<Action<Vector2>>(h => cube.Dragged += h, h => cube.Dragged -= h,
                d => { if (CameraControlsLive) view.Orbit.OrbitByPointer(ViewCubeDragToScreen(d, ui.PanelSettings != null ? ui.PanelSettings.scale : 1f)); });
            subs.On<Action>(h => cube.HomeClicked += h, h => cube.HomeClicked -= h,
                () => { if (CameraControlsLive) view.Orbit.ResetView(); });
            subs.On<Action<int>>(h => cube.ZoomPressed += h, h => cube.ZoomPressed -= h,
                sign => { if (CameraControlsLive) view.Orbit.BeginZoom(sign); });
            subs.On<Action>(h => cube.ZoomReleased += h, h => cube.ZoomReleased -= h, () => view.Orbit?.EndZoom());
        }

        bool CameraControlsLive => view.Orbit != null && view.Orbit.InputEnabled;

        /// <summary>
        /// A drag on the view cube in panel pixels (y down) as screen pixels (y up), the units of a right-button drag,
        /// so dragging the cube turns the view as fast as dragging in the world.
        /// </summary>
        public static Vector2 ViewCubeDragToScreen(Vector2 panelDelta, float panelScale) =>
            new Vector2(panelDelta.x, -panelDelta.y) * (panelScale > 0f ? panelScale : 1f);

        public void OnViewApplied(float yaw, float pitch) => ui?.ViewCube.SetView(yaw, pitch);

        // ---------------------------------------------------------------- welcome, role, people

        public void Welcomed(P.Welcome w)
        {
            if (ui == null) return;
            ui.StatusBar.SetWorldName(w.World?.Name);
            ui.Menu.SetWorldName(w.World?.Name);
            ui.StatusBar.SetConnectionState(Tinyverse.UI.ConnectionState.Connected);
            ui.People.SetLocalRole(ProtoConvert.ToUI(w.Role));
            RefreshPeople();
        }

        public void RoleChanged() => ui?.People.SetLocalRole(ProtoConvert.ToUI(view.Role));

        public void RefreshPeople()
        {
            if (ui == null) return;
            ui.People.SetPeople(view.People.Values.Select(a => ProtoConvert.ToPerson(a, view.OwnAvatarId)));
            ui.StatusBar.SetPeopleCount(view.People.Count);
        }

        // ---------------------------------------------------------------- chat

        void OnChatSubmitted(string text, ChatChannel channel)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (conn.SendChat(ProtoConvert.ToProto(channel), text) == 0)
                AddSystem("Not connected: the message was not sent.");
        }

        void OnChat(P.ChatEntry e)
        {
            if (e == null) return;
            ui?.Chat.AddLine(ProtoConvert.ToChatLine(e));
        }

        void OnChatHistory(P.ChatHistory h)
        {
            if (ui == null) return;
            var lines = h.Entries.Select(ProtoConvert.ToChatLine).ToList();
            ui.Chat.SetHistory(lines);
            // The history replaces the panel's lines, so the join or reconnect note comes after it.
            if (!joinedOnce)
            {
                joinedOnce = true;
                AddSystem($"Welcome to {view.WorldName}." + (lines.Count > 0 ? $" {lines.Count} recent message{(lines.Count == 1 ? "" : "s")} above." : ""));
            }
            else if (view.WelcomeCount > 1)
            {
                AddSystem("Reconnected.");
            }
        }

        /// <summary>A system line in the chat panel.</summary>
        public void AddSystem(string text)
        {
            Notices.Add(text);
            ui?.Chat.AddSystem(text);
        }

        public void Toast(string text, ToastKind kind)
        {
            Notices.Add(text);
            Debug.Log($"[Session] toast ({kind}): {text}");
            if (ui != null) ui.Toasts.Show(text, kind);
        }

        // ---------------------------------------------------------------- connection

        public void ConnectionStateChanged(Net.ConnectionState s)
        {
            ui?.StatusBar.SetConnectionState(ProtoConvert.ToUI(s));
            if (s == Net.ConnectionState.Reconnecting) AddSystem("Connection lost. Reconnecting…");
        }

        void OnReconnectScheduled(int attempt, TimeSpan delay)
        {
            if (attempt > 1) AddSystem($"Still trying to reconnect (attempt {attempt})…");
        }

        void Admin(P.Admin admin, string done)
        {
            requests.Request(new P.ClientMessage { Admin = admin }, _ => Toast(done, ToastKind.Info));
        }

        // ---------------------------------------------------------------- per frame

        public void Tick(float dt)
        {
            if (ui == null) return;
            statusTimer -= dt;
            if (statusTimer > 0f) return;
            statusTimer = 0.1f;
            long rtt = conn.RoundTripTimeMs;
            ui.StatusBar.SetPing(rtt >= 0 ? (int?)rtt : null);
            var avatar = view.LocalAvatar;
            if (avatar != null)
            {
                ui.StatusBar.SetPosition(avatar.transform.position);
                ui.StatusBar.SetMoveMode(StatusMoveMode(avatar.IsSeated, avatar.CurrentPose.Mode, avatar.IsRunning, avatar.IsSwimming));
            }
        }

        /// <summary>
        /// What the status bar shows for the own avatar: Sit while seated; Fly while flying; Swim in open water
        /// (<paramref name="swimming"/>); Run while running is on (<paramref name="running"/>: Shift held or the Caps Lock
        /// run lock, even standing still, so the lock's state is always visible); else its move mode (Run while still
        /// slowing down from a run).
        /// </summary>
        public static Tinyverse.UI.MoveMode StatusMoveMode(bool seated, Avatars.MoveKind mode, bool running = false, bool swimming = false) =>
            seated ? Tinyverse.UI.MoveMode.Sit
            : mode == Avatars.MoveKind.Fly ? Tinyverse.UI.MoveMode.Fly
            : swimming ? Tinyverse.UI.MoveMode.Swim
            : running ? Tinyverse.UI.MoveMode.Run
            : ProtoConvert.ToUI(mode);

        public void Dispose()
        {
            if (ui == null) return;
            ui.People.Clear();
            ui.StatusBar.SetConnectionState(Tinyverse.UI.ConnectionState.Disconnected);
        }
    }
}
