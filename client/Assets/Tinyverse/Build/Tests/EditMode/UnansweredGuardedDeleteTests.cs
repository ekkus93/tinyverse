using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Building.Tests
{
    /// <summary>
    /// A guarded delete that got no answer (follow-up K4, task L3): the history decides nothing until the glue has
    /// seen the registry settle. Removals seen meanwhile (a reconnect empties the registry) do not decide it; the
    /// steps cannot be replayed while it is open; then it is kept (deleted) or put back (still there).
    /// </summary>
    public class UnansweredGuardedDeleteTests
    {
        /// <summary>A pretend server that receives guarded deletes and answers nothing.</summary>
        sealed class SilentWorld : IUndoTarget
        {
            public readonly Dictionary<ulong, PrimData> Prims = new Dictionary<ulong, PrimData>();
            public readonly List<(ulong anchor, ulong[] expected)> GuardedDeletes = new List<(ulong, ulong[])>();
            public readonly List<PrimData> Creates = new List<PrimData>();
            ulong nextId = 100;
            int nextToken = 1;

            public ulong Add(ulong group)
            {
                var d = new PrimData
                {
                    Id = nextId++, Shape = PrimShape.Box, Position = new Vector3(nextId, 0, 0), Rotation = Quaternion.identity,
                    Scale = Vector3.one, Color = Color.white, Solid = true, LinkGroup = group,
                };
                Prims[d.Id] = d;
                return d.Id;
            }

            public bool IsInState(ulong id, in PrimData expected) => Prims.TryGetValue(id, out var cur) && BuildMath.SameState(cur, expected);
            public void RequestUpdate(ulong id, PrimData data) => Prims[id] = data;

            public DeleteCheck CheckGuardedDelete(IReadOnlyList<ulong> expected)
            {
                var anchor = Prims[expected[0]];
                var actual = Prims.Values.Where(p => p.Id == anchor.Id || (anchor.LinkGroup != 0 && p.LinkGroup == anchor.LinkGroup)).Select(p => p.Id);
                return actual.OrderBy(x => x).SequenceEqual(expected.OrderBy(x => x)) ? DeleteCheck.Ok : DeleteCheck.Changed;
            }

            public void RequestGuardedDelete(ulong anchor, IReadOnlyList<ulong> expected) => GuardedDeletes.Add((anchor, expected.ToArray()));
            public int ReserveToken() => nextToken++;
            public void RequestCreate(PrimData data, int token) => Creates.Add(data);
            public bool IsLinked(IReadOnlyList<ulong> members, bool linked) => true;
            public void RequestLink(IReadOnlyList<ulong> members) { }
            public void RequestUnlink(ulong member) { }
        }

        /// <summary>Records the creation of a two-member group and undoes it: one guarded delete is in flight.</summary>
        static (SilentWorld w, UndoHistory h, ulong anchor, ulong other) UndoAGroupCreate()
        {
            var w = new SilentWorld();
            var h = new UndoHistory();
            ulong a = w.Add(77), b = w.Add(77);
            int batch = h.NextBatch();
            h.RecordCreate(w.Prims[a], batch);
            h.RecordCreate(w.Prims[b], batch);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(1));
            Assert.That((h.UndoCount, h.RedoCount), Is.EqualTo((0, 2)), "optimistic until the answer");
            ulong anchor = w.GuardedDeletes[0].anchor;
            return (w, h, anchor, anchor == a ? b : a);
        }

        [Test]
        public void DeletedAfterAllKeepsTheHistoryAsIfItSucceeded()
        {
            var (w, h, a, b) = UndoAGroupCreate();
            Assert.That(h.NotifyDeleteUnanswered(a), Is.True);
            // The deletion arrives late, while the glue waits for its barrier: it does not decide on its own.
            h.NotifyDeleted(a);
            h.NotifyDeleted(b);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy), "not replayable while undecided");
            Assert.That(w.Creates, Is.Empty);

            Assert.That(h.ResolveUnanswered(a, deleted: true, out bool wasUndo), Is.True);
            Assert.That(wasUndo, Is.True);
            Assert.That((h.UndoCount, h.RedoCount), Is.EqualTo((0, 2)), "the undo stands");
            Assert.That(h.ResolveUnanswered(a, deleted: true, out _), Is.False, "decided once");

            // And the redo recreates them, as after any successful undo.
            w.Prims.Clear();
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Creates.Count, Is.EqualTo(2));
        }

        [Test]
        public void StillThereAfterARegistryResetPutsTheStepsBack()
        {
            var (w, h, a, b) = UndoAGroupCreate();
            Assert.That(h.NotifyDeleteUnanswered(a), Is.True);
            // A reconnect empties the registry before the new snapshot brings them back: not a deletion.
            h.NotifyDeleted(a);
            h.NotifyDeleted(b);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Nothing));

            Assert.That(h.ResolveUnanswered(a, deleted: false, out bool wasUndo), Is.True);
            Assert.That(wasUndo, Is.True);
            Assert.That((h.UndoCount, h.RedoCount), Is.EqualTo((2, 0)), "back on the undo stack, no redo entry claims a deletion");

            // The same undo can be asked again, still guarded and for the same set.
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(2));
            CollectionAssert.AreEquivalent(new[] { a, b }, w.GuardedDeletes[1].expected);
        }

        [Test]
        public void AnUnansweredRedoOfADeleteIsReportedAsARedo()
        {
            var w = new SilentWorld();
            var h = new UndoHistory();
            ulong a = w.Add(0);
            h.RecordDelete(w.Prims[a]); // the user deleted it; it is back (recreated by an earlier undo) under the same id
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(h.NotifyCreated(1, a), Is.True);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(h.NotifyDeleteUnanswered(a), Is.True);
            Assert.That(h.ResolveUnanswered(a, deleted: false, out bool wasUndo), Is.True);
            Assert.That(wasUndo, Is.False);
            Assert.That((h.UndoCount, h.RedoCount), Is.EqualTo((0, 1)), "the redo entry is kept");
        }

        [Test]
        public void ADeletionSeenBeforeTheTimeoutLeavesNothingToSettle()
        {
            var (_, h, a, b) = UndoAGroupCreate();
            h.NotifyDeleted(a);
            h.NotifyDeleted(b);
            Assert.That(h.NotifyDeleteAnswered(a), Is.True);
            Assert.That(h.NotifyDeleteUnanswered(a), Is.False, "already seen to succeed");
            Assert.That(h.ResolveUnanswered(a, deleted: false, out _), Is.False);
            Assert.That((h.UndoCount, h.RedoCount), Is.EqualTo((0, 2)));
        }
    }
}
