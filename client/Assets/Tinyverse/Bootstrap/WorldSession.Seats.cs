using System;
using System.Collections.Generic;
using Tinyverse.Avatars;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    // Sitting (SPEC 15): a click on a seat sends Sit; the server seats the avatar through AvatarStates (SeatedOn);
    // movement stands it up locally and sends Stand.
    public sealed partial class WorldSession
    {
        /// <summary>How long after standing up an own state at the old seat point is taken as the server's echo, seconds.</summary>
        public const double StandEchoWindow = 3.0;

        /// <summary>An own state this close to the seat point just left is the stand's echo, not a MoveTo, metres.</summary>
        public const float StandEchoDistance = 0.3f;

        /// <summary>Sits by seq, until their Ack or Error.</summary>
        readonly Dictionary<uint, ulong> sitRequests = new Dictionary<uint, ulong>();

        /// <summary>The Stand we sent and have not had answered (0 for none), and the seat it left.</summary>
        uint standSeq;
        ulong standingFrom;
        double stoodAt = double.NegativeInfinity;
        bool hintSeated;

        /// <summary>Sits sent to the server so far.</summary>
        public int SitsSent { get; private set; }

        /// <summary>Stands sent to the server so far.</summary>
        public int StandsSent { get; private set; }

        /// <summary>The seat the own avatar sits on, 0 when standing.</summary>
        public ulong OwnSeat => LocalAvatar != null ? LocalAvatar.SeatedOn : 0;

        void WireSeats()
        {
            if (touch == null) return;
            touch.SitRequested += OnSitRequested;
            touch.CurrentSeat = () => OwnSeat;
        }

        void SeatsWelcomed()
        {
            // Answers to requests of the previous connection never come; the server freed our seat when we left.
            sitRequests.Clear();
            standSeq = 0;
            standingFrom = 0;
        }

        // ---------------------------------------------------------------- client → server

        void OnSitRequested(ulong id)
        {
            if (!TouchAllowed || id == OwnSeat) return;
            uint seq = conn.Sit(id);
            if (seq == 0)
            {
                Toast("Not connected: you did not sit down.", ToastKind.Warning);
                return;
            }
            sitRequests[seq] = id;
            SitsSent++;
        }

        /// <summary>The local avatar left its seat on movement input: tell the server.</summary>
        void OnStandRequested(ulong seat)
        {
            stoodAt = Time.unscaledTimeAsDouble;
            standingFrom = seat;
            standSeq = conn.Stand();
            if (standSeq != 0) StandsSent++;
            // The first report away from the seat stands us up anyway, should the Stand not get there.
            sender.Reset();
        }

        // ---------------------------------------------------------------- server → client

        /// <summary>
        /// An own entry of AvatarStates (server-driven: sitting, the seat moving, standing up, a MoveTo).
        /// </summary>
        void OwnStateFromServer(P.AvatarTransform t)
        {
            if (LocalAvatar == null || t == null) return;
            var pose = ProtoConvert.ToPose(t);
            if (pose.SeatedOn != 0)
            {
                // Entries sent before the server got our Stand would sit us down again.
                if (standSeq != 0 && pose.SeatedOn == standingFrom) return;
                LocalAvatar.SitOn(pose.SeatedOn, pose);
                return;
            }
            if (LocalAvatar.IsSeated)
            {
                // The server stood us up: the seat went away or stopped being one (at the seat point), or a MoveTo.
                if (Vector3.Distance(pose.Position, LocalAvatar.LastSeatPoint) <= StandEchoDistance) LocalAvatar.LeaveSeat();
                else LocalAvatar.Teleport(pose);
                return;
            }
            // Standing already (we got up ourselves): the server's record of that, at the seat point, is no move.
            if (Time.unscaledTimeAsDouble - stoodAt < StandEchoWindow &&
                Vector3.Distance(pose.Position, LocalAvatar.LastSeatPoint) <= StandEchoDistance)
                return;
            // Only while the server moves us (MoveTo), which this client never asks for.
            LocalAvatar.Teleport(pose);
        }

        /// <summary>A changed AvatarInfo of the own avatar or a remote one: only its seat is taken from it.</summary>
        void SeatFromInfo(P.AvatarInfo a)
        {
            if (a?.Transform == null) return;
            var pose = ProtoConvert.ToPose(a.Transform);
            if (a.Id == OwnAvatarId)
            {
                if (LocalAvatar == null) return;
                if (pose.SeatedOn != 0 && pose.SeatedOn != LocalAvatar.SeatedOn && !(standSeq != 0 && pose.SeatedOn == standingFrom))
                    LocalAvatar.SitOn(pose.SeatedOn, pose);
                else if (pose.SeatedOn == 0 && LocalAvatar.IsSeated && standSeq == 0) LocalAvatar.LeaveSeat();
                return;
            }
            if (remotes.TryGetValue(a.Id, out var remote) && remote != null && remote.CurrentPose.SeatedOn != pose.SeatedOn)
                remote.SnapTo(pose);
        }

        /// <summary>An object changed or went: if it was our seat and is no longer one, stand up (the server will say so too).</summary>
        void SeatObjectChanged(ulong id)
        {
            if (LocalAvatar == null || !LocalAvatar.IsSeated || LocalAvatar.SeatedOn != id) return;
            if (!Objects.TryGet(id, out var d) || !d.Seat) LocalAvatar.LeaveSeat();
        }

        bool SeatsAck(uint replyTo)
        {
            if (sitRequests.Remove(replyTo)) return true;
            if (standSeq != 0 && replyTo == standSeq)
            {
                standSeq = 0;
                standingFrom = 0;
                return true;
            }
            return false;
        }

        /// <summary>Handles an Error answering a Sit or Stand; false if it answers neither.</summary>
        bool SeatsError(P.Error e, uint replyTo)
        {
            if (sitRequests.TryGetValue(replyTo, out var seat))
            {
                sitRequests.Remove(replyTo);
                Toast(SitRefusal(e.Code, e.Message, ObjectLabel(seat)), ToastKind.Warning);
                return true;
            }
            if (standSeq != 0 && replyTo == standSeq)
            {
                // Nothing to undo: moving away stands us up anyway.
                standSeq = 0;
                standingFrom = 0;
                return true;
            }
            return false;
        }

        /// <summary>A short sentence for a refused Sit.</summary>
        public static string SitRefusal(P.ErrorCode code, string serverMessage, string objectName)
        {
            string m = serverMessage ?? "";
            bool Says(string w) => m.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0;
            if (Says("taken") || Says("occupied") || Says("someone")) return "That seat is taken.";
            if (Says("far")) return $"{objectName} is too far away. Walk closer to sit on it.";
            switch (code)
            {
                case P.ErrorCode.InvalidArgument:
                    return Says("seat") ? $"You cannot sit on {objectName}." : ErrorText.Describe(code, serverMessage);
                case P.ErrorCode.NotFound: return "That seat is gone.";
                case P.ErrorCode.RateLimited: return "Slow down a little: too many tries to sit.";
                default: return ErrorText.Describe(code, serverMessage);
            }
        }

        void SeatsTick()
        {
            // A Stand that is never answered (lost with the connection) does not block sitting there again.
            if (standSeq != 0 && Time.unscaledTimeAsDouble - stoodAt > 10.0)
            {
                standSeq = 0;
                standingFrom = 0;
            }
            bool seated = OwnSeat != 0;
            if (ui != null && seated != hintSeated)
            {
                hintSeated = seated;
                ui.Hint.SetText(seated ? HintLine.SeatedText : HintLine.DefaultText);
            }
        }

        void SeatsDispose()
        {
            if (touch != null) touch.SitRequested -= OnSitRequested;
            sitRequests.Clear();
            standSeq = 0;
        }
    }
}
