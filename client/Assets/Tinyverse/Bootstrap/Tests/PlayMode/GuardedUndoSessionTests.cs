using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Undo of a create or duplicate and redo of a delete on a fake server (follow-up A1, task U2): they send only
    /// <c>ObjectDeleteGuarded</c> with the recorded member set, check the registry first, and never fall back to an
    /// ordinary <c>ObjectDelete</c>, which would take the object's whole current group. The ordinary Delete key still
    /// sends <c>ObjectDelete</c>.
    /// </summary>
    public sealed class GuardedUndoSessionTests
    {
        const ulong A = 11, B = 12, C = 13, D = 14;
        FakeSessionHarness h;
        readonly Dictionary<ulong, P.ObjectInfo> world = new Dictionary<ulong, P.ObjectInfo>();

        WorldSession S => h.Session;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            // A and B are one group; C and D are loose.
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
        bool Toasted(string text) => h.UI.Toasts.Messages.Any(m => m.Contains(text));

        /// <summary>The server announces the object's new link group (0: loose) to everyone.</summary>
        IEnumerator SetGroup(ulong group, params ulong[] ids)
        {
            foreach (var id in ids)
            {
                world[id].Spec.LinkGroup = group;
                h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = world[id].Clone(), ByAvatarId = 9 } });
            }
            yield return Wait.For(() => ids.All(id => S.Objects.TryGet(id, out var d) && d.LinkGroup == group), 5f, "the link group");
        }

        /// <summary>Duplicates the selection; the server answers with one copy per source under the given ids.</summary>
        IEnumerator Duplicate(int n, ulong[] sources, ulong[] copies, ulong group)
        {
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

        /// <summary>Answers the n-th ObjectCreate with a new loose object under <paramref name="newId"/>.</summary>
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

        /// <summary>The server deletes these objects and tells everyone (and answers the request).</summary>
        IEnumerator Deleted(uint replyTo, params ulong[] ids)
        {
            foreach (var id in ids)
            {
                world.Remove(id);
                h.Server.Send(new P.ServerMessage { ReplyTo = id == ids[0] ? replyTo : 0, ObjectDeleted = new P.ObjectDeleted { Id = id, ByAvatarId = 7 } });
            }
            yield return Wait.For(() => ids.All(id => !S.Objects.Contains(id)), 5f, "the deletion");
        }

        static void AssertSet(P.ClientMessage m, params ulong[] ids) =>
            CollectionAssert.AreEquivalent(ids, m.ObjectDeleteGuarded.ExpectedIds.ToArray());

        [UnityTest]
        public IEnumerator LooseCopyLinkedBySecondBuilderIsNotDeletedByUndo()
        {
            S.Build.Select(C);
            yield return Duplicate(1, new[] { C }, new ulong[] { 90 }, 0);
            // Another builder links the copy to D before this one presses Undo.
            yield return SetGroup(5, 90, D);

            S.Build.Undo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, Guarded, "nothing is sent for a stale unit");
            Assert.AreEqual(0, Ordinary, "never the ordinary delete");
            Assert.IsTrue(Toasted("link group changed"), string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(S.Objects.Contains(90) && S.Objects.Contains(D));
            Assert.IsTrue(S.Build.CanUndo, "the unit is untouched");
            Assert.IsFalse(S.Build.CanRedo, "no redo entry claims the copy was deleted");

            // Once the group is as recorded again, the same undo goes through, for the copy alone.
            yield return SetGroup(0, 90, D);
            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            Assert.AreEqual(90UL, g.ObjectDeleteGuarded.Id);
            AssertSet(g, 90);
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator DuplicatedGroupRefusesWhenAMemberWasAddedOrTheGroupWasDissolved()
        {
            S.Build.Select(A);
            yield return Duplicate(1, new[] { A, B }, new ulong[] { 90, 91 }, 9);

            // Someone links D into the copies' group.
            yield return SetGroup(9, 90, 91, D);
            S.Build.Undo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, Guarded);
            Assert.IsTrue(Toasted("link group changed"));
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo);

            // Someone dissolves it: the copies are loose, not the group that was recorded.
            yield return SetGroup(0, 90, 91, D);
            S.Build.Undo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, Guarded);
            Assert.AreEqual(0, Ordinary);
            Assert.IsTrue(S.Objects.Contains(90) && S.Objects.Contains(91) && S.Objects.Contains(D));
            Assert.IsFalse(S.Build.CanRedo);
        }

        [UnityTest]
        public IEnumerator SoloUndoRedoUndoSendsTheServerAssignedIdEachTime()
        {
            S.Build.Select(C);
            yield return Duplicate(1, new[] { C }, new ulong[] { 90 }, 0);

            S.Build.Undo();
            P.ClientMessage g1 = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g1 = m);
            Assert.AreEqual(90UL, g1.ObjectDeleteGuarded.Id);
            AssertSet(g1, 90);
            yield return Deleted(g1.Seq, 90);
            yield return Wait.For(() => S.Build.CanRedo, 5f, "the guarded delete settled");

            S.Build.Redo();
            yield return CreateFromRequest(1, 91);
            yield return Wait.For(() => S.Build.CanUndo, 5f, "undo again");
            S.Build.Undo();
            P.ClientMessage g2 = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 2, m => g2 = m);
            Assert.AreEqual(91UL, g2.ObjectDeleteGuarded.Id, "the recreated object's id, not the old one");
            AssertSet(g2, 91);
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator GroupUndoRedoUndoSendsTheWholeRecordedGroupAndWaitsForTheRelink()
        {
            S.Build.Select(A);
            yield return Duplicate(1, new[] { A, B }, new ulong[] { 90, 91 }, 9);

            S.Build.Undo();
            P.ClientMessage g1 = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g1 = m);
            AssertSet(g1, 90, 91);
            Assert.AreEqual(1, Guarded, "one request for the group");
            yield return Deleted(g1.Seq, 90, 91);
            yield return Wait.For(() => S.Build.CanRedo, 5f, "the guarded delete settled");

            // Redo recreates both (loose) and the glue links them again.
            S.Build.Redo();
            yield return CreateFromRequest(1, 92);
            yield return CreateFromRequest(2, 93);
            P.ClientMessage link = null;
            yield return h.WaitFor(Kind.ObjectLink, 1, m => link = m);
            CollectionAssert.AreEquivalent(new ulong[] { 92, 93 }, link.ObjectLink.ObjectIds.ToArray());

            // The link is not confirmed yet: undoing now would delete a group that does not exist on the server.
            S.Build.Undo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(1, Guarded, "nothing more is sent");
            Assert.IsTrue(Toasted("still being linked"), string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(S.Build.CanUndo);

            yield return SetGroup(10, 92, 93);
            S.Build.Undo();
            P.ClientMessage g2 = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 2, m => g2 = m);
            AssertSet(g2, 92, 93);
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator RedoOfAGroupDeletionIsRefusedOnceAnotherBuilderLinkedIntoTheRestoredGroup()
        {
            S.Build.Select(A);
            S.Build.DeleteSelection();
            P.ClientMessage del = null;
            yield return h.WaitFor(Kind.ObjectDelete, 1, m => del = m);
            Assert.AreEqual(0, Guarded, "the user's own Delete is the ordinary delete");
            yield return Deleted(del.Seq, A, B);

            S.Build.Undo();
            yield return CreateFromRequest(1, 50);
            yield return CreateFromRequest(2, 51);
            yield return h.WaitFor(Kind.ObjectLink, 1, m => { });
            yield return SetGroup(11, 50, 51);

            // Another builder links the loose object C into the restored group.
            yield return SetGroup(11, 50, 51, C);
            Assert.IsTrue(S.Build.CanRedo);
            S.Build.Redo();
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, Guarded);
            Assert.AreEqual(1, Ordinary, "only the user's own delete");
            Assert.IsTrue(Toasted("link group changed"));
            Assert.IsTrue(S.Objects.Contains(50) && S.Objects.Contains(51) && S.Objects.Contains(C));
            Assert.IsTrue(S.Build.CanRedo, "the redo entry is kept");
            Assert.IsFalse(S.Build.CanUndo, "and no undo entry claims the deletion happened");

            // C leaves the group again: the redo now deletes exactly the restored members.
            yield return SetGroup(0, C);
            yield return SetGroup(11, 50, 51);
            S.Build.Redo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            AssertSet(g, 50, 51);
            Assert.AreEqual(1, Ordinary);
        }

        [UnityTest]
        public IEnumerator ServerRefusalAfterPreflightRestoresTheUnitAndShowsWhy()
        {
            S.Build.Select(C);
            yield return Duplicate(1, new[] { C }, new ulong[] { 90 }, 0);

            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            // A link request was already in flight on the server: it refuses the guarded delete.
            h.Server.Send(Refusal(g.Seq, P.ErrorCode.InvalidArgument, "the group of object 90 changed since the request; nothing was deleted"));
            yield return Wait.For(() => Toasted("link group changed"), 5f, "the refusal message");
            Assert.IsTrue(S.Objects.Contains(90));
            Assert.IsTrue(S.Build.CanUndo, "the step is back");
            Assert.IsFalse(S.Build.CanRedo, "no redo entry claims success");
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator OldServerAnswersBadRequestAndNothingFallsBackToOrdinaryDelete()
        {
            S.Build.Select(C);
            yield return Duplicate(1, new[] { C }, new ulong[] { 90 }, 0);

            S.Build.Undo();
            P.ClientMessage g = null;
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => g = m);
            h.Server.Send(Refusal(g.Seq, P.ErrorCode.BadRequest, "message has no body"));
            yield return Wait.For(() => Toasted("too old"), 5f, "the old-server message");
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, Ordinary, "never an ordinary delete");
            Assert.IsTrue(S.Objects.Contains(90));
            Assert.IsTrue(S.Build.CanUndo);
            Assert.IsFalse(S.Build.CanRedo);

            // Trying again asks again, still guarded.
            S.Build.Undo();
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 2, m => { });
            Assert.AreEqual(0, Ordinary);
        }

        [UnityTest]
        public IEnumerator OrdinaryDeleteStillSendsObjectDeleteForTheWholeGroup()
        {
            S.Build.Select(A);
            S.Build.DeleteSelection();
            P.ClientMessage del = null;
            yield return h.WaitFor(Kind.ObjectDelete, 1, m => del = m);
            Assert.IsTrue(del.ObjectDelete.Id == A || del.ObjectDelete.Id == B);
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(1, Ordinary);
            Assert.AreEqual(0, Guarded);
        }
    }
}
