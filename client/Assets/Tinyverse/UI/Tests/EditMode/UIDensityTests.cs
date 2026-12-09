using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.UI.Tests
{
    /// <summary>The pure rules for fitting the UI to a phone (SPEC_ANDROID 6).</summary>
    public class UIDensityTests
    {
        [TestCase(160f, 1f)]
        [TestCase(280f, 1.75f)]
        [TestCase(400f, 2.5f)]
        [TestCase(480f, 3f)]
        [TestCase(1200f, 4f)]  // held at the top
        [TestCase(40f, 0.75f)] // and at the bottom
        public void DensityScaleIsDpiOver160(float dpi, float expected) =>
            Assert.That(UIDensity.DensityScale(dpi), Is.EqualTo(expected).Within(1e-4f));

        [TestCase(1366, 768)]
        [TestCase(1440, 810)]
        [TestCase(1920, 1080)]
        [TestCase(2560, 1440)]
        [TestCase(800, 500)]
        public void TheDesktopKeepsItsReferenceResolutionScale(int w, int h)
        {
            // Density off: whatever dpi Unity reports, the scale is the one the desktop always had.
            foreach (float dpi in new[] { 0f, 96f, 144f, 400f })
                foreach (float ui in new[] { 1f, 0.75f, 1.5f })
                    Assert.That(UIDensity.ComputeScale(w, h, dpi, ui, false), Is.EqualTo(UIRoot.ComputeScale(w, h, ui)), $"{w}x{h} dpi {dpi} ui {ui}");
            Assert.That(UIDensity.ComputeScale(1440, 810, 96f, 1f, false), Is.EqualTo(1f).Within(1e-5f), "the reference size is scale 1");
        }

        [Test]
        public void DensityScaleMakesOnePointOneDp()
        {
            // 2400x1080 at 400 dpi is 960x432 dp; at scale 2.5 the panel is 960x432 points.
            float s = UIDensity.ComputeScale(2400, 1080, 400f, 1f, true);
            Assert.That(s, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(2400 / s, Is.EqualTo(960f).Within(1e-3f));
            Assert.That(1080 / s, Is.EqualTo(432f).Within(1e-3f));
        }

        [Test]
        public void TheUsersUIScaleMultipliesTheDensityScale() =>
            Assert.That(UIDensity.ComputeScale(2400, 1080, 400f, 1.2f, true), Is.EqualTo(3f).Within(1e-5f));

        [Test]
        public void AnUnknownDpiFallsBackToTheDesktopScale()
        {
            Assert.That(UIDensity.ComputeScale(1600, 720, 0f, 1f, true), Is.EqualTo(UIRoot.ComputeScale(1600, 720, 1f)));
            Assert.That(UIDensity.ComputeScale(1600, 720, -1f, 1f, true), Is.EqualTo(UIRoot.ComputeScale(1600, 720, 1f)));
        }

        [TestCase(1080, 400f, true)]   // 432 dp: a phone held sideways
        [TestCase(720, 280f, true)]    // 411 dp
        [TestCase(1600, 560f, true)]   // 457 dp
        [TestCase(1600, 280f, false)]  // 914 dp: a tablet
        [TestCase(960, 160f, false)]   // 960 dp
        public void SheetsOnlyUnder600DpTall(int heightPx, float dpi, bool expected) =>
            Assert.That(UIDensity.UseSheets(true, heightPx, dpi), Is.EqualTo(expected));

        [Test]
        public void ADesktopNeverUsesSheets()
        {
            Assert.That(UIDensity.UseSheets(false, 400, 96f), Is.False);
            Assert.That(UIDensity.UseSheets(false, 300, 0f), Is.False);
            Assert.That(UIDensity.UseSheets(true, 300, 0f), Is.False, "an unknown dpi cannot say how tall the screen is");
        }

        [Test]
        public void TheBoundaryIs600Dp()
        {
            Assert.That(UIDensity.UseSheets(true, 599, 160f), Is.True);
            Assert.That(UIDensity.UseSheets(true, 600, 160f), Is.False);
        }

        [Test]
        public void InsetsAreTheSpaceTheSafeAreaLeaves()
        {
            // A 2400x1080 screen with a notch on the left (90 px), rounded corners right (60) and a gesture bar (30).
            var safe = new Rect(90, 30, 2400 - 90 - 60, 1080 - 30 - 20);
            var i = UIDensity.Insets(safe, 2400, 1080, 2.5f);
            Assert.That(i.Left, Is.EqualTo(36f).Within(1e-4f));
            Assert.That(i.Right, Is.EqualTo(24f).Within(1e-4f));
            Assert.That(i.Bottom, Is.EqualTo(12f).Within(1e-4f));
            Assert.That(i.Top, Is.EqualTo(8f).Within(1e-4f));
        }

        [Test]
        public void TheWholeScreenHasNoInsets()
        {
            Assert.That(UIDensity.Insets(new Rect(0, 0, 1920, 1080), 1920, 1080, 1f).IsNone, Is.True);
            Assert.That(UIDensity.Insets(new Rect(0, 0, 0, 0), 1920, 1080, 1f).IsNone, Is.True, "an empty area is unknown");
            Assert.That(UIDensity.Insets(new Rect(0, 0, 1920, 1080), 0, 0, 1f).IsNone, Is.True);
            Assert.That(UIDensity.Insets(new Rect(0, 0, 1920, 1080), 1920, 1080, 0f).IsNone, Is.True);
        }

        [Test]
        public void InsetsFromMarginsDivideByTheScale()
        {
            var i = UIDensity.InsetsFromMargins(new Vector4(100, 50, 100, 25), 2.5f);
            Assert.That(i, Is.EqualTo(new SafeInsets(40f, 20f, 40f, 10f)));
        }

        [Test]
        public void TheUiScaleSettingScalesThePhoneUiAsItIs()
        {
            Assert.That(UIDensity.ComputeScale(2400, 1080, 400f, 0.75f, true), Is.EqualTo(1.875f).Within(1e-5f));
            Assert.That(UIDensity.ComputeScale(2400, 1080, 400f, 1.5f, true), Is.EqualTo(3.75f).Within(1e-5f));
            Assert.That(UIDensity.ComputeScale(1440, 810, 0f, 0.75f, false), Is.EqualTo(UIRoot.ComputeScale(1440, 810, 0.75f)), "the desktop is unchanged");
        }

        [Test]
        public void TheCompensationClassFollowsTheSettingBelowOne()
        {
            Assert.That(UIDensity.TouchCompensationClass(0.75f), Is.EqualTo("tv-touch-s75"));
            Assert.That(UIDensity.TouchCompensationClass(0.8f), Is.EqualTo("tv-touch-s80"));
            Assert.That(UIDensity.TouchCompensationClass(0.85f), Is.EqualTo("tv-touch-s85"));
            Assert.That(UIDensity.TouchCompensationClass(0.9f), Is.EqualTo("tv-touch-s90"));
            Assert.That(UIDensity.TouchCompensationClass(0.95f), Is.EqualTo("tv-touch-s95"));
            Assert.That(UIDensity.TouchCompensationClass(0.77f), Is.EqualTo("tv-touch-s75"), "in between rounds down");
            Assert.That(UIDensity.TouchCompensationClass(1f), Is.Null);
            Assert.That(UIDensity.TouchCompensationClass(1.5f), Is.Null);
        }

        [Test]
        public void TheDpScaleIsTheDensityScaleOrUnknown()
        {
            Assert.That(UIDensity.DpScale(true, 420f), Is.EqualTo(2.625f).Within(1e-5f));
            Assert.That(UIDensity.DpScale(true, 160f), Is.EqualTo(1f));
            Assert.That(UIDensity.DpScale(false, 420f), Is.EqualTo(0f));
            Assert.That(UIDensity.DpScale(true, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void KeyboardTopIsWhereTheKeyboardStarts()
        {
            // 1080 px tall, keyboard covers 540 px, scale 2.5: it starts 216 points down.
            Assert.That(UIDensity.KeyboardTop(1080, 540f, 2.5f), Is.EqualTo(216f).Within(1e-4f));
            Assert.That(UIDensity.KeyboardTop(1080, 0f, 2.5f), Is.EqualTo(0f), "no keyboard");
            Assert.That(UIDensity.KeyboardTop(1080, 2000f, 2.5f), Is.EqualTo(0f), "never above the top");
        }

        [Test]
        public void AFieldBelowTheKeyboardIsLiftedClearOfIt()
        {
            // Field bottom at 400, keyboard top at 216, margin 8: up by 192.
            Assert.That(UIDensity.KeyboardLift(400f, 216f, 8f), Is.EqualTo(192f).Within(1e-4f));
        }

        [Test]
        public void AFieldAboveTheKeyboardStaysPut()
        {
            Assert.That(UIDensity.KeyboardLift(100f, 216f, 8f), Is.EqualTo(0f));
            Assert.That(UIDensity.KeyboardLift(208f, 216f, 8f), Is.EqualTo(0f), "exactly the margin above");
            Assert.That(UIDensity.KeyboardLift(400f, 0f), Is.EqualTo(0f), "no keyboard");
            Assert.That(UIDensity.KeyboardLift(float.NaN, 216f), Is.EqualTo(0f), "an unlaid-out field");
        }
    }
}
