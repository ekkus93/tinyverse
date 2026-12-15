using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>Host screen bugs found by hand on December 15, 2026: the stop-hosting question, disabled toggles, the log.</summary>
    public class HostScreenFixTests : UITestBase
    {
        HostScreen H => UI.Host;

        [SetUp]
        public void ShowHost()
        {
            UI.ShowScreen(UIScreen.Host);
            H.SetDefaults(new HostSettings { WorldName = "Home", WorldFolder = "/w", DisplayName = "Ada", Port = 7878 });
        }

        // ---------------------------------------------------------------- confirm dialog

        [Test]
        public void StopHostingQuestion_EscapeAndCloseStayInTheWorld()
        {
            var log = new List<string>();
            void Ask() => UI.Confirm.Ask("Stop hosting too?", "M", "Stop hosting", () => log.Add("stop"), null,
                cancelText: "Stay", alternateText: "Keep running", onAlternate: () => log.Add("keep"));
            Ask();
            Assert.That(UI.HandleEscape(), Is.EqualTo("confirm"));
            Assert.That(UI.Confirm.IsVisible, Is.False);
            Ask();
            Click(UI.Confirm.CancelButton);
            Assert.That(log, Is.Empty, "Escape and Stay must neither leave nor stop");
            Ask();
            Click(UI.Confirm.AlternateButton);
            Ask();
            Click(UI.Confirm.ConfirmButton);
            Assert.That(log, Is.EqualTo(new[] { "keep", "stop" }));
        }

        // ---------------------------------------------------------------- toggles

        [UnityTest]
        public IEnumerator DisabledToggles_KeepTheirValueAndShowTheTick()
        {
            H.SetDefaults(new HostSettings { WorldName = "Home", WorldFolder = "/w", DisplayName = "Ada", Port = 7878, Internet = true });
            Assert.That(H.TlsToggle.value && H.InternetToggle.value, Is.True);
            H.SetState(HostState.Starting, null);
            H.SetState(HostState.Running, null);
            yield return null;
            yield return null;
            var tick = Resources.Load<Texture2D>("Tinyverse/UI/Icons/check");
            Assert.That(tick, Is.Not.Null, "tick image is loadable from Resources");
            foreach (var t in new[] { H.TlsToggle, H.InternetToggle })
            {
                Assert.That(t.enabledInHierarchy, Is.False, t.name + " is disabled while the world runs");
                Assert.That(t.value, Is.True, t.name + " keeps its value");
                var mark = t.Q(className: "unity-toggle__checkmark");
                Assert.That(mark.resolvedStyle.backgroundImage.texture, Is.SameAs(tick), t.name + " draws our tick when disabled and checked");
                Assert.That(mark.resolvedStyle.unityBackgroundImageTintColor.a, Is.GreaterThan(0.5f));
                t.SetEnabled(true);
            }
            yield return null;
            yield return null;
            foreach (var t in new[] { H.TlsToggle, H.InternetToggle })
            {
                var mark = t.Q(className: "unity-toggle__checkmark");
                Assert.That(mark.resolvedStyle.backgroundImage.texture, Is.SameAs(tick), t.name + " draws our tick when enabled and checked");
                t.SetValueWithoutNotify(false);
            }
            yield return null;
            yield return null;
            foreach (var t in new[] { H.TlsToggle, H.InternetToggle })
            {
                var mark = t.Q(className: "unity-toggle__checkmark");
                Assert.That(mark.resolvedStyle.backgroundImage.texture, Is.Null, t.name + " draws no tick when unchecked");
                t.SetValueWithoutNotify(true);
            }
            Assert.That(H.Settings.Internet && !H.Settings.Unencrypted, Is.True);
        }

        // ---------------------------------------------------------------- server log

        [UnityTest]
        public IEnumerator Log_KeepsReceivingLinesPastItsCapacity()
        {
            int next = 0;
            for (int burst = 0; burst < 6; burst++)
            {
                for (int i = 0; i < 300; i++) H.AppendLog("line " + (++next));
                yield return null;
                yield return null;
            }
            H.AppendLog("line " + (++next));
            Assert.That(next, Is.GreaterThan(HostScreen.MaxLogLines));
            Assert.That(H.LogLines.Count, Is.EqualTo(HostScreen.MaxLogLines));
            Assert.That(H.LogElementCount, Is.EqualTo(HostScreen.MaxLogLines));
            Assert.That(H.LogLines[H.LogLines.Count - 1], Is.EqualTo("line " + next));
            Assert.That(H.LogLines[0], Is.EqualTo("line " + (next - HostScreen.MaxLogLines + 1)));
            Assert.That(new HashSet<string>(H.LogLines).Count, Is.EqualTo(H.LogLines.Count), "no duplicates");
        }

        [UnityTest]
        public IEnumerator Log_FollowsTheNewestLineAfterABurst()
        {
            for (int i = 0; i < 20; i++) H.AppendLog("early " + i);
            yield return null;
            yield return null;
            for (int i = 0; i < 400; i++) H.AppendLog("burst " + i);
            yield return null;
            yield return null;
            yield return new WaitForSeconds(0.4f);
            H.AppendLog("after the burst");
            yield return null;
            yield return new WaitForSeconds(0.4f);
            Assert.That(H.LogStuckToBottom, Is.True, "a burst of lines is not the user scrolling away");
            Assert.That(H.LogScrollMax, Is.GreaterThan(0f));
            Assert.That(H.LogScrollOffset, Is.EqualTo(H.LogScrollMax).Within(8f), "the newest line is in view");
        }
    }
}
