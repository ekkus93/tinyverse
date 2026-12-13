using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>Fingers on a simulated touchscreen: the joystick, the look, the pinch and the UI (SPEC_ANDROID 4.2).</summary>
    public class TouchscreenControllerTests
    {
        AvatarTestScene scene;
        Touchscreen screen;
        TouchscreenController controller;
        OrbitCamera orbit;
        bool overUI;

        [SetUp]
        public void SetUp()
        {
            scene = new AvatarTestScene();
            screen = InputSystem.AddDevice<Touchscreen>();
            var go = new GameObject("TouchscreenController");
            controller = go.AddComponent<TouchscreenController>();
            controller.Device = screen;
            controller.ScreenSizeOverride = new Vector2(2000f, 1000f);
            controller.DpScaleOverride = 1f;
            controller.enabled = false; // the tests step it by hand
            orbit = scene.Track(OrbitCamera.Create());
            controller.Orbit = orbit;
            controller.IsOverUI = p => overUI && p.x > 1800f;
            overUI = false;
            scene.Track(controller);
        }

        [TearDown]
        public void TearDown()
        {
            InputSystem.RemoveDevice(screen);
            scene.Dispose();
        }

        void Touch(int id, TouchPhase phase, Vector2 position) =>
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = phase, position = position, pressure = 1f });

        void Frame()
        {
            InputSystem.Update();
            controller.Step();
        }

        [Test]
        public void TheJoystickWalksForwardAndStopsWhenReleased()
        {
            Touch(1, TouchPhase.Began, new Vector2(300f, 400f));
            Frame();
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero));
            Touch(1, TouchPhase.Moved, new Vector2(300f, 430f));
            Frame();
            Assert.That(controller.Controls.Move.y, Is.GreaterThan(0.3f));
            Assert.That(controller.Controls.Run, Is.False);
            Touch(1, TouchPhase.Moved, new Vector2(300f, 460f));
            Frame();
            Assert.That(controller.Controls.Run, Is.True, "pushed to the rim");
            Touch(1, TouchPhase.Ended, new Vector2(300f, 460f));
            Frame();
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero));
            Assert.That(controller.Controls.Run, Is.False);
        }

        [Test]
        public void TheAvatarsInputSeesTheJoystick()
        {
            var layered = new LayeredAvatarInput(new ScriptedAvatarInput(), controller.Controls);
            Touch(1, TouchPhase.Began, new Vector2(300f, 400f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(300f + 56f, 400f));
            Frame();
            Assert.That(layered.Move.x, Is.EqualTo(1f).Within(1e-3f));
            Assert.That(layered.Run, Is.True);
        }

        [Test]
        public void ChangedIsRaisedAsTheJoystickAppearsMovesAndGoes()
        {
            int changes = 0;
            controller.Changed += () => changes++;
            Touch(1, TouchPhase.Began, new Vector2(300f, 400f));
            Frame();
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(controller.Gestures.JoystickActive, Is.True);
            Touch(1, TouchPhase.Moved, new Vector2(300f, 420f));
            Frame();
            Assert.That(changes, Is.EqualTo(2));
            Frame();
            Assert.That(changes, Is.EqualTo(2), "nothing moved");
            Touch(1, TouchPhase.Ended, new Vector2(300f, 420f));
            Frame();
            Assert.That(changes, Is.EqualTo(3));
            Assert.That(controller.Gestures.JoystickActive, Is.False);
        }

        [Test]
        public void ADragOutsideTheJoystickZoneTurnsTheCameraLikeARightDrag()
        {
            float yaw = orbit.Yaw, pitch = orbit.Pitch;
            Touch(1, TouchPhase.Began, new Vector2(1500f, 500f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(1600f, 500f)); // 100 px right
            Frame();
            Assert.That(orbit.Yaw - yaw, Is.EqualTo(100f * orbit.OrbitSensitivity).Within(1e-3f));
            Touch(1, TouchPhase.Moved, new Vector2(1600f, 400f)); // 100 px down the screen
            Frame();
            Assert.That(orbit.Pitch - pitch, Is.EqualTo(100f * orbit.OrbitSensitivity).Within(1e-3f), "dragging down tilts the view down, as the mouse does");
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero), "looking does not walk");
        }

        [Test]
        public void ThePinchZoomsAndSpreadingMovesIn()
        {
            orbit.Distance = 6f;
            Touch(1, TouchPhase.Began, new Vector2(1200f, 500f));
            Touch(2, TouchPhase.Began, new Vector2(1400f, 500f));
            Frame();
            Touch(2, TouchPhase.Moved, new Vector2(1600f, 500f)); // twice as far apart
            Frame();
            Assert.That(orbit.Distance, Is.LessThan(6f), "spreading zooms in");
            Assert.That(orbit.Distance, Is.EqualTo(6f / Mathf.Pow(orbit.ZoomFactor, Mathf.Log(2f) / Mathf.Log(orbit.ZoomFactor))).Within(0.01f), "by the pinch ratio");
            float inside = orbit.Distance;
            Touch(2, TouchPhase.Moved, new Vector2(1300f, 500f));
            Frame();
            Assert.That(orbit.Distance, Is.GreaterThan(inside), "closing zooms out");
        }

        [Test]
        public void APinchAcrossTheJoystickZonesEdgeZoomsWithoutWalking([Values] bool zoneFingerFirst)
        {
            // D5: the joystick zone ends at x = 800 on this 2000 px screen; one finger lands either side of it.
            orbit.Distance = 6f;
            float yaw = orbit.Yaw;
            var inZone = new Vector2(700f, 500f);
            var outside = new Vector2(900f, 500f);
            Touch(1, TouchPhase.Began, zoneFingerFirst ? inZone : outside);
            Frame();
            Touch(2, TouchPhase.Began, zoneFingerFirst ? outside : inZone);
            Frame();
            Touch(1, TouchPhase.Moved, zoneFingerFirst ? new Vector2(600f, 500f) : new Vector2(1000f, 500f));
            Touch(2, TouchPhase.Moved, zoneFingerFirst ? new Vector2(1000f, 500f) : new Vector2(600f, 500f));
            Frame();
            Assert.That(orbit.Distance, Is.LessThan(6f), "spreading zooms in");
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero), "the avatar does not walk");
            Assert.That(orbit.Yaw, Is.EqualTo(yaw), "or turn");
            Touch(1, TouchPhase.Ended, zoneFingerFirst ? new Vector2(600f, 500f) : new Vector2(1000f, 500f));
            Touch(2, TouchPhase.Ended, zoneFingerFirst ? new Vector2(1000f, 500f) : new Vector2(600f, 500f));
            Frame();
            Touch(3, TouchPhase.Began, new Vector2(300f, 400f));
            Frame();
            Touch(3, TouchPhase.Moved, new Vector2(300f, 456f));
            Frame();
            Assert.That(controller.Controls.Move.y, Is.EqualTo(1f).Within(1e-3f), "after the pinch a thumb walks again");
        }

        [Test]
        public void APinchDoesNotOrbit()
        {
            float yaw = orbit.Yaw;
            Touch(1, TouchPhase.Began, new Vector2(1200f, 500f));
            Touch(2, TouchPhase.Began, new Vector2(1400f, 500f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(1150f, 500f));
            Touch(2, TouchPhase.Moved, new Vector2(1450f, 500f));
            Frame();
            Assert.That(orbit.Yaw, Is.EqualTo(yaw));
        }

        [Test]
        public void WalkingAndLookingAtOnceWithTwoFingers()
        {
            float yaw = orbit.Yaw;
            Touch(1, TouchPhase.Began, new Vector2(300f, 400f));
            Touch(2, TouchPhase.Began, new Vector2(1500f, 500f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(300f, 456f));
            Touch(2, TouchPhase.Moved, new Vector2(1550f, 500f));
            Frame();
            Assert.That(controller.Controls.Move.y, Is.EqualTo(1f).Within(1e-3f));
            Assert.That(controller.Controls.Run, Is.True);
            Assert.That(orbit.Yaw, Is.Not.EqualTo(yaw), "the camera turned meanwhile");
            Touch(2, TouchPhase.Ended, new Vector2(1550f, 500f));
            Frame();
            Assert.That(controller.Controls.Move.y, Is.EqualTo(1f).Within(1e-3f), "the thumb still walks");
        }

        [Test]
        public void AFingerThatStartsOnUIDoesNothingInTheWorld()
        {
            overUI = true;
            float yaw = orbit.Yaw, distance = orbit.Distance;
            Touch(1, TouchPhase.Began, new Vector2(1900f, 500f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(1500f, 500f)); // dragged off the UI: still the UI's
            Frame();
            Assert.That(orbit.Yaw, Is.EqualTo(yaw));
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero));
            Touch(2, TouchPhase.Began, new Vector2(1900f, 600f));
            Frame();
            Touch(2, TouchPhase.Moved, new Vector2(1990f, 600f));
            Frame();
            Assert.That(orbit.Distance, Is.EqualTo(distance), "two UI fingers do not pinch");
        }

        [Test]
        public void FingersAreIgnoredAndLetGoWhileInactive()
        {
            bool active = true;
            controller.Active = () => active;
            Touch(1, TouchPhase.Began, new Vector2(300f, 400f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(300f, 456f));
            Frame();
            Assert.That(controller.Controls.Move.y, Is.GreaterThan(0.9f));
            active = false; // a menu opened
            Frame();
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero), "let go");
            Assert.That(controller.Controls.Run, Is.False);
            active = true;
            Touch(1, TouchPhase.Moved, new Vector2(300f, 460f));
            Frame();
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero), "a finger that began before is not the joystick now");
            Touch(1, TouchPhase.Ended, new Vector2(300f, 460f));
            Frame();
            Touch(3, TouchPhase.Began, new Vector2(300f, 400f));
            Frame();
            Assert.That(controller.Gestures.JoystickActive, Is.True, "a new finger is");
        }

        // A finger whose first move comes in the same input update as its landing: the touch reads Moved, never Began
        // (the Input System overwrites the phase). adb's swipes do this nearly every time; a fast thumb can too.
        void LandAndMove(int id, Vector2 from, Vector2 to)
        {
            Touch(id, TouchPhase.Began, from);
            Touch(id, TouchPhase.Moved, to);
        }

        [Test]
        public void AFingerThatLandsAndMovesInOneUpdateStillDrivesTheJoystick()
        {
            Frame();
            LandAndMove(1, new Vector2(300f, 400f), new Vector2(300f, 430f));
            Frame();
            Assert.That(controller.Gestures.JoystickActive, Is.True, "the finger is the joystick's");
            Assert.That(controller.Gestures.JoystickOrigin, Is.EqualTo(new Vector2(300f, 400f)), "centred where it landed");
            Assert.That(controller.Controls.Move.y, Is.GreaterThan(0.3f), "and pushed already");
            Touch(1, TouchPhase.Moved, new Vector2(300f, 460f));
            Frame();
            Assert.That(controller.Controls.Run, Is.True);
            Touch(1, TouchPhase.Ended, new Vector2(300f, 460f));
            Frame();
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void ALookDragThatLandsAndMovesInOneUpdateStillTurnsTheCamera()
        {
            float yaw = orbit.Yaw;
            Frame();
            LandAndMove(1, new Vector2(1500f, 500f), new Vector2(1600f, 500f));
            Frame();
            Assert.That(orbit.Yaw - yaw, Is.EqualTo(100f * orbit.OrbitSensitivity).Within(1e-3f), "turned by the whole drag");
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void AFingerThatLandsOnUIAndMovesInOneUpdateStaysTheUIs()
        {
            overUI = true;
            float yaw = orbit.Yaw;
            Frame();
            LandAndMove(1, new Vector2(1900f, 500f), new Vector2(1500f, 500f));
            Frame();
            Assert.That(orbit.Yaw, Is.EqualTo(yaw), "judged where it landed, on the UI");
        }

        [Test]
        public void AFingerHeldWhileInactiveStaysIgnoredThoughItIsFirstSeenMoving()
        {
            bool active = false;
            controller.Active = () => active;
            LandAndMove(1, new Vector2(300f, 400f), new Vector2(300f, 430f));
            Frame(); // off: a menu is open
            active = true;
            Touch(1, TouchPhase.Moved, new Vector2(300f, 460f));
            Frame();
            Assert.That(controller.Gestures.JoystickActive, Is.False, "it was down before the controls came back");
            Assert.That(controller.Controls.Move, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void NoCameraOrAvatarIsNeededToReadTheJoystick()
        {
            controller.Orbit = null;
            Touch(1, TouchPhase.Began, new Vector2(1500f, 500f));
            Frame();
            Touch(1, TouchPhase.Moved, new Vector2(1600f, 500f));
            Assert.DoesNotThrow(Frame);
        }

        static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        [UnityTest]
        public IEnumerator UpAndDownMoveAFlyingAvatarAndFlyTogglesIt()
        {
            scene.Ground();
            var (avatar, _) = scene.Local(new Vector3(0f, 0.05f, 0f));
            avatar.InputSource = new LayeredAvatarInput(new ScriptedAvatarInput(), controller.Controls);
            yield return Frames(20);
            Assert.That(avatar.IsFlying, Is.False);
            controller.Controls.ToggleFly();
            yield return Frames(5);
            Assert.That(avatar.IsFlying, Is.True, "the Fly button toggles flying");
            float y0 = avatar.transform.position.y;
            controller.Controls.Up = true;
            yield return Frames(30);
            Assert.That(avatar.transform.position.y, Is.GreaterThan(y0 + 0.2f), "Up rises");
            controller.Controls.Up = false;
            yield return Frames(5);
            float y1 = avatar.transform.position.y;
            controller.Controls.Down = true;
            yield return Frames(30);
            Assert.That(avatar.transform.position.y, Is.LessThan(y1 - 0.2f), "Down descends");
            controller.Controls.Down = false;
            controller.Controls.ToggleFly();
            yield return Frames(5);
            Assert.That(avatar.IsFlying, Is.False, "Fly again lands");
        }

        [UnityTest]
        public IEnumerator UpJumpsAWalkingAvatar()
        {
            scene.Ground();
            var (avatar, _) = scene.Local(new Vector3(0f, 0.05f, 0f));
            avatar.InputSource = new LayeredAvatarInput(new ScriptedAvatarInput(), controller.Controls);
            yield return Frames(30);
            float y0 = avatar.transform.position.y;
            controller.Controls.Up = true;
            float peak = y0;
            for (int i = 0; i < 20; i++)
            {
                yield return null;
                peak = Mathf.Max(peak, avatar.transform.position.y);
            }
            controller.Controls.Up = false;
            Assert.That(peak, Is.GreaterThan(y0 + 0.3f), "a jump");
        }
    }
}
