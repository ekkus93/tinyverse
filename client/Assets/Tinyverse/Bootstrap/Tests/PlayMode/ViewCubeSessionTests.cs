using System.Collections;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>SPEC 20 in a session: the view cube follows the orbit camera and drives it, but not while typing.</summary>
    public sealed class ViewCubeSessionTests
    {
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            yield return h.Join();
            yield return FakeSessionHarness.Frames(5);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        OrbitCamera Orbit => h.Session.Orbit;
        ViewCube Cube => h.UI.ViewCube;

        static int Face(string label) => System.Array.FindIndex(ViewCubeGeometry.Faces, f => f.Label == label);

        void ClickFace(string label)
        {
            var c = Cube.FaceCentre(Face(label), out bool visible);
            Assert.IsTrue(visible, label + " is visible");
            Cube.PointerDownAt(c);
            Cube.PointerUpAt(c);
        }

        static void AssertYaw(float got, float want, string what) =>
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(got, want)), Is.LessThan(0.5f), $"{what}: heading {got}, wanted {want}");

        [UnityTest]
        public IEnumerator TheCubeFollowsTheCamera()
        {
            Orbit.Yaw = 123f;
            Orbit.Pitch = 34f;
            yield return FakeSessionHarness.Frames(2);
            Assert.That(Cube.Yaw, Is.EqualTo(123f).Within(0.01f));
            Assert.That(Cube.Pitch, Is.EqualTo(34f).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator FaceClicksSwingTheView()
        {
            Orbit.Yaw = 30f;
            Orbit.Pitch = 20f;
            yield return FakeSessionHarness.Frames(2);
            ClickFace("W"); // seen from the south-west
            yield return Wait.For(() => !Orbit.IsEasing, 3f, "the swing");
            AssertYaw(Orbit.Yaw, 90f, "from the west, looking east");
            Assert.That(Orbit.Pitch, Is.EqualTo(20f).Within(0.01f), "a side keeps the tilt");
            ClickFace("Top");
            yield return Wait.For(() => !Orbit.IsEasing, 3f, "the swing");
            Assert.That(Orbit.Pitch, Is.EqualTo(Orbit.MaxPitch));
            yield return FakeSessionHarness.Frames(2);
            Assert.That(Cube.Pitch, Is.EqualTo(Orbit.MaxPitch).Within(0.01f), "the cube turned too");
        }

        [UnityTest]
        public IEnumerator DraggingTheCubeTurnsTheViewLikeARightDrag()
        {
            Orbit.Yaw = 0f;
            Orbit.Pitch = 20f;
            yield return null;
            var c = Cube.FaceCentre(Face("S"), out _);
            Cube.PointerDownAt(c);
            Cube.PointerMoveTo(c + new Vector2(50f, 0f));
            Cube.PointerUpAt(c + new Vector2(50f, 0f));
            float scale = h.UI.PanelSettings.scale;
            AssertYaw(Orbit.Yaw, 50f * scale * Orbit.OrbitSensitivity, "turned right");
            Assert.IsFalse(Orbit.IsEasing, "the drag was not also a click");
            Assert.That(WorldSession.ViewCubeDragToScreen(new Vector2(10f, 4f), 2f), Is.EqualTo(new Vector2(20f, -8f)));
        }

        [UnityTest]
        public IEnumerator HomeResetsAndTheButtonsZoom()
        {
            Orbit.Yaw = AvatarMotion.NormalizeYaw(h.Session.LocalAvatar.CurrentPose.Yaw + 140f);
            Orbit.Pitch = 60f;
            Orbit.Distance = 11f;
            yield return null;
            Cube.ClickHome();
            yield return Wait.For(() => !Orbit.IsEasing, 3f, "the reset");
            AssertYaw(Orbit.Yaw, h.Session.LocalAvatar.CurrentPose.Yaw, "behind the avatar");
            Assert.That(Orbit.Pitch, Is.EqualTo(OrbitCamera.DefaultPitch));
            Assert.That(Orbit.Distance, Is.EqualTo(OrbitCamera.DefaultDistance));

            Cube.PressZoom(1);
            Cube.ReleaseZoom();
            Assert.That(Orbit.Distance, Is.EqualTo(OrbitCamera.DefaultDistance / Orbit.ZoomFactor).Within(0.001f), "one click, one step");
            Cube.PressZoom(-1);
            yield return Wait.Seconds(1f);
            Cube.ReleaseZoom();
            Assert.That(Orbit.Distance, Is.GreaterThan(OrbitCamera.DefaultDistance), "held, it zooms on");
        }

        [UnityTest]
        public IEnumerator InactiveWhileTyping()
        {
            h.UI.OpenChat();
            yield return FakeSessionHarness.Frames(3);
            Assert.IsTrue(h.UI.IsTextInputFocused);
            Assert.IsFalse(Cube.Interactive);
            Orbit.Yaw = 30f;
            yield return FakeSessionHarness.Frames(2);
            ClickFace("W");
            Cube.ClickHome();
            yield return FakeSessionHarness.Frames(3);
            Assert.IsFalse(Orbit.IsEasing);
            AssertYaw(Orbit.Yaw, 30f, "unchanged");
            h.UI.HandleEscape();
            yield return FakeSessionHarness.Frames(3);
            Assert.IsTrue(Cube.Interactive, "back after typing");
        }
    }
}
