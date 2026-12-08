using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Tinyverse.Building;
using Tinyverse.Net;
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
    /// "Nothing happened" is shown after a server round trip, not a fixed wait (K6, task L4): see <see cref="Settled"/>.
    /// When Mason's view already shows the owner's link, the client's own check refuses and sends nothing; the server's
    /// guard is reached only when Mason's view is behind, which <see cref="UndoIsRefusedByTheServerWhenMasonsViewIsBehind"/>
    /// arranges by holding back Mason's message pump while the owner links.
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
            yield return Wait.Seconds(0.5f); // let the camera settle behind the avatar (not a server barrier)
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

        /// <summary>
        /// Answers once the server has handled everything sent on this connection before it: an Observe with a tiny
        /// radius goes through the world task, which handles one connection's commands in order and queues their
        /// replies and events on that session's one outbound queue in order (Ping is answered without the world, so it
        /// is no barrier). The connection dispatches them in order on the main thread, so by the time this answer is
        /// in, so are the earlier request's reply and events. The await resumes through the main thread's
        /// synchronization context, after the continuations those earlier replies queued there (the session's own
        /// handling of a guarded delete's refusal is one), so the task completes only once they have run.
        /// </summary>
        static async Task ObserveRoundTrip(TinyverseConnection conn)
        {
            while (true)
            {
                try
                {
                    await conn.RequestAsync(new P.ClientMessage { Observe = new P.Observe { Radius = 0.01f } });
                    return;
                }
                catch (TinyverseServerException e) when (e.Code == P.ErrorCode.RateLimited)
                {
                    await Task.Delay(100); // refused before the world: ask again
                }
            }
        }

        /// <summary>
        /// The barrier after Mason's undo or redo: a round trip on Mason's connection (the guarded delete's refusal or
        /// deletion events are in, and the session has acted on them), then one on the owner's. The world is one task
        /// for all connections, so the owner's Observe, sent after Mason's was answered, is handled after the guarded
        /// delete, and any ObjectDeleted it caused is already in the owner's queue ahead of the answer.
        /// </summary>
        IEnumerator Settled()
        {
            yield return Wait.Task(ObserveRoundTrip(h.Session.Connection), 10f, "the round trip on Mason's connection");
            yield return Wait.Task(ObserveRoundTrip(owner.Conn), 10f, "the round trip on the owner's connection");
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

            // Mason's view shows the link, so the client's own check refuses; the round trip shows nothing went out.
            Build.Undo();
            yield return Settled();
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
        public IEnumerator UndoIsRefusedByTheServerWhenMasonsViewIsBehind()
        {
            yield return Place(new Vector3(0, 0, 4), 1);
            ulong mine = owner.Objects.Keys.Single();
            yield return Wait.For(() => Build.CanUndo, 5f, "the create in the history");
            yield return OwnerCreates(new Vector3(5, 1, 5));
            ulong theirs = lastReply.ObjectCreated.Object.Id;
            yield return Wait.For(() => h.Session.Objects.Contains(theirs), 5f, "the owner's object in Mason's view");

            // Hold back Mason's pump: the link is applied on the server, but Mason's registry does not hear of it, so the
            // client's own check passes and the guarded delete goes to the server, which must refuse it.
            var masonPump = h.Camera.GetComponent<Driver>();
            masonPump.enabled = false;
            try
            {
                yield return OwnerRequest(new P.ClientMessage { ObjectLink = new P.ObjectLink { ObjectIds = { mine, theirs } } }, "owner link");
                Assert.AreEqual(0UL, GroupOf(mine), "Mason's view is behind: it does not show the link yet");
                Build.Undo();
                Assert.AreEqual(1, Build.History.RedoCount, "the client's check passed and the guarded delete was sent");
            }
            finally { masonPump.enabled = true; }

            yield return Settled();
            Assert.AreEqual(2, owner.Objects.Count, "nothing was deleted on the server");
            Assert.IsTrue(h.Session.Objects.Contains(mine) && h.Session.Objects.Contains(theirs), "nor in Mason's view");
            Assert.IsTrue(Toasted("Can't undo or redo this: the objects' link group changed"), "the server's refusal is shown: " + string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(Build.CanUndo, "the step is back");
            Assert.IsFalse(Build.CanRedo, "no redo entry claims the deletion");
            Assert.IsTrue(GroupOf(mine) != 0 && GroupOf(mine) == GroupOf(theirs), "Mason's view caught up with the link");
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
            Build.Redo(); // refused by the client's own check, as Mason's view shows the owner's link
            yield return Settled();
            Assert.AreEqual(3, owner.Objects.Count, "the redo deleted nothing");
            Assert.IsTrue(Toasted("link group changed"), string.Join("; ", h.UI.Toasts.Messages));
            Assert.IsTrue(Build.CanRedo);
            Assert.AreEqual(undoSteps, Build.History.UndoCount, "no undo entry claims the deletion");
            Assert.AreEqual(2, Build.History.RedoCount, "both delete steps are kept for redo");
            Assert.IsTrue(owner.Objects.ContainsKey(extra));
        }
    }
}
