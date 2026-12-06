using System.Collections;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Building;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using UIBuildTool = Tinyverse.UI.BuildTool;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Two clients on the real server (follow-up A1, task U2): a builder undoes or redoes while the world owner has
    /// linked other objects into the group in the meantime. The undo or redo is refused with a readable message and
    /// deletes nothing, on the server or in either client's view.
    /// </summary>
    public sealed class GuardedUndoLiveTests
    {
        ServerFixture server;
        SessionHarness h;
        Observer owner;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            server = new ServerFixture();
            yield return server.Start();
            h = new SessionHarness();
            owner = new Observer();
            yield return owner.Join(server.Url, "Owner", server.OwnerToken);
            yield return h.Join(server.Url, "Mason");
            h.Session.SetBuildMode(true);
            yield return Wait.Seconds(0.5f);
        }

        [TearDown]
        public void TearDown()
        {
            owner?.Dispose();
            h?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
        }

        BuildController Build => h.Session.Build;

        P.ServerMessage lastReply;

        IEnumerator OwnerRequest(P.ClientMessage message, string what)
        {
            var task = owner.Conn.RequestAsync(message);
            yield return Wait.Task(task, 10f, what);
            lastReply = task.Result;
            Assert.AreNotEqual(P.ServerMessage.BodyOneofCase.Error, lastReply.BodyCase, what + ": " + lastReply);
        }

        /// <summary>Mason places a box where the pointer meets the ground at this point.</summary>
        IEnumerator Place(Vector3 at, int expectedCount)
        {
            h.UI.Build.ChooseTool(UIBuildTool.Place);
            Build.CurrentShape = PrimShape.Box;
            h.BuildInput.HasPointer = true;
            h.BuildInput.Pointer = h.Camera.WorldToScreenPoint(at);
            yield return null;
            yield return null;
            yield return null;
            h.BuildInput.Press();
            yield return null;
            h.BuildInput.Release();
            yield return Wait.For(() => owner.Objects.Count == expectedCount, 5f, "the box on the server");
            h.UI.Build.ChooseTool(UIBuildTool.Select);
            h.BuildInput.HasPointer = false;
            yield return null;
        }

        /// <summary>The owner makes a loose object.</summary>
        IEnumerator OwnerCreates(Vector3 at)
        {
            var spec = new P.ObjectSpec
            {
                Name = "other", Shape = P.Shape.Box, Position = ProtoConvert.ToProto(at), Scale = new P.Vec3 { X = 1, Y = 1, Z = 1 },
                Color = new P.Color { R = 1, G = 1, B = 1, A = 1 }, Material = P.Material.Matte, Solid = false,
            };
            yield return OwnerRequest(new P.ClientMessage { ObjectCreate = new P.ObjectCreate { Spec = spec } }, "owner create");
        }

        bool Toasted(string text) => h.UI.Toasts.Messages.Any(m => m.Contains(text));

        ulong GroupOf(ulong id) => h.Session.Objects.TryGet(id, out var d) ? d.LinkGroup : ulong.MaxValue;

        [UnityTest, Timeout(120000)]
        public IEnumerator UndoOfACreateIsRefusedWhenTheOwnerLinkedItAndWorksOnceUnlinked()
        {
            yield return Place(new Vector3(0, 0, 4), 1);
            ulong mine = owner.Objects.Keys.Single();
            yield return Wait.For(() => Build.CanUndo, 5f, "the create in the history");

            yield return OwnerCreates(new Vector3(5, 1, 5));
            ulong theirs = lastReply.ObjectCreated.Object.Id;
            yield return OwnerRequest(new P.ClientMessage { ObjectLink = new P.ObjectLink { ObjectIds = { mine, theirs } } }, "owner link");
            yield return Wait.For(() => GroupOf(mine) != 0 && GroupOf(mine) == GroupOf(theirs), 5f, "the link in Mason's view");

            Build.Undo();
            yield return Wait.Seconds(1f);
            Assert.AreEqual(2, owner.Objects.Count, "nothing was deleted on the server");
            Assert.IsTrue(h.Session.Objects.Contains(mine) && h.Session.Objects.Contains(theirs), "nor in Mason's view");
            Assert.IsTrue(Toasted("link group changed"), string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(Build.CanUndo);
            Assert.IsFalse(Build.CanRedo, "no redo entry claims the deletion");

            yield return OwnerRequest(new P.ClientMessage { ObjectUnlink = new P.ObjectUnlink { ObjectId = mine } }, "owner unlink");
            yield return Wait.For(() => GroupOf(mine) == 0 && GroupOf(theirs) == 0, 5f, "the unlink in Mason's view");
            Build.Undo();
            yield return Wait.For(() => owner.Objects.Count == 1, 5f, "the undo to delete only Mason's box");
            Assert.IsTrue(owner.Objects.ContainsKey(theirs), "the owner's object is untouched");
            Assert.IsTrue(Build.CanRedo);
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator RedoOfAGroupDeleteIsRefusedWhenTheOwnerLinkedIntoTheRestoredGroup()
        {
            yield return Place(new Vector3(-2, 0, 4), 1);
            yield return Place(new Vector3(2, 0, 4), 2);
            var ids = owner.Objects.Keys.ToList();
            Build.Select(ids[0]);
            Build.TogglePick(ids[1]);
            Build.LinkSelection();
            yield return Wait.For(() => GroupOf(ids[0]) != 0 && GroupOf(ids[0]) == GroupOf(ids[1]), 5f, "the group");

            // Delete the group, then undo: both come back under new ids and are linked again.
            Build.DeleteSelection();
            yield return Wait.For(() => owner.Objects.Count == 0, 5f, "the group deleted");
            Build.Undo();
            yield return Wait.For(() => owner.Objects.Count == 2, 5f, "the group recreated");
            var restored = owner.Objects.Keys.ToList();
            Assert.IsFalse(restored.Intersect(ids).Any(), "new server-assigned ids");
            yield return Wait.For(() => GroupOf(restored[0]) != 0 && GroupOf(restored[0]) == GroupOf(restored[1]), 5f, "the relink");

            // The owner links one more object into the restored group.
            yield return OwnerCreates(new Vector3(5, 1, 5));
            ulong extra = lastReply.ObjectCreated.Object.Id;
            yield return OwnerRequest(new P.ClientMessage { ObjectLink = new P.ObjectLink { ObjectIds = { restored[0], extra } } }, "owner link");
            yield return Wait.For(() => GroupOf(extra) != 0 && GroupOf(extra) == GroupOf(restored[0]), 5f, "the owner's link in Mason's view");

            int undoSteps = Build.History.UndoCount;
            Build.Redo();
            yield return Wait.Seconds(1f);
            Assert.AreEqual(3, owner.Objects.Count, "the redo deleted nothing");
            Assert.IsTrue(Toasted("link group changed"), string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(Build.CanRedo);
            Assert.AreEqual(undoSteps, Build.History.UndoCount, "no undo entry claims the deletion");
            Assert.AreEqual(2, Build.History.RedoCount, "both delete steps are kept for redo");
            Assert.IsTrue(owner.Objects.ContainsKey(extra));
        }
    }
}
