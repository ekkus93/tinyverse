using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The windowed size fits the work area (found in M1: a 1366 by 768 window hid the chat box).</summary>
    public sealed class WindowFitTests
    {
        [Test]
        public void AWindow_FitsTheWorkArea_WithRoomForTheTitleBar()
        {
            // The M1 desktop: 1366 by 768 over RDP, a 27 px top panel, a 27 px title bar.
            var fit = WindowFit.Fit(WindowFit.Area(1366, 768, 1366, 741));
            Assert.AreEqual(new Vector2Int(1229, 666), fit);
            Assert.LessOrEqual(fit.y + 27 + 27, 768, "panel, title bar and window fit on the screen");
        }

        [Test]
        public void AnUnknownWorkArea_UsesTheDisplay()
        {
            Assert.AreEqual(new Vector2Int(1366, 768), WindowFit.Area(1366, 768, 0, 0));
            Assert.AreEqual(new Vector2Int(1366, 768), WindowFit.Area(1366, 768, 4000, 4000), "larger than the display: unknown");
            Assert.AreEqual(new Vector2Int(1229, 691), WindowFit.Fit(new Vector2Int(1366, 768)));
        }

        [Test]
        public void ASmallArea_KeepsAUsableWindow_ButNeverExceedsIt()
        {
            Assert.AreEqual(new Vector2Int(640, 400), WindowFit.Fit(new Vector2Int(700, 420)));
            Assert.AreEqual(new Vector2Int(600, 360), WindowFit.Fit(new Vector2Int(600, 360)), "never larger than the area");
        }

        [Test]
        public void TheFullScreenSize_IsTooBig_WhetherOrNotTheWorkAreaIsKnown()
        {
            Assert.IsTrue(WindowFit.TooBig(1366, 768, WindowFit.Area(1366, 768, 1366, 741)), "taller than the work area");
            Assert.IsTrue(WindowFit.TooBig(1366, 768, WindowFit.Area(1366, 768, 0, 0)), "fills the whole display");
        }

        [Test]
        public void AFittingSmallerOrMaximisedWindow_IsLeftAlone()
        {
            var known = WindowFit.Area(1366, 768, 1366, 741);
            var unknown = WindowFit.Area(1366, 768, 0, 0);
            Assert.IsFalse(WindowFit.TooBig(1229, 666, known), "the fitted size");
            Assert.IsFalse(WindowFit.TooBig(800, 600, known), "a smaller window the user chose");
            Assert.IsFalse(WindowFit.TooBig(1366, 712, known), "maximised under a panel and title bar");
            Assert.IsFalse(WindowFit.TooBig(1366, 712, unknown), "maximised, work area unknown");
        }
    }
}
