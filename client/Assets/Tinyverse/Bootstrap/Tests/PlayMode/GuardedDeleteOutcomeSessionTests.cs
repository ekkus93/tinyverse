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
    /// What an undo's guarded delete reports when the server does not answer in time, or refuses it (follow-up K4
    /// and K5, task L3), on a fake server. A timeout decides nothing at once: the session sends an Observe (a request
    /// the server answers after the delete) and decides on what the registry shows once it is answered, or once a
    /// reconnect's snapshot is complete. The barrier here is the client's own Observe arriving at the fake server,
    /// never a fixed wait.
    /// </summary>
    public sealed class GuardedDeleteOutcomeSessionTests
    {
        const ulong C = 13, Copy = 90;
        FakeSessionHarness h;
        readonly Dictionary<ulong, P.ObjectInfo> world = new Dictionary<ulong, P.ObjectInfo>();

        WorldSession S => h.Session;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // Short, so the guarded delete times out quickly; the other requests here are answered at once.
            h = new FakeSessionHarness { RequestTimeout = TimeSpan.FromSeconds(1) };
            var o = FakeServer.Object(C, "c", new Vector3(3f, 1f, 3f));
            h.Server.Objects.Add(o);
            world[C] = o;
            yield return h.Join();
            S.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        string Toasts => string.Join("; ", h.UI.Toasts.Messages);
        bool Toasted(string text) => h.UI.Toasts.Messages.Any(m => m.Contains(text));
        string ToastWith(string text) => h.UI.Toasts.Messages.LastOrDefault(m => m.Contains(text));

        /// <summary>Duplicates C into a loose copy, then undoes it: returns the guarded delete the undo sent.</summary>
        IEnumerator DuplicateAndUndo(Action<P.ClientMessage> got)
        {
            S.Build.Select(C);
            S.Build.DuplicateSelection();
            P.ClientMessage dup = null;
            yield return h.WaitFor(Kind.ObjectDuplicate, 1, m => dup = m);
            var copy = world[C].Clone();
            copy.Id = Copy;
            copy.Spec.Position.X += 0.5f;
            copy.Origin = new P.ObjectOrigin { CreatorId = copy.OwnerId, Copy = true, Transfer = true, Modify = true };
            world[Copy] = copy;
            h.Server.Send(new P.ServerMessage { ReplyTo = dup.Seq, ObjectCreated = new P.ObjectCreated { Object = copy, ByAvatarId = 7 } });
            yield return Wait.For(() => S.Objects.Contains(Copy) && S.Build.CanUndo, 5f, "the copy in the history");

            S.Build.Undo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, got);
            Assert.AreEqual(1, S.Build.History.RedoCount, "optimistic until the answer");
            Assert.IsFalse(S.Build.CanRedo, "but not replayable until it settles");
        }

        /// <summary>
        /// Waits for the barrier the session sends once the guarded delete timed out: it proves the timeout fired, and
        /// nothing may have been decided before it is answered.
        /// </summary>
        IEnumerator Barrier(Action<P.ClientMessage> got)
        {
            yield return h.WaitFor(Kind.Observe, 1, got);
            Assert.IsFalse(Toasted("did not answer"), "nothing decided before the barrier is answered: " + Toasts);
            Assert.IsTrue(S.Build.History.RedoCount == 1 && S.Build.History.UndoCount == 0, "the steps wait where the request put them");
            Assert.IsFalse(S.Build.CanRedo || S.Build.CanUndo, "and cannot be replayed");
        }

        static P.ServerMessage Answer(P.ClientMessage observe) =>
            new P.ServerMessage { ReplyTo = observe.Seq, Observation = new P.Observation { Radius = observe.Observe.Radius } };

        void AssertNobodyBlamed()
        {
            Assert.IsFalse(Toasted("someone else"), Toasts);
            Assert.IsFalse(Toasted("link group changed"), Toasts);
        }

        [UnityTest]
        public IEnumerator ATimedOutUndoWhoseObjectsWereDeletedAfterAllStands()
        {
            P.ClientMessage g = null, observe = null;
            yield return DuplicateAndUndo(m => g = m);
            yield return Barrier(m => observe = m);

            // While undecided, the step cannot be replayed.
            S.Build.Redo();
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectCreate).Count, "no redo while undecided");
            Assert.IsTrue(Toasted("waiting for the server"), Toasts);

            // The server did delete it, late; then it answers the barrier.
            world.Remove(Copy);
            h.Server.Send(new P.ServerMessage { ReplyTo = g.Seq, ObjectDeleted = new P.ObjectDeleted { Id = Copy, ByAvatarId = 7 } });
            h.Server.Send(Answer(observe));
            yield return Wait.For(() => Toasted("did not answer"), 5f, "the outcome");
            StringAssert.Contains("were deleted", ToastWith("did not answer"));
            AssertNobodyBlamed();
            Assert.IsFalse(S.Objects.Contains(Copy));
            Assert.IsTrue(S.Build.CanRedo, "the undo stands");
            Assert.IsFalse(S.Build.CanUndo);

            // And redo recreates the copy, as after any undo that went through.
            S.Build.Redo();
            yield return h.WaitFor(Kind.ObjectCreate, 1, _ => { });
        }

        [UnityTest]
        public IEnumerator ATimedOutUndoWhoseObjectsAreStillThereIsPutBack()
        {
            P.ClientMessage g = null, observe = null;
            yield return DuplicateAndUndo(m => g = m);
            yield return Barrier(m => observe = m);

            h.Server.Send(Answer(observe));
            yield return Wait.For(() => Toasted("did not answer"), 5f, "the outcome");
            StringAssert.Contains("still there", ToastWith("did not answer"));
            AssertNobodyBlamed();
            Assert.IsTrue(S.Objects.Contains(Copy));
            Assert.IsTrue(S.Build.CanUndo, "the step is back");
            Assert.IsFalse(S.Build.CanRedo, "no redo entry claims a deletion");

            // Trying again asks again, guarded.
            S.Build.Undo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 2, _ => { });
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectDelete).Count);
        }

        [UnityTest]
        public IEnumerator ARefusalArrivingAfterTheTimeoutIsShownAsTheRefusal()
        {
            P.ClientMessage g = null, observe = null;
            yield return DuplicateAndUndo(m => g = m);
            yield return Barrier(m => observe = m);

            h.Server.Send(new P.ServerMessage { ReplyTo = g.Seq, Error = new P.Error { Code = P.ErrorCode.InvalidArgument, Message = "object 90 is now in a group of 2 (expected 1)" } });
            h.Server.Send(Answer(observe));
            yield return Wait.For(() => Toasted("link group changed"), 5f, "the refusal");
            StringAssert.Contains("(object 90 is now in a group of 2 (expected 1))", ToastWith("link group changed"));
            Assert.IsFalse(Toasted("That value is not allowed"), "no generic error toast as well: " + Toasts);
            Assert.IsFalse(Toasted("did not answer"), Toasts);
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo);
        }

        [UnityTest]
        public IEnumerator AConnectionLostAfterTheRequestIsDecidedByTheNewSnapshot()
        {
            P.ClientMessage g = null;
            yield return DuplicateAndUndo(m => g = m);
            // The server deleted the copy, then the connection dropped before its answer: the snapshot after the
            // reconnect (built from Server.Objects, which never had the copy) shows it gone.
            int welcomes = S.WelcomeCount;
            h.Server.Current.Drop();
            yield return Wait.For(() => S.WelcomeCount > welcomes && S.SnapshotComplete, 10f, "the reconnect");
            yield return Wait.For(() => Toasted("did not answer"), 5f, "the outcome");
            StringAssert.Contains("were deleted", ToastWith("did not answer"));
            AssertNobodyBlamed();
            Assert.IsTrue(S.Build.CanRedo, "the undo stands");
            Assert.IsFalse(S.Build.CanUndo);
        }

        [UnityTest]
        public IEnumerator AConnectionLostWhileTheObjectsStillExistPutsTheStepBack()
        {
            P.ClientMessage g = null;
            yield return DuplicateAndUndo(m => g = m);
            h.Server.Objects.Add(world[Copy].Clone()); // the next snapshot still has the copy
            int welcomes = S.WelcomeCount;
            h.Server.Current.Drop();
            yield return Wait.For(() => S.WelcomeCount > welcomes && S.SnapshotComplete, 10f, "the reconnect");
            yield return Wait.For(() => Toasted("did not answer"), 5f, "the outcome");
            StringAssert.Contains("still there", ToastWith("did not answer"));
            AssertNobodyBlamed();
            Assert.IsTrue(S.Objects.Contains(Copy));
            Assert.IsTrue(S.Build.CanUndo, "the step is back");
            Assert.IsFalse(S.Build.CanRedo);
        }

        [UnityTest]
        public IEnumerator NoAnswerToTheBarrierEitherEndsAtTheBoundAndPutsTheStepBack()
        {
            S.GuardedDeleteSettleTimeout = TimeSpan.FromSeconds(1.5);
            P.ClientMessage g = null, observe = null;
            yield return DuplicateAndUndo(m => g = m);
            yield return Barrier(m => observe = m);
            // The server stays silent: the settle ends at its bound.
            yield return Wait.For(() => Toasted("did not answer"), 10f, "the outcome");
            StringAssert.Contains("not known", ToastWith("did not answer"));
            AssertNobodyBlamed();
            Assert.IsTrue(S.Build.CanUndo, "put back");
            Assert.IsFalse(S.Build.CanRedo);
        }

        [UnityTest]
        public IEnumerator AGroupChangeIsRecognisedByCodeAndKindNotByItsWording()
        {
            P.ClientMessage g = null;
            yield return DuplicateAndUndo(m => g = m);
            // No "changed" in the text: the INVALID_ARGUMENT answering this ObjectDeleteGuarded is what counts.
            h.Server.Send(new P.ServerMessage { ReplyTo = g.Seq, Error = new P.Error { Code = P.ErrorCode.InvalidArgument, Message = "object 90 is now in a group of 2 (expected 1)" } });
            yield return Wait.For(() => S.Build.CanUndo, 5f, "the refusal");
            Assert.IsTrue(Toasted("link group changed"), Toasts);
            StringAssert.Contains("(object 90 is now in a group of 2 (expected 1))", ToastWith("link group changed"), "the server's message as detail");
            Assert.IsFalse(S.Build.CanRedo);
        }
    }
}
