using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The linked-object glue (SPEC 19.2) on a fake server: the Link button sends ObjectLink for the picked set, the
    /// panel shows Link only for a pickable set, and deleting several loose objects sends one ObjectDelete each.
    /// </summary>
    public sealed class GroupSessionTests
    {
        const ulong A = 11, B = 12, C = 13;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Objects.Add(FakeServer.Object(A, "a", new Vector3(-3f, 1f, 3f)));
            h.Server.Objects.Add(FakeServer.Object(B, "b", new Vector3(0f, 1f, 3f)));
            h.Server.Objects.Add(FakeServer.Object(C, "c", new Vector3(3f, 1f, 3f)));
            yield return h.Join();
            h.Session.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        [UnityTest]
        public IEnumerator LinkButtonSendsObjectLinkForThePickedSet()
        {
            var build = h.Session.Build;
            var panel = h.UI.Build;
            build.Select(A);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsFalse(panel.LinkShown, "one object: nothing to link");
            Assert.IsFalse(panel.UnlinkShown);

            build.TogglePick(C);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(panel.LinkShown, "two picked objects can be linked");
            Assert.IsFalse(panel.UnlinkShown, "they are not a group yet");

            build.LinkSelection();
            yield return h.WaitFor(Kind.ObjectLink, 1, m =>
                CollectionAssert.AreEquivalent(new ulong[] { A, C }, m.ObjectLink.ObjectIds.ToArray()));
        }

        [UnityTest]
        public IEnumerator DeletingSeveralLooseObjectsSendsOneDeleteEach()
        {
            var build = h.Session.Build;
            build.Select(A);
            build.TogglePick(B);
            build.DeleteSelection();
            yield return Wait.For(() => h.Server.Of(Kind.ObjectDelete).Count == 2, 5f, "two deletes");
            CollectionAssert.AreEquivalent(new ulong[] { A, B }, h.Server.Of(Kind.ObjectDelete).Select(m => m.ObjectDelete.Id).ToArray());
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectLink).Count);
        }

        [UnityTest]
        public IEnumerator LinkingIsRefusedForOneObject()
        {
            var build = h.Session.Build;
            string refusal = null;
            build.Refused += m => refusal = m;
            build.Select(A);
            build.LinkSelection();
            yield return FakeSessionHarness.Frames(2);
            Assert.IsNotNull(refusal);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectLink).Count);
        }
    }
}
