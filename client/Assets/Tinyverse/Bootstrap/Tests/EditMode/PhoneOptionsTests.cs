using NUnit.Framework;
using Tinyverse.UI;
using UnityEngine;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The start-up options that fix the input mode, the density and the safe area.</summary>
    public class PhoneOptionsTests
    {
        [Test]
        public void NoOptionsLeavesThePhoneSettingsAlone()
        {
            var c = CommandLine.Parse(new string[0]);
            Assert.That(c.InputMode, Is.Null);
            Assert.That(c.UiDpi, Is.EqualTo(0f));
            Assert.That(c.UiSafeArea, Is.Null);
        }

        [Test]
        public void ParsesInputModeDpiAndSafeArea()
        {
            var c = CommandLine.Parse(new[] { "--input-mode", "touch", "--ui-dpi=400", "--ui-safe-area", "90,0,60,30" });
            Assert.That(c.Errors, Is.Empty);
            Assert.That(c.InputMode, Is.EqualTo(UIInputMode.Touchscreen));
            Assert.That(c.UiDpi, Is.EqualTo(400f));
            Assert.That(c.UiSafeArea, Is.EqualTo(new Vector4(90, 0, 60, 30)));
            Assert.That(CommandLine.Parse(new[] { "--input-mode", "desktop" }).InputMode, Is.EqualTo(UIInputMode.Desktop));
        }

        [Test]
        public void BadValuesAreReportedAndIgnored()
        {
            var c = CommandLine.Parse(new[] { "--input-mode", "pen", "--ui-dpi", "9", "--ui-safe-area", "1,2,3" });
            Assert.That(c.Errors.Count, Is.EqualTo(3));
            Assert.That(c.InputMode, Is.Null);
            Assert.That(c.UiDpi, Is.EqualTo(0f));
            Assert.That(c.UiSafeArea, Is.Null);
        }
    }
}
