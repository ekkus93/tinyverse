using System.Collections;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The sitting glue on a fake server that does what SPEC 15 says the real one does: a click on a seat sends Sit;
    /// the server seats the avatar with a server-driven AvatarStates entry; movement stands up (Stand); the seat
    /// moving or going; other people sitting; the Seat checkbox.
    /// </summary>
    public sealed class SeatSessionTests
    {
        const ulong Chair = 5, Bench = 6, Box = 8;
        const ulong Own = 7; // FakeServer.DefaultWelcome's avatar id (objects and avatars have separate ids)
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Objects.Add(Seat(Chair, "chair", new Vector3(0f, 0.225f, 3f), new Vector3(0.45f, 0.45f, 0.45f), touchable: false));
            h.Server.Objects.Add(Seat(Bench, "bench", new Vector3(3f, 0.225f, 3f), new Vector3(1.6f, 0.45f, 0.45f), touchable: true));
            h.Server.Objects.Add(FakeServer.Object(Box, "box", new Vector3(-3f, 1f, 3f)));
            yield return h.Join();
            yield return Pause();
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        WorldSession S => h.Session;
        LocalAvatar Me => S.LocalAvatar;

        static P.ObjectInfo Seat(ulong id, string name, Vector3 at, Vector3 scale, bool touchable)
        {
            var o = FakeServer.Object(id, name, at, touchable);
            o.Spec.Scale = ProtoConvert.ToProto(scale);
            o.Spec.Rotation = ProtoConvert.ToProto(Quaternion.Euler(0f, 180f, 0f)); // facing the spawn point (-Z)
            o.Spec.Seat = true;
            return o;
        }

        /// <summary>The seat point the server would put a sitter at: the object's centre raised by half its height.</summary>
        Vector3 SeatPoint(ulong id)
        {
            Assert.IsTrue(S.Objects.TryGet(id, out var d));
            return d.Position + Vector3.up * (0.5f * d.Scale.y);
        }

        static P.ServerMessage Refusal(uint replyTo, P.ErrorCode code, string message) =>
            new P.ServerMessage { ReplyTo = replyTo, Error = new P.Error { Code = code, Message = message } };

        static P.ServerMessage Ack(uint replyTo) => new P.ServerMessage { ReplyTo = replyTo, Ack = new P.Ack() };

        static P.ServerMessage State(ulong avatar, Vector3 at, float yaw, ulong seat, string hint = null) => new P.ServerMessage
        {
            AvatarStates = new P.AvatarStates
            {
                ServerTimeMs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                States =
                {
                    new P.AvatarStates.Types.Entry
                    {
                        AvatarId = avatar,
                        Transform = new P.AvatarTransform
                        {
                            Position = ProtoConvert.ToProto(at), Yaw = yaw, Velocity = new P.Vec3(),
                            MoveMode = P.MoveMode.Walk, Animation = hint ?? (seat != 0 ? "sit" : "idle"), SeatedOn = seat,
                        },
                    },
                },
            },
        };

        /// <summary>Long enough for pushed messages to arrive and be handled.</summary>
        static IEnumerator Pause() => Wait.Seconds(0.2f);

        IEnumerator ClickOn(ulong id)
        {
            Assert.IsTrue(S.Objects.TryGet(id, out var d));
            S.Touch.PointerRay = _ => new Ray(d.Position + new Vector3(0f, 0f, -2f), Vector3.forward);
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            yield return FakeSessionHarness.Frames(2);
            h.TouchInput.Click();
            yield return FakeSessionHarness.Frames(2);
            h.TouchInput.HasPointer = false;
        }

        /// <summary>Does what the server does on a Sit: Ack, then the seated state to everyone.</summary>
        IEnumerator SitOn(ulong id)
        {
            int n = h.Server.Of(Kind.Sit).Count + 1;
            yield return ClickOn(id);
            P.ClientMessage sit = null;
            yield return h.WaitFor(Kind.Sit, n, m => sit = m);
            Assert.AreEqual(id, sit.Sit.ObjectId);
            h.Server.Send(Ack(sit.Seq));
            h.Server.Send(State(Own, SeatPoint(id), 180f, id));
            yield return Wait.For(() => Me.IsSeated, 5f, "seated");
        }

        // ---------------------------------------------------------------- clicking

        [UnityTest]
        public IEnumerator ClickingASeat_SendsSit_AndARefusalIsABriefWarning()
        {
            yield return ClickOn(Chair);
            P.ClientMessage sit = null;
            yield return h.WaitFor(Kind.Sit, 1, m => sit = m);
            Assert.AreEqual(Chair, sit.Sit.ObjectId);
            Assert.AreEqual(1, S.SitsSent);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectTouch).Count);
            Assert.IsFalse(Me.IsSeated, "the server seats the avatar, not the click");

            int notices = S.Notices.Count;
            h.Server.Send(Refusal(sit.Seq, P.ErrorCode.InvalidArgument, "seat 5 is taken"));
            yield return Wait.For(() => S.Notices.Count > notices, 5f, "the refusal");
            Assert.AreEqual("That seat is taken.", S.Notices.Last());

            yield return ClickOn(Chair);
            yield return h.WaitFor(Kind.Sit, 2, m => sit = m);
            h.Server.Send(Refusal(sit.Seq, P.ErrorCode.InvalidArgument, "object 5 is too far away to sit on (more than 10 m)"));
            yield return Wait.For(() => S.Notices.Count > notices + 1, 5f, "the second refusal");
            Assert.AreEqual("chair is too far away. Walk closer to sit on it.", S.Notices.Last());
        }

        [UnityTest]
        public IEnumerator ASeatThatIsTouchable_IsSatOnNotTouched()
        {
            yield return ClickOn(Bench);
            yield return h.WaitFor(Kind.Sit, 1, _ => { });
            Assert.AreEqual(Bench, h.Server.Of(Kind.Sit)[0].Sit.ObjectId);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectTouch).Count);
        }

        [UnityTest]
        public IEnumerator InBuildMode_AClickOnASeatSelectsInstead()
        {
            S.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);
            yield return ClickOn(Chair);
            yield return Pause();
            Assert.AreEqual(0, h.Server.Of(Kind.Sit).Count);
        }

        // ---------------------------------------------------------------- seated

        [UnityTest]
        public IEnumerator TheServerSeatsUs_AndWeKeepReportingTheSeatPoint()
        {
            yield return SitOn(Chair);
            var seat = SeatPoint(Chair);
            Assert.AreEqual(Chair, S.OwnSeat);
            Assert.AreEqual(seat, Me.transform.position);
            Assert.AreEqual(180f, Me.CurrentPose.Yaw, 0.01f);
            Assert.AreEqual(HintLine.SeatedText, h.UI.Hint.Text, "the hint says how to get up");

            // The reports go on (at the idle rate) from the seat point with the sit hint.
            int before = h.Server.Of(Kind.AvatarState).Count;
            yield return Wait.For(() => h.Server.Of(Kind.AvatarState).Count >= before + 2, 5f, "two more reports");
            var last = h.Server.Of(Kind.AvatarState).Last().AvatarState.Transform;
            Assert.AreEqual(seat, ProtoConvert.ToVector3(last.Position));
            Assert.AreEqual("sit", last.Animation);

            // Clicking the seat we sit on does nothing.
            int sits = h.Server.Of(Kind.Sit).Count;
            yield return ClickOn(Chair);
            yield return Pause();
            Assert.AreEqual(sits, h.Server.Of(Kind.Sit).Count);
            Assert.IsNull(S.Touch.Hovered);

            // Another seat: sitting there moves us.
            yield return ClickOn(Bench);
            yield return h.WaitFor(Kind.Sit, sits + 1, _ => { });
            Assert.AreEqual(Bench, h.Server.Of(Kind.Sit).Last().Sit.ObjectId);
        }

        [UnityTest]
        public IEnumerator MovingStandsUp_StaleSeatedStatesAndTheEchoAreIgnored()
        {
            yield return SitOn(Chair);
            var seat = SeatPoint(Chair);
            h.Input.Move = new Vector2(0f, 1f);
            P.ClientMessage stand = null;
            yield return h.WaitFor(Kind.Stand, 1, m => stand = m);
            h.Input.Move = Vector2.zero;
            Assert.AreEqual(1, S.StandsSent);
            Assert.IsFalse(Me.IsSeated);
            // The server had not got the Stand yet and moved the seat a hair: that must not sit us down again.
            h.Server.Send(State(Own, seat, 180f, Chair));
            yield return Pause();
            Assert.IsFalse(Me.IsSeated, "a state from before the Stand");
            h.Server.Send(Ack(stand.Seq));
            // Then the server reports us standing where we sat; we are already on our way.
            yield return new WaitForSecondsRealtime(0.25f);
            var away = Me.transform.position;
            h.Server.Send(State(Own, seat, 180f, 0));
            yield return Pause();
            Assert.Greater(Vector3.Distance(Me.transform.position, seat), 0.2f, "not pulled back onto the seat");
            Assert.GreaterOrEqual(Vector3.Distance(Me.transform.position, seat), Vector3.Distance(away, seat) - 0.05f);
            yield return Wait.For(() => !Me.IsSteppingOut, 5f, "out of the seat");
            Assert.AreEqual(HintLine.DefaultText, h.UI.Hint.Text);
            var report = h.Server.Of(Kind.AvatarState).Last().AvatarState.Transform;
            Assert.AreNotEqual("sit", report.Animation);
            Assert.Greater(Vector3.Distance(ProtoConvert.ToVector3(report.Position), seat), 0.1f, "reported away from the seat");

            // A real MoveTo later still moves us.
            h.Server.Send(State(Own, new Vector3(10f, 0f, 10f), 0f, 0, "walk"));
            yield return Pause();
            Assert.Less(Vector3.Distance(Me.transform.position, new Vector3(10f, 0f, 10f)), 0.2f);
        }

        [UnityTest]
        public IEnumerator TheStatusBarSaysSit_WhileSeated()
        {
            yield return Wait.For(() => h.UI.StatusBar.ModeText == "Walk", 5f, "Walk before sitting");
            yield return SitOn(Chair);
            yield return Wait.For(() => h.UI.StatusBar.MoveMode == UI.MoveMode.Sit, 5f, "Sit while seated");
            Assert.AreEqual("Sit", h.UI.StatusBar.ModeText);
            h.Input.Move = new Vector2(0f, 1f);
            yield return h.WaitFor(Kind.Stand, 1, _ => { });
            h.Input.Move = Vector2.zero;
            yield return Wait.For(() => h.UI.StatusBar.MoveMode == UI.MoveMode.Walk, 5f, "Walk again after standing up");
        }

        [UnityTest]
        public IEnumerator TheSeatMoving_CarriesUs_AndItGoingStandsUs()
        {
            yield return SitOn(Chair);
            // Someone moves the chair: the server moves us with it.
            var moved = new Vector3(1f, 0.45f, 5f);
            h.Server.Send(State(Own, moved, 90f, Chair));
            yield return Pause();
            Assert.IsTrue(Me.IsSeated);
            Assert.AreEqual(moved, Me.transform.position);
            Assert.AreEqual(90f, Me.CurrentPose.Yaw, 0.01f);

            // The chair is deleted: the server stands us up at the seat point.
            h.Server.Send(new P.ServerMessage { ObjectDeleted = new P.ObjectDeleted { Id = Chair, ByAvatarId = 99 } });
            h.Server.Send(State(Own, moved, 90f, 0));
            yield return Pause();
            Assert.IsFalse(Me.IsSeated);
            Assert.AreEqual(0, h.Server.Of(Kind.Stand).Count, "the server stood us up: no Stand");
            yield return Wait.For(() => !Me.IsSteppingOut && Me.IsGrounded, 5f, "standing on the ground");
            Assert.AreEqual(0f, Me.transform.position.y, 0.05f);
        }

        [UnityTest]
        public IEnumerator ASeatThatStopsBeingOne_StandsUs()
        {
            yield return SitOn(Chair);
            Assert.IsTrue(S.Objects.TryGet(Chair, out var d));
            var info = h.Server.Objects.First(o => o.Id == Chair).Clone();
            info.Spec.Seat = false;
            h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = info, ByAvatarId = 99 } });
            yield return Pause();
            Assert.IsFalse(Me.IsSeated);
            Assert.AreEqual(0, h.Server.Of(Kind.Stand).Count);
        }

        // ---------------------------------------------------------------- others

        [UnityTest]
        public IEnumerator OtherPeopleAreDrawnSittingWhereTheServerSays()
        {
            h.Server.Send(new P.ServerMessage
            {
                AvatarJoined = new P.AvatarJoined
                {
                    Avatar = new P.AvatarInfo
                    {
                        Id = 30, UserId = "u-30", Name = "Sue", Kind = P.ClientKind.Agent,
                        Transform = new P.AvatarTransform { Position = ProtoConvert.ToProto(SeatPoint(Bench)), Yaw = 180f, SeatedOn = Bench, Animation = "sit" },
                    },
                },
            });
            yield return Wait.For(() => S.RemoteAvatars.ContainsKey(30), 5f, "Sue");
            yield return Wait.Seconds(1f);
            var sue = S.RemoteAvatars[30];
            Assert.AreEqual(Bench, sue.CurrentPose.SeatedOn);
            Assert.IsTrue(sue.CurrentPose.IsSeated);
            var figure = ((HumanAvatarVisual)sue.Visual).Figure;
            Assert.Greater(figure.SitShare, 0.95f, "drawn sitting");

            // She gets up.
            h.Server.Send(State(30, SeatPoint(Bench) + new Vector3(0f, -0.45f, -0.6f), 180f, 0, "walk"));
            yield return Wait.Seconds(1.5f);
            Assert.AreEqual(0ul, sue.CurrentPose.SeatedOn);
            Assert.Less(figure.SitShare, 0.05f);
        }

        // ---------------------------------------------------------------- building

        [UnityTest]
        public IEnumerator TheSeatCheckbox_SendsTheFlag_AndUndoClearsIt()
        {
            S.SetBuildMode(true);
            S.Build.Select(Box);
            yield return FakeSessionHarness.Frames(2);
            var toggle = h.UI.RootElement.Q<Toggle>("inspectorSeat");
            Assert.IsNotNull(toggle);
            Assert.IsFalse(toggle.value);
            toggle.value = true;
            P.ClientMessage update = null;
            yield return h.WaitFor(Kind.ObjectUpdate, 1, m => update = m);
            Assert.AreEqual(Box, update.ObjectUpdate.Id);
            Assert.IsTrue(update.ObjectUpdate.HasSeat);
            Assert.IsTrue(update.ObjectUpdate.Seat);
            Assert.IsFalse(update.ObjectUpdate.HasSolid, "only the seat flag changed");

            // The server applies it and tells everyone; then undo.
            var info = h.Server.Objects.First(o => o.Id == Box).Clone();
            info.Spec.Seat = true;
            h.Server.Send(new P.ServerMessage { ReplyTo = update.Seq, ObjectUpdated = new P.ObjectUpdated { Object = info, ByAvatarId = Own } });
            yield return Wait.For(() => S.Objects.TryGet(Box, out var b) && b.Seat, 5f, "the echo");
            Assert.IsTrue(toggle.value, "the box shows the server's value");
            S.Build.Undo();
            yield return h.WaitFor(Kind.ObjectUpdate, 2, m => update = m);
            Assert.IsTrue(update.ObjectUpdate.HasSeat);
            Assert.IsFalse(update.ObjectUpdate.Seat, "undo clears it again");
        }

        [UnityTest]
        public IEnumerator TheFlagCheckboxes_HoldTheirValue_UntilTheServerAnswers()
        {
            S.SetBuildMode(true);
            S.Build.Select(Box);
            yield return FakeSessionHarness.Frames(2);
            var seat = h.UI.RootElement.Q<Toggle>("inspectorSeat");
            var solid = h.UI.RootElement.Q<Toggle>("inspectorSolid");
            var locked = h.UI.RootElement.Q<Toggle>("inspectorLocked");
            Assert.IsFalse(seat.value);
            Assert.IsTrue(solid.value);

            // Tick Seat; no echo yet: the tick stays (it used to snap back until the echo came).
            seat.value = true;
            P.ClientMessage first = null;
            yield return h.WaitFor(Kind.ObjectUpdate, 1, m => first = m);
            yield return FakeSessionHarness.Frames(10);
            Assert.IsTrue(seat.value, "Seat holds while the server has not answered");

            // Untick Solid at once: Seat stays ticked, and the second request keeps it.
            solid.value = false;
            P.ClientMessage second = null;
            yield return h.WaitFor(Kind.ObjectUpdate, 2, m => second = m);
            Assert.IsTrue(second.ObjectUpdate.HasSolid);
            Assert.IsFalse(second.ObjectUpdate.Solid);
            Assert.IsTrue(!second.ObjectUpdate.HasSeat || second.ObjectUpdate.Seat, "the second edit does not undo the first");
            yield return FakeSessionHarness.Frames(5);
            Assert.IsTrue(seat.value);
            Assert.IsFalse(solid.value, "Solid holds too");

            // The first echo (Seat on, Solid still on): neither box flickers back.
            var info = h.Server.Objects.First(o => o.Id == Box).Clone();
            info.Spec.Seat = true;
            h.Server.Send(new P.ServerMessage { ReplyTo = first.Seq, ObjectUpdated = new P.ObjectUpdated { Object = info, ByAvatarId = Own } });
            yield return Wait.For(() => S.Objects.TryGet(Box, out var b) && b.Seat, 5f, "the first echo");
            Assert.IsTrue(seat.value);
            Assert.IsFalse(solid.value, "the older echo does not tick Solid again");

            // The second echo: everything agrees.
            info = info.Clone();
            info.Spec.Solid = false;
            h.Server.Send(new P.ServerMessage { ReplyTo = second.Seq, ObjectUpdated = new P.ObjectUpdated { Object = info, ByAvatarId = Own } });
            yield return Wait.For(() => S.Objects.TryGet(Box, out var b) && !b.Solid, 5f, "the second echo");
            Assert.IsTrue(seat.value);
            Assert.IsFalse(solid.value);
            Assert.IsFalse(S.Build.HasUnconfirmedEdit(Box));

            // Locked, refused by the server: back to unticked at once.
            locked.value = true;
            P.ClientMessage third = null;
            yield return h.WaitFor(Kind.ObjectUpdate, 3, m => third = m);
            Assert.IsTrue(locked.value);
            h.Server.Send(new P.ServerMessage { ReplyTo = third.Seq, Error = new P.Error { Code = P.ErrorCode.PermissionDenied, Message = "no" } });
            yield return Wait.For(() => !locked.value, 5f, "the refusal unticks it");
        }
    }
}
