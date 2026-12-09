using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Review R2, on a fake server whose replies the test holds: a history unit whose guarded delete is in flight
    /// cannot be replayed the other way, from the buttons or the shortcuts, and no create or extra delete goes out.
    /// It becomes available again after a refusal, or after the success reply and all the removals.
    /// </summary>
    public sealed class GuardedHistoryPendingSessionTests
    {
        const ulong A = 11, B = 12, C = 13, D = 14;
        FakeSessionHarness h;
        readonly Dictionary<ulong, P.ObjectInfo> world = new Dictionary<ulong, P.ObjectInfo>();

        WorldSession S => h.Session;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // Short, so a held guarded delete times out quickly where a test wants that.
            h = new FakeSessionHarness { RequestTimeout = TimeSpan.FromSeconds(3) };
            foreach (var (id, x, g) in new[] { (A, -3f, 7UL), (B, 0f, 7UL), (C, 3f, 0UL), (D, 6f, 0UL) })
            {
                var o = FakeServer.Object(id, "o" + id, new Vector3(x, 1f, 3f));
                o.Spec.LinkGroup = g;
                h.Server.Objects.Add(o);
                world[id] = o;
            }
            yield return h.Join();
            S.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        static P.ServerMessage Refusal(uint replyTo, P.ErrorCode code, string message) =>
            new P.ServerMessage { ReplyTo = replyTo, Error = new P.Error { Code = code, Message = message } };

        int Guarded => h.Server.Of(Kind.ObjectDeleteGuarded).Count;
        int Ordinary => h.Server.Of(Kind.ObjectDelete).Count;
        int Creates => h.Server.Of(Kind.ObjectCreate).Count;
        bool Toasted(string text) => h.UI.Toasts.Messages.Any(m => m.Contains(text));
        string Toasts => string.Join("; ", h.UI.Toasts.Messages);

        IEnumerator Duplicate(ulong[] sources, ulong[] copies, ulong group)
        {
            int n = h.Server.Of(Kind.ObjectDuplicate).Count + 1;
            S.Build.DuplicateSelection();
            P.ClientMessage dup = null;
            yield return h.WaitFor(Kind.ObjectDuplicate, n, m => dup = m);
            for (int i = 0; i < sources.Length; i++)
            {
                var copy = world[sources[i]].Clone();
                copy.Id = copies[i];
                copy.Spec.LinkGroup = group;
                copy.Spec.Position.X += 0.5f;
                copy.Origin = new P.ObjectOrigin { CreatorId = copy.OwnerId, Copy = true, Transfer = true, Modify = true };
                world[copy.Id] = copy;
                h.Server.Send(new P.ServerMessage { ReplyTo = dup.Seq, ObjectCreated = new P.ObjectCreated { Object = copy, ByAvatarId = 7 } });
            }
            yield return Wait.For(() => copies.All(id => S.Objects.Contains(id)), 5f, "the copies");
            yield return Wait.For(() => S.Build.History.UndoCount >= copies.Length, 5f, "the copies in the history");
        }

        IEnumerator CreateFromRequest(int n, ulong newId)
        {
            P.ClientMessage create = null;
            yield return h.WaitFor(Kind.ObjectCreate, n, m => create = m);
            var info = new P.ObjectInfo { Id = newId, OwnerId = "owner-1", Spec = create.ObjectCreate.Spec.Clone() };
            info.Spec.LinkGroup = 0;
            world[newId] = info;
            h.Server.Send(new P.ServerMessage { ReplyTo = create.Seq, ObjectCreated = new P.ObjectCreated { Object = info, ByAvatarId = 7 } });
            yield return Wait.For(() => S.Objects.Contains(newId), 5f, "recreated");
        }

        /// <summary>Removal events for these objects; the first carries the reply to the request when replyTo is not 0.</summary>
        IEnumerator Deleted(uint replyTo, params ulong[] ids)
        {
            foreach (var id in ids)
            {
                world.Remove(id);
                h.Server.Send(new P.ServerMessage { ReplyTo = id == ids[0] ? replyTo : 0, ObjectDeleted = new P.ObjectDeleted { Id = id, ByAvatarId = 7 } });
            }
            yield return Wait.For(() => ids.All(id => !S.Objects.Contains(id)), 5f, "the deletion");
        }

        /// <summary>The premature opposite action: nothing is sent and the controls agree.</summary>
        IEnumerator PrematureRedo(int guardedBefore)
        {
            int creates = Creates;
            Assert.IsFalse(S.Build.CanRedo, "the Redo button is disabled");
            S.Build.Redo(); // what the shortcut does
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(creates, Creates, "no recreate is sent");
            Assert.AreEqual(guardedBefore, Guarded, "no extra delete");
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator RedoPressedBeforeTheUndoOfACreateIsAnsweredSendsNothingThenSuccessMakesItAvailable()
        {
            S.Build.Select(C);
            yield return Duplicate(new[] { C }, new ulong[] { 90 }, 0);
            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);

            yield return PrematureRedo(1);
            Assert.IsTrue(Toasted("waiting for the server"), Toasts);
            Assert.IsFalse(S.Build.CanUndo);

            yield return Deleted(g.Seq, 90);
            yield return Wait.For(() => S.Build.CanRedo, 5f, "redo available after the success");
            Assert.AreEqual(1, S.Build.History.RedoCount);
            Assert.AreEqual(0, S.Build.History.UndoCount);
            S.Build.Redo();
            yield return CreateFromRequest(1, 91);
            Assert.AreEqual(1, Creates, "exactly one recreate");
            Assert.AreEqual(1, Guarded);
        }

        [UnityTest]
        public IEnumerator RedoPressedBeforeTheUndoOfACreateIsAnsweredThenRefusalRestoresTheUnit()
        {
            S.Build.Select(C);
            yield return Duplicate(new[] { C }, new ulong[] { 90 }, 0);
            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            yield return PrematureRedo(1);

            h.Server.Send(Refusal(g.Seq, P.ErrorCode.InvalidArgument, "the group of object 90 changed"));
            yield return Wait.For(() => Toasted("link group changed"), 5f, "the refusal");
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo, "no redo entry claims success");
            Assert.AreEqual(0, Creates);
            Assert.IsTrue(S.Objects.Contains(90));

            // A late success for the same request changes nothing, and the unit can be undone again.
            h.Server.Send(new P.ServerMessage { ReplyTo = g.Seq, Ack = new P.Ack() });
            yield return FakeSessionHarness.Frames(3);
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo);
            S.Build.Undo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 2, _ => { });
            Assert.AreEqual(0, Ordinary);
        }

        /// <summary>Deletes C, undoes it (recreated as 50) and redoes: the guarded delete of 50 is in flight.</summary>
        IEnumerator RedoOfADelete(Action<P.ClientMessage> got)
        {
            S.Build.Select(C);
            S.Build.DeleteSelection();
            P.ClientMessage del = null;
            yield return h.WaitFor(Kind.ObjectDelete, 1, m => del = m);
            yield return Deleted(del.Seq, C);
            S.Build.Undo();
            yield return CreateFromRequest(1, 50);
            yield return Wait.For(() => S.Build.CanRedo, 5f, "redo of the delete");
            S.Build.Redo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, got);
        }

        [UnityTest]
        public IEnumerator UndoPressedBeforeTheRedoOfADeleteIsAnsweredSendsNothingThenSuccessMakesItAvailable()
        {
            P.ClientMessage g = null;
            yield return RedoOfADelete(m => g = m);
            Assert.AreEqual(50UL, g.ObjectDeleteGuarded.Id);

            Assert.IsFalse(S.Build.CanUndo, "the Undo button is disabled");
            S.Build.Undo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(1, Creates, "no create beyond the earlier undo's");
            Assert.AreEqual(1, Guarded);
            Assert.AreEqual(1, Ordinary, "only the user's own delete");

            yield return Deleted(g.Seq, 50);
            yield return Wait.For(() => S.Build.CanUndo, 5f, "undo available after the success");
            S.Build.Undo();
            yield return CreateFromRequest(2, 51);
            Assert.AreEqual(2, Creates);
        }

        [UnityTest]
        public IEnumerator UndoPressedBeforeTheRedoOfADeleteIsAnsweredThenRefusalRestoresTheUnit()
        {
            P.ClientMessage g = null;
            yield return RedoOfADelete(m => g = m);
            S.Build.Undo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(1, Creates);

            h.Server.Send(Refusal(g.Seq, P.ErrorCode.InvalidArgument, "the group changed"));
            yield return Wait.For(() => Toasted("link group changed"), 5f, "the refusal");
            Assert.IsTrue(S.Build.CanRedo, "the redo entry is back");
            Assert.IsFalse(S.Build.CanUndo, "no undo entry claims the deletion");
            Assert.IsTrue(S.Objects.Contains(50));
            S.Build.Redo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 2, _ => { });
            Assert.AreEqual(1, Creates);
        }

        [UnityTest]
        public IEnumerator AGroupStaysUnavailableThroughAnUnrelatedRemovalAndPartialRemovalsUntilAllMembersAreGone()
        {
            S.Build.Select(A);
            yield return Duplicate(new[] { A, B }, new ulong[] { 90, 91 }, 9);
            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            Assert.AreEqual(1, Guarded, "one request for the group");

            // Someone else deletes an unrelated object, and the success reply arrives with only one member's removal.
            yield return Deleted(0, D);
            yield return PrematureRedo(1);
            yield return Deleted(g.Seq, 90);
            yield return FakeSessionHarness.Frames(3);
            Assert.IsFalse(S.Build.CanRedo, "one member is still there");
            yield return PrematureRedo(1);

            yield return Deleted(0, 91);
            yield return Wait.For(() => S.Build.CanRedo, 5f, "the whole group is gone");
            S.Build.Redo();
            yield return CreateFromRequest(1, 92);
            yield return CreateFromRequest(2, 93);
            Assert.AreEqual(2, Creates, "each member recreated once");
        }

        [UnityTest]
        public IEnumerator AMemberRemovedByAnotherUserBeforeTheReplyDoesNotSettleTheRequest()
        {
            S.Build.Select(A);
            yield return Duplicate(new[] { A, B }, new ulong[] { 90, 91 }, 9);
            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            yield return Deleted(0, 90, 91); // no reply yet: not the server's answer to this request
            yield return PrematureRedo(1);

            h.Server.Send(Refusal(g.Seq, P.ErrorCode.NotFound, "gone"));
            yield return Wait.For(() => S.Build.CanUndo, 5f, "the refusal restored the steps");
            Assert.AreEqual(2, S.Build.History.UndoCount);
            Assert.AreEqual(0, S.Build.History.RedoCount);
        }

        [UnityTest]
        public IEnumerator OldServerRefusalWhileRedoIsPressedRestoresTheUnitWithoutOrdinaryDelete()
        {
            S.Build.Select(C);
            yield return Duplicate(new[] { C }, new ulong[] { 90 }, 0);
            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            yield return PrematureRedo(1);
            h.Server.Send(Refusal(g.Seq, P.ErrorCode.BadRequest, "message has no body"));
            yield return Wait.For(() => Toasted("too old"), 5f, "the old-server message");
            Assert.AreEqual(0, Ordinary, "never an ordinary delete");
            Assert.AreEqual(0, Creates);
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo);
        }

        [UnityTest]
        public IEnumerator TimeoutKeepsTheUnitUnavailableUntilTheBarrierSettlesAndALateReplyDoesNotSettleTwice()
        {
            h.Dispose();
            h = new FakeSessionHarness { RequestTimeout = TimeSpan.FromSeconds(1) };
            var o = FakeServer.Object(C, "c", new Vector3(3f, 1f, 3f));
            h.Server.Objects.Add(o);
            world.Clear();
            world[C] = o;
            yield return h.Join();
            S.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);

            S.Build.Select(C);
            yield return Duplicate(new[] { C }, new ulong[] { 90 }, 0);
            S.Build.Undo();
            P.ClientMessage g = null, observe = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            yield return h.WaitFor(Kind.Observe, 1, m => observe = m);
            yield return PrematureRedo(1);
            Assert.IsFalse(Toasted("did not answer"), Toasts);

            // Still there: the step goes back once; a late refusal afterwards is shown once and settles nothing more.
            h.Server.Send(new P.ServerMessage { ReplyTo = observe.Seq, Observation = new P.Observation { Radius = observe.Observe.Radius } });
            yield return Wait.For(() => Toasted("still there"), 5f, "the outcome");
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo);
            h.Server.Send(Refusal(g.Seq, P.ErrorCode.InvalidArgument, "late"));
            yield return FakeSessionHarness.Frames(5);
            Assert.IsTrue(S.Build.CanUndo, "the late reply does not settle it a second time");
            Assert.IsFalse(S.Build.CanRedo);
            Assert.AreEqual(1, S.Build.History.UndoCount);
            Assert.AreEqual(0, S.Build.History.RedoCount);
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator ReconnectKeepsTheUnitUnavailableUntilTheSnapshotAndNeverFallsBackToOrdinaryDelete()
        {
            S.Build.Select(C);
            yield return Duplicate(new[] { C }, new ulong[] { 90 }, 0);
            S.Build.Undo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, _ => { });
            yield return PrematureRedo(1);

            h.Server.Objects.Add(world[90].Clone()); // the new snapshot still has the copy
            int welcomes = S.WelcomeCount;
            h.Server.Current.Drop();
            yield return Wait.For(() => S.WelcomeCount > welcomes && S.SnapshotComplete, 10f, "the reconnect");
            yield return Wait.For(() => Toasted("did not answer"), 5f, "the outcome");
            Assert.IsTrue(S.Objects.Contains(90));
            Assert.IsTrue(S.Build.CanUndo, "put back after the snapshot");
            Assert.IsFalse(S.Build.CanRedo);
            Assert.AreEqual(0, Ordinary);
            Assert.AreEqual(0, Creates);
        }
    }
}
