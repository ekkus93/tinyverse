using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A tap on a simulated touchscreen does what a left click does for <see cref="TouchController"/> (SPEC_ANDROID 4.2);
    /// the mouse is unchanged. These live here because this test assembly can see the Input System.
    /// </summary>
    public class TouchscreenTapTests
    {
        Touchscreen screen;
        InputSystemTouchInput input;
        float now;

        [SetUp]
        public void SetUp()
        {
            screen = InputSystem.AddDevice<Touchscreen>();
            now = 10f;
            input = new InputSystemTouchInput { Device = screen, Clock = () => now, DpScaleOverride = 1f };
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
        public void ATapIsAClickAtTheFingersPosition()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            var down = input.Poll();
            Assert.That(down.PrimaryPressed, Is.False, "not on touch down");
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(402f, 301f));
            var up = input.Poll();
            Assert.That(up.PrimaryPressed, Is.True);
            Assert.That(up.HasPointer, Is.True);
            Assert.That(up.Pointer, Is.EqualTo(new Vector2(402f, 301f)));
            Assert.That(input.Poll().PrimaryPressed, Is.False, "once");
        }

        [Test]
        public void AQuickTapWithinOneUpdateIsAClickOnce()
        {
            input.Poll();
            now += 0.02f;
            // Landed and lifted within one input update: the poll sees the touch only as Ended.
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Began, position = new Vector2(400f, 300f), pressure = 1f });
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = TouchPhase.Ended, position = new Vector2(401f, 300f), pressure = 0f });
            InputSystem.Update();
            var up = input.Poll();
            Assert.That(up.PrimaryPressed, Is.True, "a click");
            Assert.That(up.Pointer, Is.EqualTo(new Vector2(401f, 300f)));
            Assert.That(input.Poll().PrimaryPressed, Is.False, "once");
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False, "still once after the next update");
        }

        void Queue(int id, TouchPhase phase, Vector2 position) =>
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = phase, position = position, pressure = phase == TouchPhase.Ended ? 0f : 1f });

        [TestCase(1, 2)]
        [TestCase(2, 1)]
        public void AFingerLiftedAfterASecondLandedInOneUpdateIsNotAClick(int first, int second)
        {
            input.Poll();
            now += 0.02f;
            Queue(first, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(second, TouchPhase.Began, new Vector2(900f, 300f));
            Queue(first, TouchPhase.Ended, new Vector2(400f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False, "overlapping contacts");
            now += 0.05f;
            Touch(second, TouchPhase.Ended, new Vector2(900f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False, "the second finger's lift is not a tap either");
        }

        [Test]
        public void TwoOverlappingQuickContactsInOneUpdateAreNotAClick()
        {
            input.Poll();
            now += 0.02f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(2, TouchPhase.Began, new Vector2(900f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Queue(2, TouchPhase.Ended, new Vector2(900f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void ASecondFingerLiftingFirstInOneUpdateIsNotAClick()
        {
            input.Poll();
            now += 0.02f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(2, TouchPhase.Began, new Vector2(900f, 300f));
            Queue(2, TouchPhase.Ended, new Vector2(900f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False);
            now += 0.05f;
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void ASeparateContactLandingAfterAQuickTapInTheSameUpdateIsStillAClick()
        {
            input.Poll();
            now += 0.02f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(401f, 300f));
            Queue(2, TouchPhase.Began, new Vector2(900f, 300f));
            InputSystem.Update();
            var f = input.Poll();
            Assert.That(f.PrimaryPressed, Is.True, "the first contact ended before the second began");
            Assert.That(f.Pointer, Is.EqualTo(new Vector2(401f, 300f)));
        }

        [Test]
        public void AQuickTapAfterAnEarlierOverlapIsStillAClick()
        {
            input.Poll();
            now += 0.02f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(2, TouchPhase.Began, new Vector2(900f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Queue(2, TouchPhase.Ended, new Vector2(900f, 300f));
            InputSystem.Update();
            input.Poll();
            now += 0.5f;
            input.Poll();
            now += 0.02f;
            Queue(3, TouchPhase.Began, new Vector2(500f, 300f));
            Queue(3, TouchPhase.Ended, new Vector2(500f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.True);
        }

        [Test]
        public void ACanceledContactBesideAFingerIsNotAClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Canceled, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void AnOutAndBackDragWithinOneUpdateIsNotAClick()
        {
            input.Poll();
            now += 0.05f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(1, TouchPhase.Moved, new Vector2(440f, 300f)); // 40 px out, beyond the 10 dp limit
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f)); // and back where it landed
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False, "the greatest excursion counts, not only the end");
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void AnOutAndBackDragAfterAPollWithinOneUpdateIsNotAClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            now += 0.05f;
            // (Two Moved events in a row would be merged by the Input System itself before the device sees the first.)
            Queue(1, TouchPhase.Moved, new Vector2(440f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void AnOutAndBackDragAcrossUpdatesIsNotAClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            Touch(1, TouchPhase.Moved, new Vector2(440f, 300f)); // no poll between: seen only as the later state
            Touch(1, TouchPhase.Moved, new Vector2(401f, 300f));
            now += 0.05f;
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void AWobbleWithinTheLimitInOneUpdateIsStillAClick()
        {
            input.Poll();
            now += 0.05f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(1, TouchPhase.Moved, new Vector2(406f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.True);
        }

        [Test]
        public void ADragThenASeparateQuickTapIsAClick()
        {
            input.Poll();
            now += 0.05f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(1, TouchPhase.Moved, new Vector2(440f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.False);
            now += 0.05f;
            Queue(1, TouchPhase.Began, new Vector2(400f, 300f));
            Queue(1, TouchPhase.Ended, new Vector2(400f, 300f));
            InputSystem.Update();
            Assert.That(input.Poll().PrimaryPressed, Is.True, "the earlier excursion does not carry over");
        }

        [Test]
        public void ASecondContactCanceledBesideAFingerLeavesNoClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Canceled, new Vector2(900f, 300f));
            input.Poll();
            now += 0.05f;
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False, "the first finger was overlapped");
        }

        [Test]
        public void ThereIsNoHoverBetweenTaps()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            Assert.That(input.Poll().HasPointer, Is.False, "a finger does not hover");
        }

        [Test]
        public void ADragIsNotAClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(1, TouchPhase.Moved, new Vector2(460f, 300f));
            input.Poll();
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(460f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void ALongPressIsNotAClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            now += 0.5f;
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void TwoFingersAreNotAClick()
        {
            Touch(1, TouchPhase.Began, new Vector2(400f, 300f));
            input.Poll();
            Touch(2, TouchPhase.Began, new Vector2(900f, 300f));
            input.Poll();
            now += 0.1f;
            Touch(2, TouchPhase.Ended, new Vector2(900f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
            Touch(1, TouchPhase.Ended, new Vector2(400f, 300f));
            Assert.That(input.Poll().PrimaryPressed, Is.False);
        }

        [Test]
        public void ATapOnUIIsGatedLikeAClick()
        {
            var gated = new GatedTouchInput(input, false, p => p.x > 1800f);
            Touch(1, TouchPhase.Began, new Vector2(1900f, 300f));
            gated.Poll();
            now += 0.1f;
            Touch(1, TouchPhase.Ended, new Vector2(1900f, 300f));
            var f = gated.Poll();
            Assert.That(f.PrimaryPressed, Is.False);
            Assert.That(f.HasPointer, Is.False);
        }

        [Test]
        public void TheMouseStillHoversAndNeverFakesAClick()
        {
            InputSystem.RemoveDevice(screen); // a phone with a mouse attached has both; the mouse path is what is under test
            input.Dispose();
            var mouse = InputSystem.AddDevice<Mouse>();
            input = new InputSystemTouchInput(); // its actions bind to the mouse
            try
            {
                InputSystem.QueueStateEvent(mouse, new MouseState { position = new Vector2(120f, 80f) }.WithButton(MouseButton.Left));
                InputSystem.Update();
                var f = input.Poll();
                Assert.That(f.HasPointer, Is.True);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = new Vector2(130f, 80f) });
                InputSystem.Update();
                f = input.Poll();
                Assert.That(f.HasPointer, Is.True, "hovering");
                Assert.That(f.PrimaryPressed, Is.False);
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
            }
        }
    }
}
