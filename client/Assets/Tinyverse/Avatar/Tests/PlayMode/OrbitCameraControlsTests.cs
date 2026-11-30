using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>SPEC 20: the orbit camera's eased swings, reset, held-rate keys and press-then-hold zoom.</summary>
    public class OrbitCameraControlsTests
    {
        GameObject cameraObject, targetObject;
        OrbitCamera orbit;

        [SetUp]
        public void SetUp()
        {
            cameraObject = new GameObject("Test Camera");
            cameraObject.AddComponent<Camera>();
            orbit = cameraObject.AddComponent<OrbitCamera>();
            targetObject = new GameObject("Test Target");
            targetObject.transform.SetPositionAndRotation(new Vector3(0f, 500f, 0f), Quaternion.Euler(0f, 30f, 0f));
            orbit.Target = targetObject.transform;
            // Driven by the tests: no keyboard or mouse, no swing advanced behind their back.
            orbit.InputEnabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            Object.Destroy(cameraObject);
            Object.Destroy(targetObject);
        }

        static void AssertYaw(float got, float want, string what) =>
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(got, want)), Is.LessThan(0.05f), $"{what}: heading {got}, wanted {want}");

        [Test]
        public void AFaceClickSwingsEasedToLookFromThatSide()
        {
            orbit.Yaw = 0f;
            orbit.Pitch = 20f;
            orbit.EaseDuration = 0.4f;
            orbit.LookFrom(Vector3.right); // E
            Assert.That(orbit.IsEasing, Is.True);
            orbit.StepEase(0.2f);
            AssertYaw(orbit.Yaw, 315f, "half way, turning the shorter way (0 -> 270 through 315)");
            orbit.StepEase(0.2f);
            Assert.That(orbit.IsEasing, Is.False);
            AssertYaw(orbit.Yaw, 270f, "from the east, looking west");
            Assert.That(orbit.Pitch, Is.EqualTo(20f).Within(0.01f), "a side keeps the tilt");

            orbit.LookFrom(Vector3.up);
            orbit.StepEase(1f);
            AssertYaw(orbit.Yaw, 270f, "Top keeps the heading");
            Assert.That(orbit.Pitch, Is.EqualTo(orbit.MaxPitch), "Top tilts to the limit");
        }

        [Test]
        public void DraggingStopsASwing()
        {
            orbit.Yaw = 0f;
            orbit.LookFrom(Vector3.forward);
            orbit.StepEase(0.1f);
            orbit.OrbitByPointer(new Vector2(10f, 0f));
            Assert.That(orbit.IsEasing, Is.False);
            float yaw = orbit.Yaw;
            orbit.StepEase(1f);
            Assert.That(orbit.Yaw, Is.EqualTo(yaw), "the drag wins");
        }

        [Test]
        public void PointerOrbitMatchesARightDrag()
        {
            orbit.Yaw = 10f;
            orbit.Pitch = 20f;
            orbit.OrbitSensitivity = 0.2f;
            orbit.OrbitByPointer(new Vector2(50f, 25f)); // right and up
            AssertYaw(orbit.Yaw, 20f, "right turns right");
            Assert.That(orbit.Pitch, Is.EqualTo(15f).Within(0.001f), "up looks up");
            orbit.InvertY = true;
            orbit.OrbitByPointer(new Vector2(0f, 25f));
            Assert.That(orbit.Pitch, Is.EqualTo(20f).Within(0.001f), "inverted");
        }

        [Test]
        public void ResetGoesBehindTheTargetAtTheDefaultTiltAndDistance()
        {
            orbit.Yaw = 200f;
            orbit.Pitch = 60f;
            orbit.Distance = 12f;
            orbit.ResetView();
            Assert.That(orbit.IsEasing, Is.True, "eased, not a jump");
            orbit.StepEase(orbit.EaseDuration * 0.5f);
            Assert.That(orbit.Distance, Is.LessThan(12f).And.GreaterThan(OrbitCamera.DefaultDistance));
            orbit.StepEase(orbit.EaseDuration);
            AssertYaw(orbit.Yaw, 30f, "behind the target");
            Assert.That(orbit.Pitch, Is.EqualTo(OrbitCamera.DefaultPitch));
            Assert.That(orbit.Distance, Is.EqualTo(OrbitCamera.DefaultDistance));
        }

        [Test]
        public void HeldKeysTurnTiltAndZoomAtTheirRatesWithinTheLimits()
        {
            orbit.Yaw = 0f;
            orbit.Pitch = 0f;
            orbit.TurnRate = 100f;
            orbit.TiltRate = 60f;
            orbit.Nudge(1f, 0f, 0f, 0.5f);
            AssertYaw(orbit.Yaw, 50f, "turn right");
            orbit.Nudge(-1f, 0f, 0f, 1f);
            AssertYaw(orbit.Yaw, 310f, "turn left");
            orbit.Nudge(0f, 1f, 0f, 0.5f);
            Assert.That(orbit.Pitch, Is.EqualTo(-30f).Within(0.01f), "tilt up looks up");
            orbit.Nudge(0f, 1f, 0f, 10f);
            Assert.That(orbit.Pitch, Is.EqualTo(orbit.MinPitch), "the mouse's upper limit");
            orbit.Nudge(0f, -1f, 0f, 10f);
            Assert.That(orbit.Pitch, Is.EqualTo(orbit.MaxPitch), "and its lower limit");

            orbit.Distance = 5f;
            orbit.Nudge(0f, 0f, -1f, 10f);
            Assert.That(orbit.Distance, Is.EqualTo(orbit.MaxDistance), "zoom out stops at the maximum");
            orbit.Nudge(0f, 0f, 1f, 10f);
            Assert.That(orbit.Distance, Is.EqualTo(0f), "zoom in ends in first person");
        }

        [Test]
        public void AZoomButtonStepsOnceThenZoomsWhileHeld()
        {
            orbit.Distance = 6f;
            orbit.ZoomFactor = 1.2f;
            orbit.ZoomRate = 5f;
            orbit.BeginZoom(1);
            Assert.That(orbit.Distance, Is.EqualTo(5f).Within(0.001f), "one step at once");
            orbit.StepHeldZoom(0.2f);
            Assert.That(orbit.Distance, Is.EqualTo(5f).Within(0.001f), "a short click is one step");
            orbit.StepHeldZoom(0.3f);
            Assert.That(orbit.Distance, Is.LessThan(5f), "held, it zooms on");
            orbit.EndZoom();
            float d = orbit.Distance;
            orbit.StepHeldZoom(1f);
            Assert.That(orbit.Distance, Is.EqualTo(d), "released");

            orbit.Distance = 14f;
            orbit.BeginZoom(-1);
            orbit.StepHeldZoom(5f);
            orbit.EndZoom();
            Assert.That(orbit.Distance, Is.EqualTo(orbit.MaxDistance), "held zoom out stops at the maximum");
        }

        [Test]
        public void AZoomStopsTheDistancePartOfAReset()
        {
            orbit.Distance = 12f;
            orbit.ResetView();
            orbit.StepEase(0.05f);
            orbit.BeginZoom(1);
            orbit.EndZoom();
            float d = orbit.Distance;
            orbit.StepEase(1f);
            Assert.That(orbit.Distance, Is.EqualTo(d), "the zoom wins");
        }

        [UnityTest]
        public IEnumerator TheViewIsReportedEveryFrame()
        {
            float yaw = -1f, pitch = -1f;
            orbit.ViewApplied += (y, p) => { yaw = y; pitch = p; };
            orbit.Yaw = 123f;
            orbit.Pitch = 34f;
            yield return null;
            yield return null;
            Assert.That(yaw, Is.EqualTo(123f).Within(0.01f));
            Assert.That(pitch, Is.EqualTo(34f).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator ASwingRunsByItselfInLateUpdate()
        {
            orbit.Yaw = 0f;
            orbit.EaseDuration = 0.1f;
            orbit.LookFrom(Vector3.left);
            float deadline = Time.realtimeSinceStartup + 3f;
            while (orbit.IsEasing && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(orbit.IsEasing, Is.False);
            AssertYaw(orbit.Yaw, 90f, "from the west");
        }
    }
}
