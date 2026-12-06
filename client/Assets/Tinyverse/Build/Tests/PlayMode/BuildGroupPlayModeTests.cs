using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Building.Tests
{
    /// <summary>
    /// Linked groups in the build tools (SPEC 19.2): selecting, moving, deleting, duplicating, linking. A small
    /// fake server answers the way the real one does: a delete takes the whole group, link and unlink are echoed.
    /// </summary>
    public class BuildGroupPlayModeTests
    {
        GameObject root, ground, camGo;
        Camera cam;
        ObjectRegistry reg;
        BuildController c;
        ScriptedBuildInput input;

        readonly Dictionary<ulong, ulong> groups = new Dictionary<ulong, ulong>();
        readonly List<ulong> deletes = new List<ulong>();
        readonly List<(ulong anchor, ulong[] expected)> guardedDeletes = new List<(ulong, ulong[])>();
        readonly List<(ulong id, PrimData data)> updates = new List<(ulong, PrimData)>();
        readonly List<IReadOnlyList<ulong>> links = new List<IReadOnlyList<ulong>>();
        readonly List<ulong> unlinks = new List<ulong>();
        readonly List<(ulong id, Vector3 offset)> duplicates = new List<(ulong, Vector3)>();
        readonly List<string> refusals = new List<string>();
        ulong nextId = 1000;
        bool serverDeletes = true;

        [SetUp]
        public void SetUp()
        {
            groups.Clear();
            deletes.Clear();
            guardedDeletes.Clear();
            updates.Clear();
            links.Clear();
            unlinks.Clear();
            duplicates.Clear();
            refusals.Clear();
            nextId = 1000;
            serverDeletes = true;
            root = new GameObject("BuildGroupTestWorld");
            reg = new ObjectRegistry(root.transform);
            ground = new GameObject("Ground");
            ground.AddComponent<BoxCollider>().size = new Vector3(200, 1, 200);
            ground.transform.position = new Vector3(0, -0.5f, 0);
            camGo = new GameObject("BuildGroupTestCamera");
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            camGo.transform.position = new Vector3(0, 8, -9);
            camGo.transform.LookAt(new Vector3(0, 0.5f, 0));

            input = new ScriptedBuildInput { HasPointer = true };
            c = BuildController.Create(reg, cam, input);
            c.IsPlacementSurface = col => col.gameObject == ground;
            c.SetLimits(new Vector3(-50, -1, -50), new Vector3(50, 40, 50), 0.01f, 64f);
            c.LinkGroupOf = d => groups.TryGetValue(d.Id, out var g) ? g : 0;
            c.Enabled = true;

            c.UpdateRequested += (id, d) =>
            {
                updates.Add((id, d));
                reg.Upsert(d, smooth: true);
            };
            c.DeleteRequested += id =>
            {
                deletes.Add(id);
                if (!serverDeletes) return;
                // The server deletes the whole group of whichever member it is given.
                ulong g = groups.TryGetValue(id, out var gg) ? gg : 0;
                var gone = g == 0 ? new List<ulong> { id } : reg.All.Where(d => groups.TryGetValue(d.Id, out var x) && x == g).Select(d => d.Id).ToList();
                foreach (var m in gone) reg.Remove(m);
            };
            c.GuardedDeleteRequested += (id, expected) =>
            {
                guardedDeletes.Add((id, expected.ToArray()));
                if (serverDeletes) foreach (var m in expected) reg.Remove(m);
            };
            c.CreateRequested += (d, token) =>
            {
                d.Id = nextId++;
                d.OwnerId = "me";
                reg.Upsert(d);
                c.NotifyCreated(token, d.Id);
            };
            c.LinkRequested += ids =>
            {
                links.Add(ids);
                ulong g = 500 + (ulong)links.Count;
                foreach (var id in ids) groups[id] = g;
                foreach (var id in ids) { reg.TryGet(id, out var d); reg.Upsert(d); }
            };
            c.UnlinkRequested += id =>
            {
                unlinks.Add(id);
                ulong g = groups[id];
                foreach (var m in groups.Where(kv => kv.Value == g).Select(kv => kv.Key).ToList()) groups.Remove(m);
                foreach (var d in reg.All.ToList()) reg.Upsert(d);
            };
            c.DuplicateRequested += (id, offset, batch) => duplicates.Add((id, offset));
            c.Refused += m => refusals.Add(m);
            Physics.SyncTransforms();
        }

        [TearDown]
        public void TearDown()
        {
            Object.Destroy(c.gameObject);
            reg.Clear();
            Object.Destroy(root);
            Object.Destroy(ground);
            Object.Destroy(camGo);
        }

        static PrimData Box(ulong id, Vector3 pos) => new PrimData
        {
            Id = id,
            OwnerId = "me",
            Shape = PrimShape.Box,
            Material = PrimMaterial.Matte,
            Position = pos,
            Rotation = Quaternion.identity,
            Scale = Vector3.one,
            Color = Color.white,
            Solid = true,
        };

        // Boxes 1 and 2 are one group; 3 is loose.
        void MakeScene()
        {
            reg.Upsert(Box(1, new Vector3(-4, 0.5f, 0)));
            reg.Upsert(Box(2, new Vector3(0, 0.5f, 0)));
            reg.Upsert(Box(3, new Vector3(4, 0.5f, 0)));
            groups[1] = 7;
            groups[2] = 7;
            Physics.SyncTransforms();
        }

        Vector2 Screen(Vector3 world) => cam.WorldToScreenPoint(world);

        float GizmoSize(Vector3 p) => BuildMath.ScreenConstantSize(false, cam.fieldOfView, cam.orthographicSize,
            cam.transform.position, cam.transform.forward, p, BuildController.GizmoScreenFraction);

        IEnumerator Click(Vector3 world)
        {
            input.Pointer = Screen(world);
            yield return null;
            input.Press();
            yield return null;
            input.Release();
            yield return null;
        }

        IEnumerator Drag(System.Func<float, Vector3> path, float seconds)
        {
            input.Pointer = Screen(path(0));
            yield return null;
            input.Press();
            yield return null;
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < seconds)
            {
                input.Pointer = Screen(path(Mathf.Clamp01((Time.unscaledTime - start) / seconds)));
                yield return null;
            }
            input.Pointer = Screen(path(1));
            yield return null;
            input.Release();
            yield return null;
        }

        // ------------------------------------------------------------------ selection

        [UnityTest]
        public IEnumerator ClickingAMemberSelectsAndHighlightsTheWholeGroup()
        {
            MakeScene();
            c.Tool = BuildTool.Select;
            yield return Click(new Vector3(-4, 0.5f, 0));
            Assert.That(c.SelectedId, Is.EqualTo(1UL));
            Assert.That(c.SelectedIds, Is.EquivalentTo(new ulong[] { 1, 2 }));
            Assert.That(c.SelectionIsGroup, Is.True);
            Assert.That(reg.IsHighlighted(1), Is.True);
            Assert.That(reg.IsHighlighted(2), Is.True);
            Assert.That(reg.IsHighlighted(3), Is.False);

            yield return Click(new Vector3(4, 0.5f, 0));
            Assert.That(c.SelectedIds, Is.EqualTo(new ulong[] { 3 }));
            Assert.That(reg.IsHighlighted(1), Is.False);
            Assert.That(reg.IsHighlighted(2), Is.False);
            Assert.That(reg.IsHighlighted(3), Is.True);
            Assert.That(c.SelectionIsGroup, Is.False);
        }

        [UnityTest]
        public IEnumerator ShiftClickAddsAndRemovesFromThePickedSet()
        {
            MakeScene();
            c.Tool = BuildTool.Select;
            yield return Click(new Vector3(4, 0.5f, 0));
            input.Shift = true;
            yield return Click(new Vector3(0, 0.5f, 0));
            Assert.That(c.PickedIds, Is.EqualTo(new ulong[] { 3, 2 }));
            Assert.That(c.SelectedIds, Is.EquivalentTo(new ulong[] { 1, 2, 3 }), "picking a member brings its group");
            Assert.That(c.SelectedId, Is.EqualTo(2UL), "the last pick is the primary");
            Assert.That(c.CanLinkSelection, Is.True);

            yield return Click(new Vector3(-4, 0.5f, 0)); // another member of the group: shift-click removes it
            Assert.That(c.SelectedIds, Is.EqualTo(new ulong[] { 3 }));
            yield return Click(new Vector3(4, 0.5f, 0)); // the last pick: nothing is left
            Assert.That(c.SelectedId, Is.Null);
            input.Shift = false;
            Assert.That(reg.IsHighlighted(3), Is.False);
        }

        [UnityTest]
        public IEnumerator PlainClickAfterShiftClicksSelectsOnlyThatOne()
        {
            MakeScene();
            c.Tool = BuildTool.Select;
            yield return Click(new Vector3(4, 0.5f, 0));
            input.Shift = true;
            yield return Click(new Vector3(0, 0.5f, 0));
            input.Shift = false;
            yield return Click(new Vector3(4, 0.5f, 0));
            Assert.That(c.PickedIds, Is.EqualTo(new ulong[] { 3 }));
            Assert.That(c.SelectedIds, Is.EqualTo(new ulong[] { 3 }));
        }

        [UnityTest]
        public IEnumerator ServerLinkingTheSelectionSelectsTheWholeGroup()
        {
            MakeScene();
            groups.Clear();
            c.Select(1);
            Assert.That(c.SelectedIds, Is.EqualTo(new ulong[] { 1 }));
            int changes = 0;
            c.SelectionChanged += _ => changes++;
            groups[1] = 9;
            groups[3] = 9;
            reg.TryGet(1, out var d1);
            reg.Upsert(d1);
            Assert.That(c.SelectedIds, Is.EquivalentTo(new ulong[] { 1, 3 }));
            Assert.That(reg.IsHighlighted(3), Is.True);
            Assert.That(changes, Is.GreaterThan(0));

            groups.Clear();
            reg.Upsert(d1);
            Assert.That(c.SelectedIds, Is.EqualTo(new ulong[] { 1 }));
            Assert.That(reg.IsHighlighted(3), Is.False);
            yield return null;
        }

        // ------------------------------------------------------------------ link and unlink

        [UnityTest]
        public IEnumerator LinkSendsThePickedSetAndTheAnswerMakesItAGroup()
        {
            MakeScene();
            groups.Clear();
            c.Select(1);
            c.LinkSelection();
            Assert.That(links, Is.Empty, "one object cannot be linked");
            Assert.That(refusals, Is.Not.Empty);

            c.TogglePick(3);
            Assert.That(c.CanLinkSelection, Is.True);
            c.LinkSelection();
            Assert.That(links.Count, Is.EqualTo(1));
            Assert.That(links[0], Is.EquivalentTo(new ulong[] { 1, 3 }));
            Assert.That(c.SelectionIsGroup, Is.True, "the answers arrived");
            Assert.That(c.CanLinkSelection, Is.False);

            c.UnlinkSelection();
            Assert.That(unlinks.Count, Is.EqualTo(1));
            Assert.That(c.SelectionIsGroup, Is.False);
            Assert.That(c.SelectedIds, Is.EquivalentTo(new ulong[] { 1, 3 }), "the members stay selected");
            yield return null;
        }

        [UnityTest]
        public IEnumerator UndoOfALinkUnlinksAndRedoLinksAgain()
        {
            MakeScene();
            groups.Clear();
            c.Select(1);
            c.TogglePick(3);
            c.LinkSelection();
            Assert.That(links.Count, Is.EqualTo(1));

            c.Undo();
            Assert.That(unlinks.Count, Is.EqualTo(1), "undo dissolves the group it made");
            Assert.That(groups.Count, Is.EqualTo(0));

            c.Redo();
            Assert.That(links.Count, Is.EqualTo(2), "redo links them again");
            Assert.That(links[1], Is.EquivalentTo(new ulong[] { 1, 3 }));
            yield return null;
        }

        // ------------------------------------------------------------------ move

        [UnityTest]
        public IEnumerator DraggingTheGizmoMovesEveryMemberByTheSameOffset()
        {
            MakeScene();
            c.Tool = BuildTool.Move;
            c.SnapEnabled = true;
            c.MoveSnap = 0.5f;
            c.Select(2);
            yield return null;
            var start = new Vector3(0, 0.5f, 0);
            float size = GizmoSize(start);
            input.Pointer = Screen(start + Vector3.right * (0.6f * size));
            yield return null;
            yield return null;
            Assert.That(c.HoveredHandle, Is.EqualTo(BuildHandle.MoveX));
            yield return Drag(t => start + Vector3.right * (0.6f * size + 2f * t), 0.3f);

            reg.TryGet(1, out var a);
            reg.TryGet(2, out var b);
            reg.TryGet(3, out var other);
            Assert.That(b.Position.x, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(a.Position.x, Is.EqualTo(-2f).Within(1e-4f), "the other member moved by the same offset");
            Assert.That(other.Position.x, Is.EqualTo(4f).Within(1e-4f), "an object outside the group stays");
            var last1 = updates.Last(u => u.id == 1).data;
            var last2 = updates.Last(u => u.id == 2).data;
            Assert.That(last1.Position.x, Is.EqualTo(-2f).Within(1e-4f));
            Assert.That(last2.Position.x, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(updates.Any(u => u.id == 3), Is.False);

            // One undo puts the whole group back.
            Assert.That(c.History.UndoCount, Is.EqualTo(2));
            c.Undo();
            reg.TryGet(1, out a);
            reg.TryGet(2, out b);
            Assert.That(a.Position.x, Is.EqualTo(-4f).Within(1e-4f));
            Assert.That(b.Position.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(c.CanUndo, Is.False);
        }

        [UnityTest]
        public IEnumerator RotatingAndScalingAGroupTurnsAndSizesEveryMember()
        {
            MakeScene();
            c.Tool = BuildTool.Rotate;
            c.Select(2);
            yield return null;
            var start = new Vector3(0, 0.5f, 0);
            float size = GizmoSize(start);
            Vector3 Ring(float deg) => start + new Vector3(Mathf.Cos(deg * Mathf.Deg2Rad), 0, Mathf.Sin(deg * Mathf.Deg2Rad)) * size;
            input.Pointer = Screen(Ring(-45));
            yield return null;
            yield return null;
            Assert.That(c.HoveredHandle, Is.EqualTo(BuildHandle.RotateY));
            yield return Drag(t => Ring(-45 + 90 * t), 0.3f);
            Assert.That(refusals, Is.Empty, "a group turns now");
            Assert.That(c.IsDragging, Is.False);
            // The member turns with the selected prim, about its position: both are sent.
            Assert.That(updates.Select(u => u.id), Does.Contain(1UL));
            Assert.That(updates.Select(u => u.id), Does.Contain(2UL));
            Assert.That(updates.Last(u => u.id == 1).data.Rotation, Is.Not.EqualTo(Quaternion.identity));

            // The inspector: a typed size is sent to every member.
            updates.Clear();
            reg.TryGet(2, out var d);
            d.Scale = new Vector3(2, 2, 2);
            c.SetSelectedData(d);
            Assert.That(updates.Select(u => u.id), Is.EquivalentTo(new ulong[] { 2, 1 }));
            Assert.That(updates.Last(u => u.id == 1).data.Scale.x, Is.EqualTo(2f).Within(1e-4f));

            // A typed position moves the group.
            updates.Clear();
            reg.TryGet(2, out d);
            d.Position += new Vector3(1, 0, 0);
            c.SetSelectedData(d);
            Assert.That(updates.Select(u => u.id), Is.EquivalentTo(new ulong[] { 2, 1 }));
        }

        // ------------------------------------------------------------------ delete and duplicate

        [UnityTest]
        public IEnumerator DeletingAGroupSendsOneRequestAndUndoBringsBackEveryMember()
        {
            MakeScene();
            c.Select(1);
            input.Tap(BuildKeys.Delete);
            yield return null;
            Assert.That(deletes, Is.EqualTo(new ulong[] { 1 }), "one request for the whole group");
            Assert.That(reg.Contains(1), Is.False);
            Assert.That(reg.Contains(2), Is.False);
            Assert.That(reg.Contains(3), Is.True);
            Assert.That(c.SelectedId, Is.Null);
            Assert.That(c.History.UndoCount, Is.EqualTo(2));

            input.Ctrl = true;
            input.Tap(BuildKeys.Z);
            yield return null;
            input.Ctrl = false;
            var back = reg.All.Where(d => d.Id >= 1000).Select(d => d.Position.x).OrderBy(x => x).ToList();
            Assert.That(back, Is.EqualTo(new[] { -4f, 0f }));
            Assert.That(c.CanUndo, Is.False);
            Assert.That(c.CanRedo, Is.True);
        }

        [UnityTest]
        public IEnumerator DeletingTwoPicksOfOneGroupAndALooseObjectSendsTwoRequests()
        {
            MakeScene();
            c.Select(1);
            c.TogglePick(3);
            c.DeleteSelection();
            yield return null;
            Assert.That(deletes.OrderBy(x => x), Is.EqualTo(new ulong[] { 1, 3 }));
            Assert.That(reg.All.Count(), Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator RefusedGroupDeleteForgetsEveryMembersUndoStep()
        {
            MakeScene();
            serverDeletes = false; // the request is in flight when the refusal comes
            c.Select(1);
            c.DeleteSelection();
            Assert.That(c.History.UndoCount, Is.EqualTo(2));
            c.NotifyRefused(1, "no");
            Assert.That(c.History.UndoCount, Is.EqualTo(0));
            yield return null;
        }

        [UnityTest]
        public IEnumerator DuplicateOfAGroupIsOneRequestAndCreatesNothingLocally()
        {
            MakeScene();
            c.MoveSnap = 0.5f;
            c.Select(2);
            input.Ctrl = true;
            input.Tap(BuildKeys.D);
            yield return null;
            input.Ctrl = false;
            Assert.That(duplicates.Count, Is.EqualTo(1));
            Assert.That(duplicates[0].offset, Is.EqualTo(new Vector3(0.5f, 0, 0)));
            Assert.That(reg.All.Count(), Is.EqualTo(3), "the copies come from the server");
        }

        [UnityTest]
        public IEnumerator DuplicateOfASingleObjectWaitsForAnAuthoritativeCopy()
        {
            MakeScene();
            c.Select(3);
            c.DuplicateSelection();
            Assert.That(duplicates.Count, Is.EqualTo(1));
            Assert.That(duplicates[0].id, Is.EqualTo(3UL));
            Assert.That(reg.All.Count(), Is.EqualTo(3), "no create-based duplicate fallback");
            yield return null;
        }
        [UnityTest]
        public IEnumerator AMixedOriginGroupNeverLeavesPartialUndoRestoration()
        {
            MakeScene();
            c.CanRestoreOrigin = _ => true;
            reg.TryGet(1, out var first);
            reg.TryGet(2, out var second);
            first.Origin = new PrimOrigin { CreatorId = "me", Copy = true, Transfer = true, Modify = true };
            second.Origin = new PrimOrigin { CreatorId = "me", Copy = true, Transfer = false, Modify = true };
            reg.Upsert(first); reg.Upsert(second);
            c.Select(1);
            int batch = 0;
            c.DuplicateRequested += (_, _, b) => batch = b;
            c.DuplicateSelection();
            first.Id = 100; second.Id = 101;
            reg.Upsert(first); c.NotifyDuplicated(batch, first);
            reg.Upsert(second); c.NotifyDuplicated(batch, second);
            Assert.IsFalse(c.CanUndo, "neither member may be restored with new unrestricted origin");
            c.Select(1);
            c.DeleteSelection();
            Assert.IsFalse(c.CanUndo, "deleting the mixed group also omits the entire action");
            Assert.That(refusals.Last(), Does.Contain("cannot be undone"));
            yield return null;
        }

    }
}
