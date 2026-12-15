using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>The confirm dialog's labels and its optional middle choice, on a hand-built element tree.</summary>
    public class ConfirmDialogTests
    {
        static ConfirmDialog Make()
        {
            var root = new VisualElement();
            foreach (var n in new[] { "confirmTitle", "confirmMessage" }) root.Add(new Label { name = n });
            foreach (var n in new[] { "confirmCancel", "confirmAlternate", "confirmOk" }) root.Add(new Button { name = n });
            return new ConfirmDialog(root);
        }

        [Test]
        public void DefaultsAreUnchanged_CancelAndOkOnly()
        {
            var d = Make();
            var log = new List<string>();
            d.Ask("T", "M", null, () => log.Add("confirm"), () => log.Add("cancel"));
            Assert.That(d.CancelText, Is.EqualTo("Cancel"));
            Assert.That(d.ConfirmText, Is.EqualTo("OK"));
            Assert.That(d.HasAlternate, Is.False);
            d.Cancel();
            Assert.That(log, Is.EqualTo(new[] { "cancel" }));
            Assert.That(d.IsVisible, Is.False);
        }

        [Test]
        public void ThreeChoices_EachRunsOnlyItsOwnCallback()
        {
            foreach (var pick in new[] { "stay", "keep", "stop" })
            {
                var d = Make();
                var log = new List<string>();
                d.Ask("Stop hosting too?", "M", "Stop hosting", () => log.Add("stop"), () => log.Add("stay"),
                    cancelText: "Stay", alternateText: "Keep running", onAlternate: () => log.Add("keep"));
                Assert.That(d.CancelText, Is.EqualTo("Stay"));
                Assert.That(d.AlternateText, Is.EqualTo("Keep running"));
                Assert.That(d.ConfirmText, Is.EqualTo("Stop hosting"));
                Assert.That(d.HasAlternate, Is.True);
                if (pick == "stay") d.Cancel(); else if (pick == "keep") d.Alternate(); else d.Confirm();
                Assert.That(log, Is.EqualTo(new[] { pick }));
                Assert.That(d.IsVisible, Is.False);
                d.Cancel(); d.Alternate(); d.Confirm(); // answered already: nothing runs twice
                Assert.That(log.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Cancel_WithoutACallback_LeavesNothingRunning()
        {
            var d = Make();
            var ran = false;
            d.Ask("T", "M", "Go", () => ran = true, onCancel: null, cancelText: "Stay",
                alternateText: "Other", onAlternate: () => ran = true);
            d.Cancel(); // what Escape and a click outside do
            Assert.That(ran, Is.False);
            Assert.That(d.IsVisible, Is.False);
        }

        [Test]
        public void NextAsk_DropsTheAlternateOfTheLast()
        {
            var d = Make();
            d.Ask("T", "M", "Go", () => { }, alternateText: "Other", onAlternate: () => Assert.Fail("stale"));
            d.Cancel();
            d.Ask("T2", "M2", "Go", () => { });
            Assert.That(d.HasAlternate, Is.False);
            Assert.That(d.CancelText, Is.EqualTo("Cancel"));
            d.Alternate(); // hidden button: harmless
        }
    }
}
