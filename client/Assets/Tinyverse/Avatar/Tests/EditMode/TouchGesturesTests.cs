using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>SPEC_ANDROID 4.2: which finger is the joystick, which looks, and what they say.</summary>
    public class TouchGesturesTests
    {
        TouchGestures g;

        [SetUp]
        public void SetUp()
        {
            // 2000 x 1000 screen, 1 px per dp: the joystick zone is x below 800, its radius 56 px.
            g = new TouchGestures { ScreenSize = new Vector2(2000f, 1000f), DpScale = 1f };
        }

        [Test]
        public void ALeftFingerIsTheJoystickWhereverItLands()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Joystick));
            Assert.That(g.JoystickActive, Is.True);
            Assert.That(g.JoystickOrigin, Is.EqualTo(new Vector2(300f, 400f)));
            Assert.That(g.Move, Is.EqualTo(Vector2.zero), "at rest");
        }

        [Test]
        public void TheZoneIsTheLeftFortyPercent()
        {
            g.FingerDown(1, new Vector2(799f, 100f));
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Joystick));
            g.FingerUp(1);
            g.FingerDown(2, new Vector2(801f, 100f));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Look));
            Assert.That(g.JoystickActive, Is.False);
        }

        [Test]
        public void WithASheetOpenTheZoneIsFortyPercentOfTheWorldLeftOfIt()
        {
            // A sheet covering the right half: the zone is 40% of the 1000 px of world, not of the 2000 px screen,
            // so the world between 400 and 1000 px is left for looking and placing (Android phone check, December 10).
            g.WorldRight = 1000f;
            Assert.That(g.JoystickZoneRight, Is.EqualTo(400f));
            Assert.That(g.InJoystickZone(new Vector2(399f, 100f)), Is.True);
            Assert.That(g.InJoystickZone(new Vector2(401f, 100f)), Is.False);
            g.FingerDown(1, new Vector2(600f, 100f));
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Look));
            g.FingerUp(1);
            g.FingerDown(2, new Vector2(399f, 100f));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Joystick));
        }

        [Test]
        public void WithoutASheetTheZoneIsFortyPercentOfTheScreen()
        {
            foreach (var right in new[] { 0f, -1f, 5000f })
            {
                g.WorldRight = right;
                Assert.That(g.JoystickZoneRight, Is.EqualTo(800f), $"WorldRight {right}");
            }
        }

        [Test]
        public void PushingTheThumbMovesInThatDirection()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 400f + 28f)); // half the radius, up the screen
            Assert.That(g.Move.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(g.Move.y, Is.GreaterThan(0.3f).And.LessThan(0.6f), "forward, about half");
            g.FingerMove(1, new Vector2(300f - 28f, 400f));
            Assert.That(g.Move.x, Is.LessThan(0f), "left");
            Assert.That(g.Move.y, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void ARestingThumbDoesNotCreep()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(303f, 402f));
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
            Assert.That(g.Run, Is.False);
        }

        [Test]
        public void TheVectorNeverExceedsOne()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f + 500f, 400f + 500f));
            Assert.That(g.Move.magnitude, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void RunningStartsPastEightyFivePercentOfTheRadius()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 400f + 56f * 0.80f));
            Assert.That(g.Run, Is.False, "80 percent walks");
            g.FingerMove(1, new Vector2(300f, 400f + 56f * 0.90f));
            Assert.That(g.Run, Is.True, "90 percent runs");
            g.FingerMove(1, new Vector2(300f, 400f + 56f * 0.50f));
            Assert.That(g.Run, Is.False, "easing off walks again");
        }

        [Test]
        public void TheRadiusScalesWithTheDensity()
        {
            g.DpScale = 2f; // 112 px
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 400f + 56f));
            Assert.That(g.Run, Is.False, "half of 112 px");
            Assert.That(g.Move.y, Is.LessThan(0.6f));
        }

        [Test]
        public void ThePadFollowsAThumbDraggedPastTheRim()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 400f + 156f));
            Assert.That(g.JoystickOrigin.y, Is.EqualTo(400f + 100f).Within(1e-3f), "dragged along");
            Assert.That(g.Move.y, Is.EqualTo(1f).Within(1e-4f));
            // Turning back by a little is felt at once.
            g.FingerMove(1, new Vector2(300f, 400f + 156f - 56f));
            Assert.That(g.Move.magnitude, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void ReleasingStops()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 400f + 56f));
            Assert.That(g.Run, Is.True);
            g.FingerUp(1);
            Assert.That(g.JoystickActive, Is.False);
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
            Assert.That(g.Run, Is.False);
        }

        [Test]
        public void ADragOutsideTheZoneLooks()
        {
            g.FingerDown(1, new Vector2(1500f, 400f));
            g.FingerMove(1, new Vector2(1520f, 390f));
            g.FingerMove(1, new Vector2(1530f, 385f));
            Assert.That(g.TakeLookDelta(), Is.EqualTo(new Vector2(30f, -15f)));
            Assert.That(g.TakeLookDelta(), Is.EqualTo(Vector2.zero), "taken");
            Assert.That(g.JoystickActive, Is.False);
        }

        [Test]
        public void ASecondFingerInTheZoneLooksWhileTheJoystickIsHeld()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerDown(2, new Vector2(400f, 700f));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Look));
        }

        [Test]
        public void WalkingAndLookingAtOnce()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerDown(2, new Vector2(1500f, 400f));
            g.FingerMove(1, new Vector2(300f, 400f + 56f));
            g.FingerMove(2, new Vector2(1560f, 400f));
            Assert.That(g.Move.y, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(g.Run, Is.True);
            Assert.That(g.TakeLookDelta(), Is.EqualTo(new Vector2(60f, 0f)));
            Assert.That(g.IsPinching, Is.False, "one joystick and one look finger do not pinch");
            g.FingerUp(2);
            Assert.That(g.Move.y, Is.EqualTo(1f).Within(1e-4f), "still walking after the look finger lifts");
        }

        // ---- D5: a pinch across the joystick zone's edge (December 11)

        [Test]
        public void APinchThatStartsInTheJoystickZoneZooms_JoystickFingerFirst()
        {
            g.FingerDown(1, new Vector2(700f, 500f), 10f);  // in the zone: the joystick, for now
            g.FingerDown(2, new Vector2(900f, 500f), 10.1f); // right of the zone, a tenth of a second later
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Look), "the zone finger joined the pinch");
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Look));
            Assert.That(g.IsPinching, Is.True);
            Assert.That(g.JoystickActive, Is.False);
            g.FingerMove(1, new Vector2(600f, 500f));
            g.FingerMove(2, new Vector2(1000f, 500f)); // 200 -> 400 px apart
            Assert.That(g.TakePinchRatio(), Is.EqualTo(2f).Within(1e-3f), "it zooms");
            Assert.That(g.Move, Is.EqualTo(Vector2.zero), "and the avatar does not walk");
            Assert.That(g.TakeLookDelta(), Is.EqualTo(Vector2.zero), "or turn");
        }

        [Test]
        public void APinchThatStartsInTheJoystickZoneZooms_LookFingerFirst()
        {
            g.FingerDown(1, new Vector2(900f, 500f), 10f);
            g.FingerDown(2, new Vector2(700f, 500f), 10.2f);
            Assert.That(g.IsPinching, Is.True);
            Assert.That(g.JoystickActive, Is.False);
            g.FingerMove(2, new Vector2(800f, 500f)); // 200 -> 100 px apart
            Assert.That(g.TakePinchRatio(), Is.EqualTo(0.5f).Within(1e-3f), "it zooms out");
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void APinchWhollyInsideTheJoystickZoneZoomsToo()
        {
            g.FingerDown(1, new Vector2(300f, 500f), 10f);
            g.FingerDown(2, new Vector2(500f, 500f), 10.05f);
            Assert.That(g.IsPinching, Is.True);
            Assert.That(g.JoystickActive, Is.False);
        }

        [Test]
        public void AThumbThatRestsBeforeTheOtherFingerLandsStaysTheJoystick()
        {
            g.FingerDown(1, new Vector2(300f, 400f), 10f);
            g.FingerDown(2, new Vector2(1500f, 400f), 10.6f); // later than the pairing window
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Joystick));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Look));
            g.FingerMove(1, new Vector2(300f, 456f));
            g.FingerMove(2, new Vector2(1560f, 400f));
            Assert.That(g.Move.y, Is.EqualTo(1f).Within(1e-4f), "walking");
            Assert.That(g.TakeLookDelta(), Is.EqualTo(new Vector2(60f, 0f)), "and looking");
            Assert.That(g.IsPinching, Is.False);
        }

        [Test]
        public void TwoThumbsLandingAtOnceFarApartWalkAndLook()
        {
            // The two-thumb grip: both land together, the left thumb in the zone, the right one far across the screen.
            g.FingerDown(1, new Vector2(300f, 400f), 10f);
            g.FingerDown(2, new Vector2(1500f, 400f), 10f);
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Joystick));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Look));
            Assert.That(g.IsPinching, Is.False);
        }

        [Test]
        public void AThumbAlreadyWalkingStaysTheJoystick_EvenIfTheOtherFingerLandsAtOnce()
        {
            g.FingerDown(1, new Vector2(300f, 400f), 10f);
            g.FingerMove(1, new Vector2(300f, 440f)); // walking, past the slop
            g.FingerDown(2, new Vector2(1500f, 400f), 10.1f);
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Joystick));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Look));
            Assert.That(g.Move.y, Is.GreaterThan(0f));
        }

        [Test]
        public void ALookingFingerAlreadyDraggingStaysAlone_AndTheNewZoneFingerIsTheJoystick()
        {
            g.FingerDown(1, new Vector2(1500f, 400f), 10f);
            g.FingerMove(1, new Vector2(1540f, 400f));
            g.FingerDown(2, new Vector2(300f, 400f), 10.1f);
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Look));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.Joystick));
        }

        [Test]
        public void AFingerOnUIIsNotPairedIntoAPinch()
        {
            g.IsOverUI = p => p.x > 1800f;
            g.FingerDown(1, new Vector2(300f, 400f), 10f);
            g.FingerDown(2, new Vector2(1900f, 400f), 10.1f);
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.Joystick), "the joystick is untouched");
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.UI));
            Assert.That(g.IsPinching, Is.False);
        }

        [Test]
        public void AfterACrossZonePinchOneFingerLooksOn_AndANewThumbIsTheJoystick()
        {
            g.FingerDown(1, new Vector2(700f, 500f), 10f);
            g.FingerDown(2, new Vector2(900f, 500f), 10.1f);
            g.FingerMove(2, new Vector2(1000f, 500f));
            g.TakePinchRatio();
            g.FingerUp(2);
            Assert.That(g.IsPinching, Is.False);
            Assert.That(g.JoystickActive, Is.False, "the finger left in the zone keeps looking, it does not start walking");
            g.FingerMove(1, new Vector2(710f, 500f));
            Assert.That(g.TakeLookDelta(), Is.EqualTo(new Vector2(10f, 0f)), "no jump");
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
            g.FingerUp(1);
            g.FingerDown(3, new Vector2(300f, 400f), 12f);
            Assert.That(g.RoleOf(3), Is.EqualTo(TouchGestures.Role.Joystick), "a fresh thumb walks again");
            g.FingerMove(3, new Vector2(300f, 456f));
            Assert.That(g.Move.y, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void TwoLookFingersPinch()
        {
            g.FingerDown(1, new Vector2(1200f, 500f));
            g.FingerDown(2, new Vector2(1400f, 500f));
            Assert.That(g.IsPinching, Is.True);
            g.FingerMove(2, new Vector2(1600f, 500f)); // 200 -> 400 px apart
            Assert.That(g.TakePinchRatio(), Is.EqualTo(2f).Within(1e-3f), "spread: zoom in");
            Assert.That(g.TakeLookDelta(), Is.EqualTo(Vector2.zero), "a pinch does not orbit");
            g.FingerMove(2, new Vector2(1300f, 500f)); // 400 -> 100
            Assert.That(g.TakePinchRatio(), Is.EqualTo(0.25f).Within(1e-3f), "closing: zoom out");
            Assert.That(g.TakePinchRatio(), Is.EqualTo(1f), "taken");
        }

        [Test]
        public void LiftingOnePinchFingerLeavesTheOtherLookingWithoutAJump()
        {
            g.FingerDown(1, new Vector2(1200f, 500f));
            g.FingerDown(2, new Vector2(1400f, 500f));
            g.FingerMove(2, new Vector2(1500f, 500f));
            g.TakePinchRatio();
            g.FingerUp(1);
            Assert.That(g.IsPinching, Is.False);
            g.FingerMove(2, new Vector2(1510f, 500f));
            Assert.That(g.TakeLookDelta(), Is.EqualTo(new Vector2(10f, 0f)));
        }

        [Test]
        public void AFingerThatStartsOnUIBelongsToTheUI()
        {
            g.IsOverUI = p => p.x > 1800f || (p.x < 200f && p.y < 200f);
            g.FingerDown(1, new Vector2(1900f, 500f));
            g.FingerDown(2, new Vector2(100f, 100f));
            Assert.That(g.RoleOf(1), Is.EqualTo(TouchGestures.Role.UI));
            Assert.That(g.RoleOf(2), Is.EqualTo(TouchGestures.Role.UI), "not the joystick either, though in the zone");
            g.FingerMove(1, new Vector2(1500f, 500f));
            g.FingerMove(2, new Vector2(400f, 400f));
            Assert.That(g.TakeLookDelta(), Is.EqualTo(Vector2.zero));
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
            Assert.That(g.JoystickActive, Is.False);
            Assert.That(g.LookFingerCount, Is.EqualTo(0));
        }

        [Test]
        public void AFingerThatStartsOnUIDoesNotPinchWithAWorldFinger()
        {
            g.IsOverUI = p => p.x > 1800f;
            g.FingerDown(1, new Vector2(1500f, 500f));
            g.FingerDown(2, new Vector2(1900f, 500f));
            g.FingerMove(2, new Vector2(1990f, 500f));
            Assert.That(g.IsPinching, Is.False);
            Assert.That(g.TakePinchRatio(), Is.EqualTo(1f));
        }

        [Test]
        public void ResetLetsGoOfEverything()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 456f));
            g.Reset();
            Assert.That(g.JoystickActive, Is.False);
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
            Assert.That(g.Run, Is.False);
            g.FingerMove(1, new Vector2(300f, 300f)); // a stale finger is ignored
            Assert.That(g.Move, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void TheSameFingerReportedDownTwiceIsNotANewFinger()
        {
            g.FingerDown(1, new Vector2(300f, 400f));
            g.FingerMove(1, new Vector2(300f, 440f));
            g.FingerDown(1, new Vector2(300f, 440f)); // the device still says Began
            Assert.That(g.JoystickOrigin, Is.EqualTo(new Vector2(300f, 400f)));
            Assert.That(g.Move.y, Is.GreaterThan(0f));
        }
    }

    public class ExternalAvatarControlsTests
    {
        [Test]
        public void IdleControlsChangeNothing()
        {
            var inner = new ScriptedAvatarInput { Move = new Vector2(0.5f, 0.25f), Run = true };
            var input = new LayeredAvatarInput(inner, new ExternalAvatarControls());
            Assert.That(input.Move, Is.EqualTo(new Vector2(0.5f, 0.25f)));
            Assert.That(input.Run, Is.True);
            Assert.That(input.Up, Is.False);
            Assert.That(input.Down, Is.False);
            Assert.That(input.ConsumeJump(), Is.False);
            Assert.That(input.ConsumeToggleFly(), Is.False);
        }

        [Test]
        public void TheJoystickMovesAndRuns()
        {
            var ext = new ExternalAvatarControls { Move = new Vector2(0f, 1f), Run = true };
            var input = new LayeredAvatarInput(new ScriptedAvatarInput(), ext);
            Assert.That(input.Move, Is.EqualTo(new Vector2(0f, 1f)));
            Assert.That(input.Run, Is.True);
        }

        [Test]
        public void KeyboardAndJoystickAddUpToAtMostOne()
        {
            var inner = new ScriptedAvatarInput { Move = new Vector2(0f, 1f) };
            var input = new LayeredAvatarInput(inner, new ExternalAvatarControls { Move = new Vector2(0f, 1f) });
            Assert.That(input.Move.magnitude, Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void UpIsHeldAndAskForAJumpOncePerPress()
        {
            var ext = new ExternalAvatarControls();
            var input = new LayeredAvatarInput(new ScriptedAvatarInput(), ext);
            ext.Up = true;
            Assert.That(input.Up, Is.True);
            Assert.That(input.ConsumeJump(), Is.True);
            Assert.That(input.ConsumeJump(), Is.False, "held, but one jump");
            ext.Up = true;
            Assert.That(input.ConsumeJump(), Is.False, "still the same press");
            ext.Up = false;
            Assert.That(input.Up, Is.False);
            ext.Up = true;
            Assert.That(input.ConsumeJump(), Is.True, "a new press");
        }

        [Test]
        public void DownIsHeld()
        {
            var ext = new ExternalAvatarControls { Down = true };
            var input = new LayeredAvatarInput(new ScriptedAvatarInput(), ext);
            Assert.That(input.Down, Is.True);
            ext.Down = false;
            Assert.That(input.Down, Is.False);
        }

        [Test]
        public void FlyToggleIsOneShotAndBothSourcesCount()
        {
            var inner = new ScriptedAvatarInput();
            var ext = new ExternalAvatarControls();
            var input = new LayeredAvatarInput(inner, ext);
            ext.ToggleFly();
            Assert.That(input.ConsumeToggleFly(), Is.True);
            Assert.That(input.ConsumeToggleFly(), Is.False);
            inner.ToggleFly();
            Assert.That(input.ConsumeToggleFly(), Is.True, "the F key still works");
        }

        [Test]
        public void TheKeyboardsRunLockPassesThrough()
        {
            var inner = new ScriptedAvatarInput();
            var input = new LayeredAvatarInput(inner, new ExternalAvatarControls());
            inner.ToggleRunLock();
            Assert.That(input.ConsumeToggleRunLock(), Is.True);
        }

        [Test]
        public void ResetLetsGo()
        {
            var ext = new ExternalAvatarControls { Move = Vector2.one, Run = true, Up = true, Down = true };
            ext.ToggleFly();
            ext.Reset();
            Assert.That(ext.Move, Is.EqualTo(Vector2.zero));
            Assert.That(ext.Run || ext.Up || ext.Down, Is.False);
            Assert.That(ext.ConsumeJump(), Is.False);
            Assert.That(ext.ConsumeToggleFly(), Is.False);
        }
    }
}
