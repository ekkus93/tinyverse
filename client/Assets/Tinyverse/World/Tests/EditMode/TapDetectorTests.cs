using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>SPEC_ANDROID 4.2: a tap is down and up within 0.3 s and 10 dp.</summary>
    public class TapDetectorTests
    {
        TapDetector taps;

        [SetUp]
        public void SetUp() => taps = new TapDetector { DpScale = 1f };

        [Test]
        public void AQuickStillTouchIsATap()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            Assert.That(taps.FingerUp(1, new Vector2(100f, 100f), 5.1f), Is.True);
        }

        [Test]
        public void ALongTouchIsNot()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            Assert.That(taps.FingerUp(1, new Vector2(100f, 100f), 5.31f), Is.False);
        }

        [Test]
        public void TheLimitsAreInclusive()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            Assert.That(taps.FingerUp(1, new Vector2(110f, 100f), 5.25f), Is.True, "10 dp, within the time");
        }

        [Test]
        public void ADragIsNotATapEvenIfItComesBack()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            taps.FingerMove(1, new Vector2(160f, 100f));
            taps.FingerMove(1, new Vector2(100f, 100f));
            Assert.That(taps.FingerUp(1, new Vector2(100f, 100f), 5.1f), Is.False);
        }

        [Test]
        public void ElevenDpIsADragOnADenseScreen()
        {
            taps.DpScale = 2.5f;
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            Assert.That(taps.FingerUp(1, new Vector2(100f + 24f, 100f), 5.1f), Is.True, "9.6 dp");
            taps.FingerDown(2, new Vector2(100f, 100f), 6f);
            Assert.That(taps.FingerUp(2, new Vector2(100f + 26f, 100f), 6.1f), Is.False, "10.4 dp");
        }

        [Test]
        public void TwoFingersAreNeverATap()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            taps.FingerDown(2, new Vector2(300f, 100f), 5.05f);
            Assert.That(taps.FingerUp(2, new Vector2(300f, 100f), 5.1f), Is.False);
            Assert.That(taps.FingerUp(1, new Vector2(100f, 100f), 5.1f), Is.False);
        }

        [Test]
        public void AFingerAfterThePinchTapsAgain()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            taps.FingerDown(2, new Vector2(300f, 100f), 5.05f);
            taps.FingerUp(2, new Vector2(300f, 100f), 5.1f);
            taps.FingerUp(1, new Vector2(100f, 100f), 5.1f);
            taps.FingerDown(3, new Vector2(50f, 50f), 6f);
            Assert.That(taps.FingerUp(3, new Vector2(50f, 50f), 6.05f), Is.True);
        }

        [Test]
        public void AnUnknownFingerIsNotATap()
        {
            Assert.That(taps.FingerUp(9, Vector2.zero, 1f), Is.False);
        }

        [Test]
        public void ACancelledTouchIsNotATap()
        {
            taps.FingerDown(1, new Vector2(100f, 100f), 5f);
            taps.Cancel(1);
            Assert.That(taps.FingerUp(1, new Vector2(100f, 100f), 5.1f), Is.False);
        }
    }
}
