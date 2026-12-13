using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.Building.Tests
{
    /// <summary>What the build tools get from a simulated touchscreen (SPEC_ANDROID 5).</summary>
    public class TouchscreenBuildInputTests
    {
        Touchscreen screen;
        InputSystemBuildInput input;
        float now;

        [SetUp]
        public void SetUp()
        {
            screen = InputSystem.AddDevice<Touchscreen>();
            now = 10f;
            input = new InputSystemBuildInput { Device = screen, Clock = () => now, DpScaleOverride = 1f };
        }

        [TearDown]
        public void TearDown()
        {
            input.Dispose();
            if (screen.added) InputSystem.RemoveDevice(screen);
        }

        void Touch(int id, TouchPhase phase, Vector2 position)
        {
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = phase, position = position, pressure = 1f });
            InputSystem.Update();
        }

        [Test]
        public void AFingerIsThePointerWhileItIsDown()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            var down = input.Poll();
            Assert.That(down.Touch, Is.True);
            Assert.That(down.HasPointer, Is.True);
            Assert.That(down.PrimaryPressed, Is.True, "a handle is grabbed when the finger lands");
            Assert.That(down.PrimaryHeld, Is.True);
            Assert.That(down.Pointer, Is.EqualTo(new Vector2(400f, 300f)));
            Assert.That(down.Tapped, Is.False, "a tap is known only when the finger lifts");

            Touch(1, TouchPhase.Moved, new Vector2(500f, 320f));
            var move = input.Poll();
            Assert.That(move.PrimaryPressed, Is.False);
            Assert.That(move.PrimaryHeld, Is.True);
            Assert.That(move.Pointer, Is.EqualTo(new Vector2(500f, 320f)));
        }

        [Test]
        public void ThereIsNoPointerBetweenFingers()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            input.Poll();
            var idle = input.Poll();
            Assert.That(idle.HasPointer, Is.False);
            Assert.That(idle.Touch, Is.False);
        }

        [Test]
        public void ALiftWithinTheTapLimitsIsATap()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(403f, 301f));
            var up = input.Poll();
            Assert.That(up.PrimaryReleased, Is.True);
            Assert.That(up.PrimaryHeld, Is.False);
            Assert.That(up.Tapped, Is.True);
            Assert.That(up.Pointer, Is.EqualTo(new Vector2(403f, 301f)));
            Assert.That(up.HasPointer, Is.True);
        }

        // A phone's quick tap: landed and lifted within one input update, so the poll sees it only as Ended.
        void QuickTap(int id, Vector2 at)
        {
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = TouchPhase.Began, position = at, startPosition = at, pressure = 1f });
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = TouchPhase.Ended, position = at, startPosition = at, pressure = 0f });
            InputSystem.Update();
        }

        [Test]
        public void AFingerFirstSeenMovingIsAPressWhereItLandedThenADrag()
        {
            input.Poll(); // polling, as it does every frame in build mode
            now += 0.02f;
            // Landed and moved within one input update: the poll sees it only as Moved.
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Began, position = new Vector2(400f, 300f), pressure = 1f });
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Moved, position = new Vector2(440f, 300f), pressure = 1f });
            InputSystem.Update();
            var down = input.Poll();
            Assert.That(down.Touch, Is.True);
            Assert.That(down.PrimaryPressed, Is.True, "the handle under the landing is grabbed");
            Assert.That(down.PrimaryHeld, Is.True);
            Assert.That(down.Pointer, Is.EqualTo(new Vector2(400f, 300f)), "pressed where it landed");
            now += 0.02f;
            var drag = input.Poll();
            Assert.That(drag.PrimaryPressed, Is.False);
            Assert.That(drag.PrimaryHeld, Is.True);
            Assert.That(drag.Pointer, Is.EqualTo(new Vector2(440f, 300f)), "then dragged");
        }

        [Test]
        public void AFingerFirstSeenLiftedIsAPressReleaseAndTap()
        {
            input.Poll(); // polling, as it does every frame in build mode
            now += 0.02f;
            QuickTap(1, new Vector2(400f, 300f));
            var up = input.Poll();
            Assert.That(up.Touch, Is.True);
            Assert.That(up.PrimaryPressed, Is.True);
            Assert.That(up.PrimaryReleased, Is.True);
            Assert.That(up.PrimaryHeld, Is.False);
            Assert.That(up.Tapped, Is.True);
            Assert.That(up.Pointer, Is.EqualTo(new Vector2(400f, 300f)));

            InputSystem.Update();
            var later = input.Poll();
            Assert.That(later.PrimaryPressed || later.PrimaryReleased || later.Tapped, Is.False, "a lift counts once");
            Assert.That(later.HasPointer, Is.False);
        }

        [Test]
        public void ALiftAlreadyThereAtTheFirstPollIsNoTap()
        {
            QuickTap(1, new Vector2(400f, 300f)); // e.g. the tap that opened Build
            var first = input.Poll();
            Assert.That(first.PrimaryPressed || first.PrimaryReleased || first.Tapped, Is.False);
            Assert.That(first.HasPointer, Is.False);
        }

        [Test]
        public void ALiftDuringAPauseInPollingIsNoTap()
        {
            input.Poll();
            now += 1f; // build mode closed for a second
            QuickTap(1, new Vector2(400f, 300f));
            var f = input.Poll();
            Assert.That(f.PrimaryPressed || f.PrimaryReleased || f.Tapped, Is.False);

            now += 0.02f;
            QuickTap(2, new Vector2(420f, 300f));
            Assert.That(input.Poll().Tapped, Is.True, "a tap while polling still counts");
        }

        [Test]
        public void ALiftCountsOnceThoughTheFingerStaysEnded()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryReleased, Is.True);
            for (int i = 0; i < 3; i++)
            {
                InputSystem.Update();
                var f = input.Poll();
                Assert.That(f.PrimaryPressed || f.PrimaryReleased || f.Tapped, Is.False, $"poll {i}");
            }
        }

        [Test]
        public void ATapWithinOneFrameAfterAnotherLiftIsStillATap()
        {
            // Android gives the first finger the same touch id every time, and a new touch takes the slot the last
            // lift left: if it lands and lifts within one frame, the slot shows the same id lifted again.
            var at = new Vector2(400f, 300f);
            double t0 = InputState.currentTime;
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Began, position = at, pressure = 1f }, t0);
            InputSystem.Update();
            input.Poll();
            now += 0.1f;
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Ended, position = at }, t0 + 0.1);
            InputSystem.Update();
            Assert.That(input.Poll().Tapped, Is.True, "the first tap");
            for (int i = 0; i < 10; i++) { now += 0.02f; input.Poll(); } // polled every frame; the slot still shows touch 1 lifted

            now += 0.02f;
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Began, position = at, pressure = 1f }, t0 + 0.6);
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Ended, position = at }, t0 + 0.65);
            InputSystem.Update();
            var second = input.Poll();
            Assert.That(second.PrimaryPressed, Is.True, "the second tap is a new touch, though its id is the same");
            Assert.That(second.Tapped, Is.True, "and a tap");
            Assert.That(input.Poll().Tapped, Is.False, "counted once");
        }

        [Test]
        public void AQuickTapWhileAnotherFingerIsDownIsNotTheBuildFinger()
        {
            Touch(1, TouchPhase.Began, new Vector2(100f, 100f));
            input.Poll();
            QuickTap(2, new Vector2(400f, 300f));
            var f = input.Poll();
            Assert.That(f.PrimaryReleased, Is.False);
            Assert.That(f.Tapped, Is.False);
            Assert.That(f.PrimaryHeld, Is.True, "the first finger is still the build finger");
        }

        [Test]
        public void ADragOrALongPressIsNoTap()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Moved, new Vector2(460f, 300f));
            input.Poll();
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(460f, 300f));
            var up = input.Poll();
            Assert.That(up.PrimaryReleased, Is.True);
            Assert.That(up.Tapped, Is.False);

            Touch(2, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            now += 0.6f;
            Touch(2, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().Tapped, Is.False);
        }

        [Test]
        public void ASecondFingerCancelsTheBuildFingersGestureAndLetsGoOfIt()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Moved, new Vector2(420f, 300f));
            Assert.That(input.Poll().Cancel, Is.False, "one finger alone cancels nothing");
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            var f = input.Poll();
            Assert.That(f.Cancel, Is.True, "the second finger cancels");
            Assert.That(f.Touch, Is.True);
            Assert.That(f.PrimaryPressed, Is.False, "the second finger is not a new build finger");
            Assert.That(f.PrimaryHeld, Is.False, "and the first is let go");
            Assert.That(f.PrimaryReleased, Is.False, "without a release, which would commit");
            Assert.That(f.Pointer, Is.EqualTo(new Vector2(420f, 300f)));

            Touch(1, TouchPhase.Moved, new Vector2(440f, 300f));
            var after = input.Poll();
            Assert.That(after.Touch, Is.False, "the first finger no longer drives the tools");
            Assert.That(after.Cancel, Is.False, "the cancel is reported once");
            now += 0.1f;
            Touch(2, TouchPhase.Ended, new Vector2(900f, 300f));
            Assert.That(input.Poll().PrimaryReleased, Is.False);
            Touch(1, TouchPhase.Ended, new Vector2(440f, 300f));
            var up = input.Poll();
            Assert.That(up.PrimaryReleased, Is.False, "its lifting is not reported");
            Assert.That(up.Tapped, Is.False, "two fingers are a pinch, never a tap");

            Touch(3, TouchPhase.Began, new Vector2(600f, 300f));
            var next = input.Poll();
            Assert.That(next.PrimaryPressed, Is.True, "with every finger up, the next lone finger is the build finger again");
            Assert.That(next.Cancel, Is.False);
        }

        // The joystick's zone in these tests: the left 300 pixels.
        void RestOnTheLeft(bool gesture = false)
        {
            input.IsRestingZone = p => p.x < 300f;
            input.IsGestureActive = () => gesture;
        }

        [Test]
        public void AThumbRestingOnTheJoystickLetsTheOtherHandsFingerDrive()
        {
            // The A54, December 12: with the left thumb held on the joystick, a handle drag did nothing.
            RestOnTheLeft();
            Touch(1, TouchPhase.Began, new Vector2(100f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.True, "alone, the thumb is the build finger (it may tap an object there)");
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            var f = input.Poll();
            Assert.That(f.PrimaryPressed, Is.True, "the other finger takes over: it can grab a handle");
            Assert.That(f.Cancel, Is.False, "nothing was under way to cancel");
            Assert.That(f.Pointer, Is.EqualTo(new Vector2(900f, 300f)));

            Touch(2, TouchPhase.Moved, new Vector2(950f, 320f));
            var move = input.Poll();
            Assert.That(move.PrimaryHeld, Is.True);
            Assert.That(move.Pointer, Is.EqualTo(new Vector2(950f, 320f)), "and drives the pointer");
            now += 0.5f;
            Touch(2, TouchPhase.Ended, new Vector2(950f, 320f));
            Assert.That(input.Poll().PrimaryReleased, Is.True, "its lifting commits");

            Touch(3, TouchPhase.Began, new Vector2(700f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.True, "with the thumb still resting, the next finger drives too");
            now += 0.1f;
            Touch(3, TouchPhase.Ended, new Vector2(700f, 300f));
            Assert.That(input.Poll().Tapped, Is.True, "and taps");

            Touch(1, TouchPhase.Ended, new Vector2(100f, 300f));
            var up = input.Poll();
            Assert.That(up.PrimaryReleased, Is.False, "the thumb's lifting is not reported");
            Assert.That(up.Tapped, Is.False);
        }

        [Test]
        public void DuringAGestureAnyOtherFingerStillCancels()
        {
            RestOnTheLeft(gesture: true);
            Touch(1, TouchPhase.Began, new Vector2(100f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            var f = input.Poll();
            Assert.That(f.Cancel, Is.True, "the thumb was dragging a handle in its zone: a second finger cancels it");
            Assert.That(f.PrimaryPressed, Is.False);
        }

        [Test]
        public void AThumbLandingOnTheJoystickDuringADragCancelsIt()
        {
            RestOnTheLeft(gesture: true);
            Touch(1, TouchPhase.Began, new Vector2(900f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(100f, 300f));
            var f = input.Poll();
            Assert.That(f.Cancel, Is.True, "a second finger landing during a drag cancels it, as in SPEC_ANDROID 5");
            Assert.That(f.PrimaryPressed, Is.False);
        }

        [Test]
        public void AFingerThatLandsWhileAnotherIsDownNeverBecomesTheBuildFinger()
        {
            Touch(1, TouchPhase.Began, new Vector2(300f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Ended, new Vector2(300f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Moved, new Vector2(950f, 300f));
            var f = input.Poll();
            Assert.That(f.Touch, Is.False);
            Assert.That(f.PrimaryHeld, Is.False);
        }

        [Test]
        public void AFingerMissedLiftingIsCancelledAndTheNextFingerBuilds()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Moved, new Vector2(420f, 300f));
            input.Poll();
            // The app loses the screen with the finger down: the device cancels the touch while nothing polls,
            // and the first touch after the app comes back takes its slot, so finger 1 is never seen lifting.
            InputSystem.ResetDevice(screen);
            now += 5f;
            Touch(2, TouchPhase.Began, new Vector2(600f, 300f));
            var back = input.Poll();
            Assert.That(back.Cancel, Is.True, "the lost finger's gesture is cancelled, not committed");
            Assert.That(back.PrimaryReleased, Is.False);
            Assert.That(back.PrimaryPressed, Is.True, "and the new finger is the build finger");
            now += 0.1f;
            Touch(2, TouchPhase.Ended, new Vector2(600f, 300f));
            Assert.That(input.Poll().Tapped, Is.True, "its tap counts");

            now += 1f;
            Touch(3, TouchPhase.Began, new Vector2(500f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.True, "and so does every later finger");
        }

        [Test]
        public void AMissedFingerThatWasNotTheBuildFingerIsDroppedQuietly()
        {
            Touch(1, TouchPhase.Began, new Vector2(300f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            Assert.That(input.Poll().Cancel, Is.True, "finger 2 cancels finger 1's gesture");
            now += 0.1f;
            Touch(2, TouchPhase.Ended, new Vector2(900f, 300f));
            input.Poll();
            // Finger 1, still down but driving nothing now, is missed lifting as the app loses the screen.
            InputSystem.ResetDevice(screen);
            now += 5f;
            Touch(3, TouchPhase.Began, new Vector2(600f, 300f));
            var back = input.Poll();
            Assert.That(back.Cancel, Is.False, "finger 1 drove nothing, so nothing is cancelled again");
            Assert.That(back.PrimaryPressed, Is.True, "and finger 1 no longer blocks the next one");
        }

        [Test]
        public void ATouchTheSystemCancelsCancelsTheGestureInsteadOfCommittingIt()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Moved, new Vector2(450f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Canceled, new Vector2(450f, 300f));
            var f = input.Poll();
            Assert.That(f.Cancel, Is.True, "Home or a call put the gesture back");
            Assert.That(f.PrimaryReleased, Is.False, "rather than committing it as a lift would");
            Assert.That(f.PrimaryHeld, Is.False);
            Assert.That(f.Tapped, Is.False);

            now += 1f;
            Touch(2, TouchPhase.Began, new Vector2(600f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.True, "the next finger builds as usual");
        }
    }
}
