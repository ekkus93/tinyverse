using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Building.Tests
{
    /// <summary>
    /// Review R2: a history unit whose guarded delete is in flight is unavailable for replay in either direction until
    /// the request settles (a refusal, or the server's success plus all expected removals in the registry). The server
    /// is held: nothing is delivered until the test does.
    /// </summary>
    public class GuardedHistorySettleTests
    {
        sealed class HeldWorld : IUndoTarget
        {
            public readonly Dictionary<ulong, PrimData> Prims = new Dictionary<ulong, PrimData>();
            public readonly List<(ulong anchor, ulong[] expected)> GuardedDeletes = new List<(ulong, ulong[])>();
            public readonly List<(PrimData data, int token)> Creates = new List<(PrimData, int)>();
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
            public void RequestCreate(PrimData data, int token) => Creates.Add((data, token));
            public bool IsLinked(IReadOnlyList<ulong> members, bool linked) => true;
            public void RequestLink(IReadOnlyList<ulong> members) { }
            public void RequestUnlink(ulong member) { }

            /// <summary>The objects leave the registry, one event each.</summary>
            public void Remove(UndoHistory h, params ulong[] ids)
            {
                foreach (var id in ids) { Prims.Remove(id); h.NotifyDeleted(id); }
            }
        }

        static (HeldWorld w, UndoHistory h, ulong[] ids, ulong anchor) UndoCreated(int members)
        {
            var w = new HeldWorld();
            var h = new UndoHistory();
            var ids = Enumerable.Range(0, members).Select(_ => w.Add(members > 1 ? 77UL : 0UL)).ToArray();
            int batch = members > 1 ? h.NextBatch() : 0;
            foreach (var id in ids) h.RecordCreate(w.Prims[id], batch);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(1));
            return (w, h, ids, w.GuardedDeletes[0].anchor);
        }

        [Test]
        public void RedoIsUnavailableWhileTheUndoOfACreateIsInFlight()
        {
            var (w, h, ids, anchor) = UndoCreated(1);
            Assert.That(h.CanRedo, Is.False, "the button agrees with the shortcut");
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            Assert.That(w.Creates, Is.Empty, "no recreate is sent");
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(1));

            w.Remove(h, ids);
            Assert.That(h.CanRedo, Is.False, "the removal alone is not the server's answer");
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            Assert.That(h.NotifyDeleteAnswered(anchor), Is.True, "answered, and every removal is already in");
            Assert.That(h.CanRedo, Is.True);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Creates.Count, Is.EqualTo(1));
        }

        [Test]
        public void UndoIsUnavailableWhileTheRedoOfADeleteIsInFlight()
        {
            var w = new HeldWorld();
            var h = new UndoHistory();
            ulong a = w.Add(0);
            h.RecordDelete(w.Prims[a]);
            w.Prims.Remove(a);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            var recreated = w.Creates.Single();
            ulong back = w.Add(0);
            var data = recreated.data;
            data.Id = back;
            w.Prims[back] = data;
            Assert.That(h.NotifyCreated(recreated.token, back), Is.True);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Single().anchor, Is.EqualTo(back));

            Assert.That(h.CanUndo, Is.False);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Busy));
            Assert.That(w.Creates.Count, Is.EqualTo(1), "no create is sent");
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(1), "no second delete");

            Assert.That(h.NotifyDeleteAnswered(back), Is.False, "the removal has not reached the registry yet");
            Assert.That(h.CanUndo, Is.False);
            w.Remove(h, back);
            Assert.That(h.CanUndo, Is.True, "answered and removed: settled");
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Creates.Count, Is.EqualTo(2));
        }

        [Test]
        public void RefusalRestoresTheStepsAndReplayResumes()
        {
            var (w, h, ids, anchor) = UndoCreated(1);
            Assert.That(h.NotifyDeleteRefused(anchor), Is.True);
            Assert.That(h.CanUndo, Is.True);
            Assert.That(h.CanRedo, Is.False);
            Assert.That(h.NotifyDeleteRefused(anchor), Is.False, "settled once");
            Assert.That(h.NotifyDeleteAnswered(anchor), Is.True, "a late success after the refusal has nothing left to wait for");
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(2));
            Assert.That(w.Creates, Is.Empty);
        }

        [Test]
        public void AnUnrelatedRemovalLeavesTheRequestPending()
        {
            var (w, h, ids, anchor) = UndoCreated(1);
            ulong other = w.Add(0);
            w.Remove(h, other);
            Assert.That(h.NotifyDeleteAnswered(anchor), Is.False, "answered, but its own object is still there");
            Assert.That(h.CanRedo, Is.False);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            w.Remove(h, ids);
            Assert.That(h.CanRedo, Is.True);
        }

        [Test]
        public void ARegistryResetBeforeTheAnswerLeavesTheRequestPending()
        {
            var (w, h, ids, anchor) = UndoCreated(2);
            // A reset removes everything, expected members included, with no server success behind it.
            w.Remove(h, w.Prims.Keys.ToArray());
            Assert.That(h.CanRedo, Is.False);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            Assert.That(h.NotifyDeleteRefused(anchor), Is.True, "the refusal still restores it");
            Assert.That(h.UndoCount, Is.EqualTo(2));
            Assert.That(h.RedoCount, Is.EqualTo(0));
        }

        [Test]
        public void AGroupSettlesOnlyWhenAllItsMembersAreGone()
        {
            var (w, h, ids, anchor) = UndoCreated(3);
            Assert.That(h.NotifyDeleteAnswered(anchor), Is.False);
            w.Remove(h, ids[0], ids[1]);
            Assert.That(h.CanRedo, Is.False);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            w.Remove(h, ids[2]);
            Assert.That(h.CanRedo, Is.True);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Creates.Count, Is.EqualTo(3), "each member once, no duplicates");
        }

        [Test]
        public void AMixedBatchSettlesPerGroupAndStaysUnavailableUntilBothAreDone()
        {
            var w = new HeldWorld();
            var h = new UndoHistory();
            var g1 = new[] { w.Add(71), w.Add(71) };
            var g2 = new[] { w.Add(72), w.Add(72) };
            int batch = h.NextBatch();
            foreach (var id in g1.Concat(g2)) h.RecordCreate(w.Prims[id], batch);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(2));
            Assert.That(h.CanRedo, Is.False, "a unit of the batch is open");

            var first = w.GuardedDeletes[0];
            var second = w.GuardedDeletes[1];
            Assert.That(h.NotifyDeleteRefused(first.anchor), Is.True);
            Assert.That(h.CanRedo, Is.False, "the other unit is still open");
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            Assert.That(h.CanUndo, Is.True, "the refused unit is back and its own request is settled");

            w.Remove(h, second.expected);
            Assert.That(h.NotifyDeleteAnswered(second.anchor), Is.True);
            Assert.That((h.UndoCount, h.RedoCount), Is.EqualTo((2, 2)), "the refused unit is back, the deleted one redoable");
            Assert.That(h.CanUndo && h.CanRedo, Is.True);
        }

        [Test]
        public void AnUnansweredRequestKeepsBlockingUntilItIsResolvedAndASecondResolveDoesNothing()
        {
            var (w, h, ids, anchor) = UndoCreated(1);
            Assert.That(h.NotifyDeleteUnanswered(anchor), Is.True);
            Assert.That(h.CanRedo, Is.False);
            w.Remove(h, ids);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy), "the removal does not decide an unanswered request");
            Assert.That(h.NotifyDeleteAnswered(anchor), Is.False, "an unanswered request is not settled by a late reply");
            Assert.That(h.ResolveUnanswered(anchor, deleted: true, out _), Is.True);
            Assert.That(h.ResolveUnanswered(anchor, deleted: true, out _), Is.False);
            Assert.That(h.CanRedo, Is.True);
        }
    }
}
