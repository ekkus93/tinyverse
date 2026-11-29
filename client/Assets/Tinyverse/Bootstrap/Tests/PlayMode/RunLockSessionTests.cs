using System.Collections;
using NUnit.Framework;
using Tinyverse.Avatars;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Caps Lock in a session (SPEC 16): it locks running on and off like a held Shift, the status bar says "Run"
    /// whenever running is on (standing still too), and the toggle does nothing while a text field (chat) has focus.
    /// </summary>
    public sealed class RunLockSessionTests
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

        LocalAvatar Me => h.Session.LocalAvatar;

        IEnumerator Chip(string text, string what) => Wait.For(() => h.UI.StatusBar.ModeText == text, 5f, what);

        [UnityTest]
        public IEnumerator CapsLock_ShowsRun_EvenStandingStill_AndAgainWalk()
        {
            yield return Chip("Walk", "Walk at first");
            h.Input.ToggleRunLock();
            yield return Chip("Run", "Run once the lock is on");
            Assert.IsTrue(Me.RunLocked);
            Assert.That(new Vector2(Me.CurrentPose.Velocity.x, Me.CurrentPose.Velocity.z).magnitude, Is.LessThan(0.01f), "standing still");
            yield return FakeSessionHarness.Frames(30);
            Assert.AreEqual("Run", h.UI.StatusBar.ModeText, "stays Run while standing");
            h.Input.ToggleRunLock();
            yield return Chip("Walk", "Walk once the lock is off");
            Assert.IsFalse(Me.RunLocked);
        }

        [UnityTest]
        public IEnumerator Shift_ShowsRun_WhileHeld()
        {
            yield return Chip("Walk", "Walk at first");
            h.Input.Run = true;
            yield return Chip("Run", "Run while Shift is held");
            h.Input.Run = false;
            yield return Chip("Walk", "Walk once Shift is let go");
        }

        [UnityTest]
        public IEnumerator CapsLock_InTheChatField_DoesNotToggle()
        {
            yield return Chip("Walk", "Walk at first");
            h.UI.OpenChat();
            yield return FakeSessionHarness.Frames(3);
            Assert.IsTrue(h.UI.IsTextInputFocused, "typing in chat");
            Assert.IsFalse(Me.InputEnabled);
            h.Input.ToggleRunLock();
            yield return FakeSessionHarness.Frames(10);
            Assert.IsFalse(Me.RunLocked, "Caps Lock while typing leaves the lock alone");
            Assert.AreEqual("Walk", h.UI.StatusBar.ModeText);
            Assert.AreEqual("blur", h.UI.HandleEscape());
            yield return FakeSessionHarness.Frames(3);
            Assert.IsTrue(Me.InputEnabled);
            h.Input.ToggleRunLock();
            yield return Chip("Run", "the toggle works again after typing");
        }
    }
}
