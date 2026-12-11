using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A reconnect keeps the build selection (Android phone check, December 10: the file picker drops the
    /// connection, and the object had to be tapped again before its Picture or Mesh could be set).
    /// </summary>
    public sealed class BuildReconnectSessionTests
    {
        const ulong Box = 21, Bench = 22, Lamp = 23;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Objects.Add(FakeServer.Object(Box, "box", new Vector3(-3f, 1f, 3f)));
            h.Server.Objects.Add(FakeServer.Object(Bench, "bench", new Vector3(0f, 1f, 3f)));
            h.Server.Objects.Add(FakeServer.Object(Lamp, "lamp", new Vector3(3f, 1f, 3f)));
            yield return h.Join();
            yield return FakeSessionHarness.Frames(2);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        IEnumerator Reconnect()
        {
            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.WelcomeCount == 2 && h.Session.SnapshotComplete, 15f, "the reconnect");
            yield return FakeSessionHarness.Frames(2);
        }

        [UnityTest]
        public IEnumerator TheSelectedObjectIsStillSelectedAfterAReconnect()
        {
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Box);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(h.UI.Build.HasSelection);

            yield return Reconnect();
            Assert.AreEqual(Box, h.Session.Build.SelectedId);
            Assert.IsTrue(h.UI.Build.HasSelection, "the panel shows it again");
            Assert.AreEqual(Box, h.UI.Build.Selection.Id);
        }

        [UnityTest]
        public IEnumerator SeveralPicksComeBackWithTheSamePrimary()
        {
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Box);
            h.Session.Build.TogglePick(Lamp);
            yield return FakeSessionHarness.Frames(2);
            Assert.AreEqual(Lamp, h.Session.Build.SelectedId);

            yield return Reconnect();
            CollectionAssert.AreEquivalent(new[] { Box, Lamp }, h.Session.Build.SelectedIds.ToArray());
            Assert.AreEqual(Lamp, h.Session.Build.SelectedId);
        }

        [UnityTest]
        public IEnumerator AnObjectGoneWhileAwayIsNotSelected()
        {
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Box);
            h.Session.Build.TogglePick(Bench);
            yield return FakeSessionHarness.Frames(2);
            h.Server.Objects.RemoveAll(o => o.Id == Bench);

            yield return Reconnect();
            CollectionAssert.AreEqual(new[] { Box }, h.Session.Build.SelectedIds.ToArray(), "the rest of the selection stays");
            h.Server.Objects.RemoveAll(o => o.Id == Box);
            yield return Reconnect2();
            Assert.IsNull(h.Session.Build.SelectedId);
            Assert.IsFalse(h.UI.Build.HasSelection);
        }

        IEnumerator Reconnect2()
        {
            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.WelcomeCount == 3 && h.Session.SnapshotComplete, 15f, "the second reconnect");
            yield return FakeSessionHarness.Frames(2);
        }

        [UnityTest]
        public IEnumerator OutsideBuildModeNothingIsSelectedAfterAReconnect()
        {
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Box);
            h.Session.SetBuildMode(false);
            yield return Reconnect();
            Assert.IsNull(h.Session.Build.SelectedId);
            h.Session.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsNull(h.Session.Build.SelectedId, "build mode opens with nothing selected, as before");
        }
    }
}
