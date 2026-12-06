using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The sitting glue that needs no session: conversions, refusal sentences, the demo option, the hint.</summary>
    public sealed class SeatGlueTests
    {
        static PrimData Chair(bool seat) => new PrimData
        {
            Id = 9, OwnerId = "u1", Name = "chair", Shape = PrimShape.Box, Material = PrimMaterial.Matte,
            Position = new Vector3(1, 0.225f, 3), Rotation = Quaternion.Euler(0, 90, 0), Scale = new Vector3(0.45f, 0.45f, 0.45f),
            Color = Color.white, Solid = true, Seat = seat,
        };

        [Test]
        public void Seat_RoundTripsThroughTheSpec()
        {
            foreach (var seat in new[] { true, false })
            {
                var spec = ProtoConvert.ToSpec(Chair(seat));
                Assert.AreEqual(seat, spec.Seat);
                Assert.AreEqual(seat, ProtoConvert.ToPrim(new P.ObjectInfo { Id = 9, Spec = spec }).Seat);
                Assert.AreEqual(seat, ProtoConvert.ToFullUpdate(Chair(seat)).Seat);
                Assert.IsTrue(ProtoConvert.ToFullUpdate(Chair(seat)).HasSeat);
            }
            Assert.IsFalse(ProtoConvert.ToPrim(new P.ObjectInfo { Id = 1 }).Seat, "no spec: not a seat");
        }

        [Test]
        public void StatusBar_SaysSitWhileSeated()
        {
            Assert.AreEqual(UI.MoveMode.Sit, WorldSession.StatusMoveMode(true, MoveKind.Walk));
            Assert.AreEqual(UI.MoveMode.Sit, WorldSession.StatusMoveMode(true, MoveKind.Run), "seated wins over the last move mode");
            Assert.AreEqual(UI.MoveMode.Walk, WorldSession.StatusMoveMode(false, MoveKind.Walk));
            Assert.AreEqual(UI.MoveMode.Run, WorldSession.StatusMoveMode(false, MoveKind.Run));
            Assert.AreEqual(UI.MoveMode.Fly, WorldSession.StatusMoveMode(false, MoveKind.Fly));
        }

        [Test]
        public void TakeRefusal_ShowsTheServersExplanationForAMixedGroup()
        {
            const string mixed = "the group has different creators or permissions; unlink it and take each item separately";
            Assert.AreEqual("The group has different creators or permissions; unlink it and take each item separately.",
                WorldSession.TakeRefusal(P.ErrorCode.InvalidArgument, mixed));
            // Other refusals keep the usual text for their code.
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.PermissionDenied, "nope"),
                WorldSession.TakeRefusal(P.ErrorCode.PermissionDenied, "nope"));
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.InvalidArgument, ""),
                WorldSession.TakeRefusal(P.ErrorCode.InvalidArgument, ""));
        }

        [Test]
        public void StatusBar_SaysSwimInOpenWater()
        {
            // The body is walking in the water and the swim state comes from the water, not the move mode.
            Assert.AreEqual(UI.MoveMode.Swim, WorldSession.StatusMoveMode(false, MoveKind.Walk, swimming: true));
            Assert.AreEqual(UI.MoveMode.Swim, WorldSession.StatusMoveMode(false, MoveKind.Walk, running: true, swimming: true), "swimming wins over running");
            Assert.AreEqual(UI.MoveMode.Walk, WorldSession.StatusMoveMode(false, MoveKind.Walk, swimming: false));
            Assert.AreEqual(UI.MoveMode.Fly, WorldSession.StatusMoveMode(false, MoveKind.Fly, swimming: true), "flying wins over swimming");
            Assert.AreEqual(UI.MoveMode.Sit, WorldSession.StatusMoveMode(true, MoveKind.Walk, swimming: true), "seated wins over swimming");
        }

        [Test]
        public void StatusBar_SaysRunWhileRunningIsOn()
        {
            // Shift held or the Caps Lock run lock: Run, standing still too, so the lock's state is always visible.
            Assert.AreEqual(UI.MoveMode.Run, WorldSession.StatusMoveMode(false, MoveKind.Walk, running: true));
            Assert.AreEqual(UI.MoveMode.Run, WorldSession.StatusMoveMode(false, MoveKind.Run, running: true));
            Assert.AreEqual(UI.MoveMode.Walk, WorldSession.StatusMoveMode(false, MoveKind.Walk, running: false));
            Assert.AreEqual(UI.MoveMode.Run, WorldSession.StatusMoveMode(false, MoveKind.Run, running: false), "still slowing down from a run");
            // The other states win.
            Assert.AreEqual(UI.MoveMode.Fly, WorldSession.StatusMoveMode(false, MoveKind.Fly, running: true));
            Assert.AreEqual(UI.MoveMode.Sit, WorldSession.StatusMoveMode(true, MoveKind.Walk, running: true));
        }

        [Test]
        public void Update_CarriesSeatOnlyWhenItChanged()
        {
            var a = Chair(false);
            var b = Chair(true);
            var u = ProtoConvert.ToUpdate(a, b);
            Assert.IsTrue(u.HasSeat);
            Assert.IsTrue(u.Seat);
            Assert.IsFalse(u.HasSolid);
            Assert.IsNull(u.Position);
            Assert.IsFalse(ProtoConvert.ToUpdate(b, b).HasSeat);
            var off = ProtoConvert.ToUpdate(b, a);
            Assert.IsTrue(off.HasSeat);
            Assert.IsFalse(off.Seat, "an explicit false");
        }

        [Test]
        public void SeatedOn_ComesFromTheTransform_AndIsNotReported()
        {
            var t = new P.AvatarTransform
            {
                Position = new P.Vec3 { X = 1, Y = 0.45f, Z = 3 }, Yaw = 90f, Animation = "sit", SeatedOn = 9,
            };
            var pose = ProtoConvert.ToPose(t);
            Assert.AreEqual(9ul, pose.SeatedOn);
            Assert.IsTrue(pose.IsSeated);
            Assert.AreEqual(AvatarAnimations.Sit, pose.Animation);

            t.Animation = "";
            Assert.AreEqual(AvatarAnimations.Sit, ProtoConvert.ToPose(t).Animation, "seated without a hint: sit");
            t.SeatedOn = 0;
            Assert.AreEqual(AvatarAnimations.Idle, ProtoConvert.ToPose(t).Animation);
            Assert.AreEqual(0ul, ProtoConvert.ToPose(t).SeatedOn);

            // The report: the server sets the seat, so the client leaves it out, but keeps the hint.
            var report = ProtoConvert.ToProto(pose);
            Assert.AreEqual(0ul, report.SeatedOn);
            Assert.AreEqual("sit", report.Animation);
            Assert.AreEqual(0.45f, report.Position.Y);
        }

        [Test]
        public void SitRefusals_AreShortSentences()
        {
            Assert.AreEqual("That seat is taken.", WorldSession.SitRefusal(P.ErrorCode.InvalidArgument, "seat 9 is taken", "chair"));
            Assert.AreEqual("That seat is taken.", WorldSession.SitRefusal(P.ErrorCode.PermissionDenied, "someone is sitting there", "chair"));
            Assert.AreEqual("That seat is taken.", WorldSession.SitRefusal(P.ErrorCode.LimitExceeded, "the seat is occupied", "chair"));
            Assert.AreEqual("chair is too far away. Walk closer to sit on it.",
                WorldSession.SitRefusal(P.ErrorCode.InvalidArgument, "object 9 is too far away to sit on (more than 10 m)", "chair"));
            Assert.AreEqual("You cannot sit on box.", WorldSession.SitRefusal(P.ErrorCode.InvalidArgument, "object 6 is not a seat", "box"));
            Assert.AreEqual("That seat is gone.", WorldSession.SitRefusal(P.ErrorCode.NotFound, "", "x"));
            StringAssert.Contains("too many", WorldSession.SitRefusal(P.ErrorCode.RateLimited, "", "x"));
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.Internal, ""), WorldSession.SitRefusal(P.ErrorCode.Internal, "", "x"));
        }

        [Test]
        public void DemoSit_IsAPlayerOption()
        {
            var c = CommandLine.Parse(new[] { "--connect", "ws://127.0.0.1:7999/ws", "--demo-sit" });
            CollectionAssert.IsEmpty(c.Errors);
            Assert.IsTrue(c.DemoSit);
            Assert.IsFalse(CommandLine.Parse(new string[0]).DemoSit);
        }

        [Test]
        public void TheHint_MentionsSeats_AndHowToStandUp()
        {
            StringAssert.Contains("seats", UI.HintLine.DefaultText);
            StringAssert.Contains("stands up", UI.HintLine.SeatedText);
        }
    }
}
