using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Building.Tests
{
    public class UndoHistoryTests
    {
        /// <summary>A pretend server: requests apply at once, creates wait for <see cref="CompleteCreates"/>.</summary>
        sealed class FakeWorld : IUndoTarget
        {
            public readonly Dictionary<ulong, PrimData> Prims = new Dictionary<ulong, PrimData>();
            public readonly List<(PrimData data, int token)> PendingCreates = new List<(PrimData, int)>();
            public ulong NextId = 100;
            public int NextToken = 1;
            public int Updates, Deletes;

            public bool IsInState(ulong id, in PrimData expected) => Prims.TryGetValue(id, out var cur) && BuildMath.SameState(cur, expected);

            public void RequestUpdate(ulong id, PrimData data)
            {
                Updates++;
                Prims[id] = data;
            }

            /// <summary>Someone else's ordinary delete (not a history request): removes the one prim.</summary>
            public void RequestDelete(ulong id)
            {
                Deletes++;
                Prims.Remove(id);
            }

            public readonly List<(ulong anchor, ulong[] expected)> GuardedDeletes = new List<(ulong, ulong[])>();
            public readonly HashSet<ulong> Restoring = new HashSet<ulong>();
            /// <summary>When set the server refuses guarded deletes (membership changed after preflight).</summary>
            public bool ServerRefuses;
            /// <summary>When set, the server's success is delivered at once: the removals, then the reply.</summary>
            public UndoHistory History;

            public DeleteCheck CheckGuardedDelete(IReadOnlyList<ulong> expected)
            {
                if (!Prims.TryGetValue(expected[0], out var anchor)) return DeleteCheck.Changed;
                var actual = Prims.Values.Where(p => p.Id == anchor.Id || (anchor.LinkGroup != 0 && p.LinkGroup == anchor.LinkGroup)).Select(p => p.Id);
                if (actual.OrderBy(x => x).SequenceEqual(expected.OrderBy(x => x))) return DeleteCheck.Ok;
                return expected.Any(Restoring.Contains) ? DeleteCheck.Restoring : DeleteCheck.Changed;
            }

            public void RequestGuardedDelete(ulong anchor, IReadOnlyList<ulong> expected)
            {
                GuardedDeletes.Add((anchor, expected.ToArray()));
                if (ServerRefuses) return;
                Deletes++;
                foreach (var id in expected)
                {
                    Prims.Remove(id);
                    History?.NotifyDeleted(id);
                }
                History?.NotifyDeleteAnswered(anchor);
            }

            public int ReserveToken() => NextToken++;

            public void RequestCreate(PrimData data, int token) => PendingCreates.Add((data, token));

            public ulong NextGroup = 900;

            public bool IsLinked(IReadOnlyList<ulong> members, bool linked)
            {
                ulong group = 0;
                foreach (var id in members)
                {
                    if (!Prims.TryGetValue(id, out var d)) return false;
                    if (!linked)
                    {
                        if (d.LinkGroup != 0) return false;
                        continue;
                    }
                    if (d.LinkGroup == 0 || (group != 0 && d.LinkGroup != group)) return false;
                    group = d.LinkGroup;
                }
                return true;
            }

            public void RequestLink(IReadOnlyList<ulong> members)
            {
                ulong group = NextGroup++;
                foreach (var id in members) SetGroup(id, group);
            }

            public void RequestUnlink(ulong member)
            {
                ulong group = Prims[member].LinkGroup;
                foreach (var id in Prims.Keys.ToList())
                    if (group != 0 && Prims[id].LinkGroup == group) SetGroup(id, 0);
            }

            public void SetGroup(ulong id, ulong group)
            {
                var d = Prims[id];
                d.LinkGroup = group;
                Prims[id] = d;
            }

            public ulong Add(PrimData d)
            {
                d.Id = NextId++;
                Prims[d.Id] = d;
                return d.Id;
            }

            /// <summary>Creates everything pending and reports the ids back.</summary>
            public List<ulong> CompleteCreates(UndoHistory h)
            {
                var ids = new List<ulong>();
                foreach (var (data, token) in PendingCreates)
                {
                    ulong id = Add(data);
                    Assert.That(h.NotifyCreated(token, id), Is.True);
                    ids.Add(id);
                }
                PendingCreates.Clear();
                return ids;
            }
        }

        static PrimData Box(Vector3 pos) => new PrimData
        {
            Shape = PrimShape.Box,
            Position = pos,
            Rotation = Quaternion.identity,
            Scale = Vector3.one,
            Color = Color.white,
            Solid = true,
        };

        [Test]
        public void RecreatingAScriptedPrimAsksForItsScriptBack()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            w.History = h;
            var known = new Dictionary<ulong, string>();
            var restores = new List<(ulong, string)>();
            h.ScriptOf = id => known.TryGetValue(id, out var s) ? s : null;
            h.ScriptRestoreRequested += (id, s) => restores.Add((id, s));

            ulong id = w.Add(Box(Vector3.zero));
            known[id] = "say('hi')";
            h.RecordDelete(w.Prims[id]);
            w.Prims.Remove(id);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(restores, Is.Empty, "not before the server has created it");
            ulong id2 = w.CompleteCreates(h)[0];
            Assert.That(restores, Is.EqualTo(new[] { (id2, "say('hi')") }));

            // Redo removes it, undo brings it back with the script remembered by the step.
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            ulong id3 = w.CompleteCreates(h)[0];
            Assert.That(restores.Count, Is.EqualTo(2));
            Assert.That(restores[1], Is.EqualTo((id3, "say('hi')")));

            // A prim whose script is not known comes back without one.
            ulong plain = w.Add(Box(Vector3.one));
            h.RecordDelete(w.Prims[plain]);
            w.Prims.Remove(plain);
            h.Undo(w);
            w.CompleteCreates(h);
            Assert.That(restores.Count, Is.EqualTo(2));
        }

        [Test]
        public void FloatingTextChangeUndoesAndRedoes()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong id = w.Add(Box(Vector3.zero));
            var before = w.Prims[id];
            var after = before; after.Text = "Welcome";
            w.Prims[id] = after; h.RecordModify(id, before, after);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[id].Text, Is.Null.Or.Empty);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[id].Text, Is.EqualTo("Welcome"));

            // Someone else rewrote the sign: undo drops the step rather than overwrite theirs.
            var theirs = w.Prims[id]; theirs.Text = "Closed";
            w.Prims[id] = theirs;
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Dropped));
            Assert.That(w.Prims[id].Text, Is.EqualTo("Closed"));
        }

        [Test]
        public void UndoOfADuplicatedGroupRemovesEveryCopy()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(new Vector3(5, 0, 0)));
            ulong b = w.Add(Box(new Vector3(6, 0, 0)));
            w.SetGroup(a, 77);
            w.SetGroup(b, 77);
            int batch = h.NextBatch();
            h.RecordCreate(w.Prims[a], batch);
            h.RecordCreate(w.Prims[b], batch);

            // The server deletes the whole group on the first delete and tells the client later, so the second copy
            // still reads as present here: the undo must not ask for it again, or the server would refuse it.
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Deletes, Is.EqualTo(1), "one delete for the group");
            Assert.That(h.UndoCount, Is.EqualTo(0), "one undo took every copy");
            Assert.That(h.RedoCount, Is.EqualTo(2), "both copies can be redone");
        }

        // ------------------------------------------------------------------ guarded deletion (A1)

        [Test]
        public void UndoOfACreateRefusesWhenAnotherBuilderLinkedTheObjectAndKeepsTheStep()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(Vector3.zero));
            ulong other = w.Add(Box(Vector3.one));
            h.RecordCreate(w.Prims[a]);
            w.SetGroup(a, 50);
            w.SetGroup(other, 50);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Refused));
            Assert.That(w.GuardedDeletes, Is.Empty);
            Assert.That(w.Prims.ContainsKey(a) && w.Prims.ContainsKey(other), Is.True);
            Assert.That(h.LastRefusal, Does.Contain("link group changed"));
            Assert.That(h.UndoCount, Is.EqualTo(1), "the step stays");
            Assert.That(h.RedoCount, Is.EqualTo(0), "no redo entry claims the deletion");

            // Back to loose: the same step undoes, for the object alone.
            w.SetGroup(a, 0);
            w.SetGroup(other, 0);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(h.LastRefusal, Is.Null);
            Assert.That(w.GuardedDeletes.Single().expected, Is.EqualTo(new[] { a }));
        }

        [Test]
        public void UndoOfADuplicatedGroupRefusesWhenAMemberWasAddedOrTheGroupWasDissolved()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(Vector3.zero));
            ulong b = w.Add(Box(Vector3.one));
            ulong extra = w.Add(Box(Vector3.up));
            w.SetGroup(a, 77);
            w.SetGroup(b, 77);
            int batch = h.NextBatch();
            h.RecordCreate(w.Prims[a], batch);
            h.RecordCreate(w.Prims[b], batch);

            w.SetGroup(extra, 77);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Refused), "a member was added");
            w.SetGroup(extra, 0);
            w.SetGroup(b, 0);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Refused), "the group is now one object less");
            Assert.That(w.GuardedDeletes, Is.Empty);
            Assert.That(h.UndoCount, Is.EqualTo(2));
            Assert.That(h.RedoCount, Is.EqualTo(0));
        }

        /// <summary>The ids of these steps, bottom of the stack first.</summary>
        static string Ids(IEnumerable<UndoStep> steps) => string.Join(",", steps.Select(s => s.Id));

        /// <summary>
        /// Fails without the rollback in <see cref="UndoHistory.NotifyDeleteRefused"/> (K6, task L4): removing it, putting
        /// the steps back without taking them off the redo stack, putting them back below the earlier step, or in
        /// reverse order each fail an assertion here. An unrelated earlier step sits below the refused unit so that
        /// "where it was" means its place in the stack, not just the counts.
        /// </summary>
        [Test]
        public void AServerRefusalReturnsTheUnitToWhereItWasAndLeavesNoRedoEntry()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong c = w.Add(Box(Vector3.left));
            h.RecordCreate(w.Prims[c], h.NextBatch());
            ulong a = w.Add(Box(Vector3.zero));
            ulong b = w.Add(Box(Vector3.one));
            w.SetGroup(a, 77);
            w.SetGroup(b, 77);
            int batch = h.NextBatch();
            h.RecordCreate(w.Prims[a], batch);
            h.RecordCreate(w.Prims[b], batch);
            var before = h.UndoSteps.ToList();
            Assert.That(Ids(before), Is.EqualTo($"{c},{a},{b}"));

            w.ServerRefuses = true; // membership changed after the client's preflight
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(h.UndoCount, Is.EqualTo(1));
            Assert.That(h.RedoCount, Is.EqualTo(2), "optimistic until the answer");
            Assert.That(h.NotifyDeleteRefused(w.GuardedDeletes.Single().anchor), Is.True);
            Assert.That(Ids(h.UndoSteps), Is.EqualTo($"{c},{a},{b}"),
                "the unit is back on top of the earlier step, in its order");
            Assert.That(h.UndoSteps, Is.EqualTo(before), "the same steps, not copies");
            Assert.That(Ids(h.RedoSteps), Is.Empty, "no redo entry claims the deletion");
            Assert.That(h.NotifyDeleteRefused(a), Is.False, "answered once");

            // The retry takes the same unit again, is still guarded and, once the server agrees, sticks.
            w.ServerRefuses = false;
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Last().expected.OrderBy(x => x), Is.EqualTo(new[] { a, b }.OrderBy(x => x)));
            ulong anchor2 = w.GuardedDeletes.Last().anchor;
            h.NotifyDeleted(a);
            h.NotifyDeleted(b);
            Assert.That(h.NotifyDeleteAnswered(anchor2), Is.True, "answered and every removal seen");
            Assert.That(h.NotifyDeleteRefused(anchor2), Is.False, "a late error after the objects went changes nothing");
            Assert.That(Ids(h.UndoSteps), Is.EqualTo($"{c}"));
            Assert.That(h.RedoCount, Is.EqualTo(2));
        }

        [Test]
        public void ASelectionOfTwoGroupsIsTrackedPerUnit()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            var g1 = new[] { w.Add(Box(Vector3.zero)), w.Add(Box(Vector3.one)) };
            var g2 = new[] { w.Add(Box(Vector3.up)), w.Add(Box(Vector3.down)) };
            foreach (var id in g1) w.SetGroup(id, 71);
            foreach (var id in g2) w.SetGroup(id, 72);
            int batch = h.NextBatch();
            foreach (var id in g1.Concat(g2)) h.RecordCreate(w.Prims[id], batch);
            ulong stranger = w.Add(Box(Vector3.left));
            w.SetGroup(stranger, 71); // someone linked into the first group

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied), "the second group went ahead");
            Assert.That(w.GuardedDeletes.Single().expected.OrderBy(x => x), Is.EqualTo(g2.OrderBy(x => x)));
            Assert.That(h.LastRefusal, Is.Not.Null.And.Contains("changed"), "and the refusal of the first is reported");
            Assert.That(h.UndoCount, Is.EqualTo(2), "the refused group's steps are still undoable");
            Assert.That(h.RedoCount, Is.EqualTo(2), "only the deleted group can be redone");
            Assert.That(w.Prims.Keys, Is.SupersetOf(g1));

            // The first group is back to its recorded members: the remaining steps undo it.
            w.SetGroup(stranger, 0);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Count, Is.EqualTo(2));
            Assert.That(h.UndoCount, Is.EqualTo(0));
        }

        [Test]
        public void RedoOfADeleteWaitsForTheRelinkAndRefusesAfterRegrouping()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(Vector3.zero));
            ulong b = w.Add(Box(Vector3.one));
            w.SetGroup(a, 77);
            w.SetGroup(b, 77);
            var restored = new List<List<ulong>>();
            h.GroupRestored += ids => restored.Add(new List<ulong>(ids));
            int batch = h.NextBatch();
            h.RecordDelete(w.Prims[a], batch);
            h.RecordDelete(w.Prims[b], batch);
            w.Prims.Remove(a);
            w.Prims.Remove(b);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            var ids = w.CompleteCreates(h);
            Assert.That(restored.Single(), Is.EquivalentTo(ids));
            foreach (var id in ids)
            {
                w.SetGroup(id, 0); // the server creates them loose
                w.Restoring.Add(id); // the relink has been asked for, not confirmed
            }

            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Refused));
            Assert.That(h.LastRefusal, Does.Contain("still being linked"));
            Assert.That(w.GuardedDeletes, Is.Empty);

            // The relink lands, then another builder links a stranger into the restored group.
            w.RequestLink(ids);
            w.Restoring.Clear();
            ulong stranger = w.Add(Box(Vector3.up));
            w.SetGroup(stranger, w.Prims[ids[0]].LinkGroup);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Refused));
            Assert.That(h.LastRefusal, Does.Contain("link group changed"));
            Assert.That(h.RedoCount, Is.EqualTo(2));
            Assert.That(h.UndoCount, Is.EqualTo(0), "no undo entry claims the deletion");
            Assert.That(w.Prims.Count, Is.EqualTo(3));

            w.SetGroup(stranger, 0);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes.Single().expected, Is.EquivalentTo(ids), "exactly the restored members, under their new ids");
        }

        [Test]
        public void UnchangedGroupAndSoloUndoRedoSendTheRemappedRecordedSets()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            w.History = h;
            ulong solo = w.Add(Box(Vector3.zero));
            ulong a = w.Add(Box(Vector3.one));
            ulong b = w.Add(Box(Vector3.up));
            w.SetGroup(a, 77);
            w.SetGroup(b, 77);
            h.RecordCreate(w.Prims[solo]);
            int batch = h.NextBatch();
            h.RecordCreate(w.Prims[a], batch);
            h.RecordCreate(w.Prims[b], batch);

            // Group: undo, redo (recreated under new ids, relinked), undo again.
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes[0].expected, Is.EquivalentTo(new[] { a, b }));
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            var ids = w.CompleteCreates(h);
            foreach (var id in ids) w.SetGroup(id, 0); // created loose
            w.RequestLink(ids); // what the glue does on GroupRestored, confirmed
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes[1].expected, Is.EquivalentTo(ids));

            // Solo.
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes[2].expected, Is.EqualTo(new[] { solo }));
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            ulong again = w.CompleteCreates(h).Single();
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.GuardedDeletes[3].expected, Is.EqualTo(new[] { again }));
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Deletes, Is.EqualTo(4));
        }

        [Test]
        public void UndoOfADeletedGroupLinksTheMembersAgainOnceAllAreBack()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(new Vector3(5, 0, 0)));
            ulong b = w.Add(Box(new Vector3(6, 0, 0)));
            w.SetGroup(a, 77);
            w.SetGroup(b, 77);
            var restored = new List<List<ulong>>();
            h.GroupRestored += ids => restored.Add(new List<ulong>(ids));
            int batch = h.NextBatch();
            h.RecordDelete(w.Prims[a], batch);
            h.RecordDelete(w.Prims[b], batch);
            w.RequestDelete(a);
            w.RequestDelete(b);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.PendingCreates.Count, Is.EqualTo(2));
            var ids = w.CompleteCreates(h);
            Assert.That(restored.Count, Is.EqualTo(1), "linked once, after the last member came back");
            Assert.That(restored[0], Is.EquivalentTo(ids));
        }

        [Test]
        public void AMemberThatFailsToComeBackStillLinksTheRest()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(new Vector3(5, 0, 0)));
            ulong b = w.Add(Box(new Vector3(6, 0, 0)));
            ulong c = w.Add(Box(new Vector3(7, 0, 0)));
            foreach (var id in new[] { a, b, c }) w.SetGroup(id, 77);
            var restored = new List<List<ulong>>();
            h.GroupRestored += ids => restored.Add(new List<ulong>(ids));
            int batch = h.NextBatch();
            foreach (var id in new[] { a, b, c }) h.RecordDelete(w.Prims[id], batch);
            foreach (var id in new[] { a, b, c }) w.RequestDelete(id);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            var (_, failedToken) = w.PendingCreates[2];
            w.PendingCreates.RemoveAt(2);
            Assert.That(h.NotifyCreateFailed(failedToken), Is.True);
            var ids = w.CompleteCreates(h);
            Assert.That(restored.Count, Is.EqualTo(1));
            Assert.That(restored[0], Is.EquivalentTo(ids), "the two that came back are linked");
        }

        [Test]
        public void CreateUndoDeletesRedoRecreatesWithNewId()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            w.History = h;
            ulong id = w.Add(Box(Vector3.zero));
            h.RecordCreate(w.Prims[id]);
            Assert.That(h.CanUndo, Is.True);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims.ContainsKey(id), Is.False);
            Assert.That(h.CanUndo, Is.False);
            Assert.That(h.CanRedo, Is.True);

            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.PendingCreates.Count, Is.EqualTo(1));
            Assert.That(w.PendingCreates[0].data.Id, Is.EqualTo(0UL), "creates go out with id 0");
            // Not created yet: undoing it again has to wait.
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Busy));
            ulong newId = w.CompleteCreates(h)[0];
            Assert.That(newId, Is.Not.EqualTo(id));
            Assert.That(h.UndoSteps[0].Id, Is.EqualTo(newId));

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims.ContainsKey(newId), Is.False);
        }

        [Test]
        public void DeleteUndoRecreatesAndRemapsEveryStep()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            w.History = h;
            ulong id = w.Add(Box(Vector3.zero));
            h.RecordCreate(w.Prims[id]);

            // Move it twice, then delete it.
            var a = w.Prims[id];
            var b = a; b.Position = new Vector3(1, 0, 0);
            w.Prims[id] = b; h.RecordModify(id, a, b);
            var c = b; c.Position = new Vector3(2, 0, 0);
            w.Prims[id] = c; h.RecordModify(id, b, c);
            h.RecordDelete(c);
            w.Prims.Remove(id);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied)); // recreate
            ulong id2 = w.CompleteCreates(h)[0];
            Assert.That(w.Prims[id2].Position, Is.EqualTo(new Vector3(2, 0, 0)));
            foreach (var s in h.UndoSteps) Assert.That(s.Id, Is.EqualTo(id2), s.Kind.ToString());
            foreach (var s in h.RedoSteps) Assert.That(s.Id, Is.EqualTo(id2), s.Kind.ToString());

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied)); // back to x = 1
            Assert.That(w.Prims[id2].Position, Is.EqualTo(new Vector3(1, 0, 0)));
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied)); // back to x = 0
            Assert.That(w.Prims[id2].Position, Is.EqualTo(Vector3.zero));
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied)); // un-create
            Assert.That(w.Prims.ContainsKey(id2), Is.False);
            Assert.That(h.CanUndo, Is.False);

            // Redo the whole lot: create (new id again), two moves, delete.
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            ulong id3 = w.CompleteCreates(h)[0];
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[id3].Position, Is.EqualTo(new Vector3(2, 0, 0)));
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims.ContainsKey(id3), Is.False);
            Assert.That(h.CanRedo, Is.False);
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Nothing));
        }

        [Test]
        public void StepDroppedWhenSomeoneElseChangedThePrim()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong id = w.Add(Box(Vector3.zero));
            var before = w.Prims[id];
            var after = before; after.Color = Color.red;
            w.Prims[id] = after;
            h.RecordModify(id, before, after);

            var other = after; other.Position = new Vector3(5, 0, 0); // someone else moved it
            w.Prims[id] = other;
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Dropped));
            Assert.That(w.Prims[id].Position, Is.EqualTo(new Vector3(5, 0, 0)), "their change is kept");
            Assert.That(h.CanUndo, Is.False);
            Assert.That(h.CanRedo, Is.False);
            Assert.That(w.Updates, Is.EqualTo(0));
        }

        [Test]
        public void StepDroppedWhenThePrimWasDeleted()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong keep = w.Add(Box(Vector3.one));
            var k0 = w.Prims[keep];
            var k1 = k0; k1.Scale = new Vector3(2, 2, 2);
            w.Prims[keep] = k1;
            h.RecordModify(keep, k0, k1);

            ulong id = w.Add(Box(Vector3.zero));
            h.RecordCreate(w.Prims[id]);
            w.Prims.Remove(id); // deleted by someone else

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Dropped));
            Assert.That(w.Deletes, Is.EqualTo(0));
            // The older step still works.
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[keep].Scale, Is.EqualTo(Vector3.one));
        }

        [Test]
        public void NewActionClearsRedo()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong id = w.Add(Box(Vector3.zero));
            var a = w.Prims[id];
            var b = a; b.Name = "door";
            w.Prims[id] = b;
            h.RecordModify(id, a, b);
            h.Undo(w);
            Assert.That(h.CanRedo, Is.True);
            var c = a; c.Locked = true;
            w.Prims[id] = c;
            h.RecordModify(id, a, c);
            Assert.That(h.CanRedo, Is.False);
        }

        [Test]
        public void BoundedCapacityDropsOldest()
        {
            var w = new FakeWorld();
            var h = new UndoHistory(5);
            ulong id = w.Add(Box(Vector3.zero));
            for (int i = 0; i < 12; i++)
            {
                var a = w.Prims[id];
                var b = a; b.Position = new Vector3(i + 1, 0, 0);
                w.Prims[id] = b;
                h.RecordModify(id, a, b);
            }
            Assert.That(h.UndoCount, Is.EqualTo(5));
            for (int i = 0; i < 5; i++) Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[id].Position.x, Is.EqualTo(7f));
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Nothing));
        }

        [Test]
        public void FailedRecreateRemovesTheStep()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong id = w.Add(Box(Vector3.zero));
            h.RecordDelete(w.Prims[id]);
            w.Prims.Remove(id);
            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            int token = w.PendingCreates[0].token;
            Assert.That(h.OwnsToken(token), Is.True);
            Assert.That(h.NotifyCreateFailed(token), Is.True);
            Assert.That(h.CanUndo || h.CanRedo, Is.False);
            Assert.That(h.NotifyCreated(token, 999), Is.False, "late reply ignored");
        }

        [Test]
        public void DropLatestForgetsTheRefusedStep()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            ulong a = w.Add(Box(Vector3.zero));
            ulong b = w.Add(Box(Vector3.one));
            h.RecordDelete(w.Prims[a]);
            h.RecordDelete(w.Prims[b]);
            Assert.That(h.DropLatest(a), Is.True);
            Assert.That(h.UndoCount, Is.EqualTo(1));
            Assert.That(h.UndoSteps[0].Id, Is.EqualTo(b));
        }

        [Test]
        public void ChangedEventFires()
        {
            var w = new FakeWorld();
            var h = new UndoHistory();
            int n = 0;
            h.Changed += () => n++;
            ulong id = w.Add(Box(Vector3.zero));
            h.RecordCreate(w.Prims[id]);
            h.Undo(w);
            Assert.That(n, Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public void BatchedStepsUndoAndRedoTogether()
        {
            var h = new UndoHistory();
            var w = new FakeWorld();
            var a = w.Add(Box(Vector3.zero));
            var b = w.Add(Box(new Vector3(3, 0, 0)));
            var movedA = Box(new Vector3(1, 0, 0));
            var movedB = Box(new Vector3(4, 0, 0));
            int batch = h.NextBatch();
            h.RecordModify(a, w.Prims[a], movedA, batch);
            h.RecordModify(b, w.Prims[b], movedB, batch);
            w.Prims[a] = movedA;
            w.Prims[b] = movedB;
            Assert.That(h.UndoCount, Is.EqualTo(2));

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[a].Position, Is.EqualTo(Vector3.zero));
            Assert.That(w.Prims[b].Position, Is.EqualTo(new Vector3(3, 0, 0)));
            Assert.That(h.UndoCount, Is.EqualTo(0), "one undo took the whole batch");

            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[a].Position, Is.EqualTo(new Vector3(1, 0, 0)));
            Assert.That(w.Prims[b].Position, Is.EqualTo(new Vector3(4, 0, 0)));
            Assert.That(h.RedoCount, Is.EqualTo(0));
        }

        [Test]
        public void UndoOfABatchedDeleteRecreatesEveryMember()
        {
            var h = new UndoHistory();
            var w = new FakeWorld();
            var a = w.Add(Box(Vector3.zero));
            var b = w.Add(Box(new Vector3(3, 0, 0)));
            int batch = h.NextBatch();
            h.RecordDelete(w.Prims[a], batch);
            h.RecordDelete(w.Prims[b], batch);
            w.Prims.Clear();

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.PendingCreates.Count, Is.EqualTo(2));
            var ids = w.CompleteCreates(h);
            Assert.That(ids.Count, Is.EqualTo(2));
            Assert.That(w.Prims.Values.Select(p => p.Position.x), Is.EquivalentTo(new[] { 0f, 3f }));
            Assert.That(h.RedoCount, Is.EqualTo(2));
        }

        [Test]
        public void ABatchWithAnUnansweredCreateIsBusyAsAWhole()
        {
            var h = new UndoHistory();
            var w = new FakeWorld();
            var a = w.Add(Box(Vector3.zero));
            var b = w.Add(Box(new Vector3(3, 0, 0)));
            int batch = h.NextBatch();
            h.RecordDelete(w.Prims[a], batch);
            h.RecordDelete(w.Prims[b], batch);
            w.Prims.Clear();
            h.Undo(w); // recreates both, not answered yet
            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Busy));
            Assert.That(w.Deletes, Is.EqualTo(0));
        }

        [Test]
        public void UndoOfALinkUnlinksAndRedoLinksAgain()
        {
            var h = new UndoHistory();
            var w = new FakeWorld();
            var a = w.Add(Box(Vector3.zero));
            var b = w.Add(Box(new Vector3(3, 0, 0)));
            w.RequestLink(new[] { a, b });
            h.RecordLink(new[] { a, b }, true);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[a].LinkGroup, Is.EqualTo(0ul));
            Assert.That(w.Prims[b].LinkGroup, Is.EqualTo(0ul));

            Assert.That(h.Redo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[a].LinkGroup, Is.Not.EqualTo(0ul));
            Assert.That(w.Prims[a].LinkGroup, Is.EqualTo(w.Prims[b].LinkGroup));
        }

        [Test]
        public void UndoOfAnUnlinkLinksTheMembersAgain()
        {
            var h = new UndoHistory();
            var w = new FakeWorld();
            var a = w.Add(Box(Vector3.zero));
            var b = w.Add(Box(new Vector3(3, 0, 0)));
            w.RequestLink(new[] { a, b });
            h.RecordLink(new[] { a, b }, false);
            w.RequestUnlink(a);

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Applied));
            Assert.That(w.Prims[a].LinkGroup, Is.Not.EqualTo(0ul));
            Assert.That(w.Prims[a].LinkGroup, Is.EqualTo(w.Prims[b].LinkGroup));
        }

        [Test]
        public void UndoOfALinkIsDroppedWhenTheGroupChangedSince()
        {
            var h = new UndoHistory();
            var w = new FakeWorld();
            var a = w.Add(Box(Vector3.zero));
            var b = w.Add(Box(new Vector3(3, 0, 0)));
            w.RequestLink(new[] { a, b });
            h.RecordLink(new[] { a, b }, true);
            w.SetGroup(b, 0); // someone else took one of them out of the group

            Assert.That(h.Undo(w), Is.EqualTo(UndoResult.Dropped));
            Assert.That(h.UndoCount, Is.EqualTo(0));
        }

        [Test]
        public void ALinkOfFewerThanTwoPrimsRecordsNothing()
        {
            var h = new UndoHistory();
            h.RecordLink(new ulong[] { 5 }, true);
            Assert.That(h.UndoCount, Is.EqualTo(0));
        }
        [Test]
        public void RestrictedCreatesAndDeletionsAreNeverRecreatedByHistory()
        {
            for (int bits = 0; bits < 7; bits++)
            {
                var data = new PrimData { Id = 1, Origin = new PrimOrigin
                { CreatorId = "maker", Copy = (bits & 1) != 0, Transfer = (bits & 2) != 0, Modify = (bits & 4) != 0 } };
                var history = new UndoHistory();
                Assert.IsFalse(history.RecordDelete(data));
                Assert.IsFalse(history.RecordCreate(data));
                Assert.IsFalse(history.CanUndo);
                Assert.IsFalse(history.CanRedo);
            }
        }

        [Test]
        public void AChangedRestorationPermissionDropsRecreationWithoutSendingCreate()
        {
            var data = new PrimData { Id = 1 };
            var world = new FakeWorld();
            var history = new UndoHistory();
            Assert.IsTrue(history.RecordDelete(data));
            history.CanRestoreOrigin = _ => false;
            Assert.AreEqual(UndoResult.Dropped, history.Undo(world));
            Assert.IsEmpty(world.PendingCreates);
            Assert.IsFalse(history.CanRedo);
        }

    }
}
