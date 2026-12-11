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
        public void ASecondFingerIsNotTheBuildFingerAndSpoilsTheTap()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            var f = input.Poll();
            Assert.That(f.PrimaryPressed, Is.False);
            Assert.That(f.Pointer, Is.EqualTo(new Vector2(400f, 300f)), "still the first finger");
            now += 0.1f;
            Touch(2, TouchPhase.Ended, new Vector2(900f, 300f));
            Assert.That(input.Poll().PrimaryReleased, Is.False);
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            var up = input.Poll();
            Assert.That(up.PrimaryReleased, Is.True);
            Assert.That(up.Tapped, Is.False, "two fingers are a pinch, never a tap");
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
        public void ACancelledFingerReleasesWithoutATap()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Canceled, new Vector2(400f, 300f));
            var f = input.Poll();
            Assert.That(f.PrimaryReleased, Is.True);
            Assert.That(f.Tapped, Is.False);
        }
    }
}
