using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The frame-rate cap follows the platform and the battery saver (SPEC_ANDROID 10, review D4).</summary>
    public sealed class FrameRatePolicyTests
    {
        bool saving;
        List<int> applied;

        FrameRatePolicy Make(RuntimePlatform platform)
        {
            applied = new List<int>();
            return new FrameRatePolicy(platform, () => saving, fps => applied.Add(fps));
        }

        [SetUp]
        public void SetUp() => saving = false;

        [Test]
        public void TheDesktopKeepsItsCap_AndNeverAsksAboutTheBattery()
        {
            var p = new FrameRatePolicy(RuntimePlatform.LinuxPlayer, () => { Assert.Fail("not asked"); return true; }, _ => { });
            p.Check();
            Assert.That(p.Current, Is.EqualTo(120));
            p.Tick(100f);
            p.OnFocus(true);
        }

        [Test]
        public void APhoneStartsAtSixty_OrThirtyWithTheBatterySaverOn()
        {
            var p = Make(RuntimePlatform.Android);
            p.Check();
            Assert.That(applied, Is.EqualTo(new[] { 60 }));

            saving = true;
            var q = Make(RuntimePlatform.Android);
            q.Check();
            Assert.That(applied, Is.EqualTo(new[] { 30 }));
        }

        [Test]
        public void TurningTheSaverOnAndOffFromTheQuickSettingsChangesTheCapOnRegainingFocus()
        {
            var p = Make(RuntimePlatform.Android);
            p.Check();
            p.OnFocus(false);
            saving = true;
            p.OnFocus(true);
            Assert.That(p.Current, Is.EqualTo(30));
            p.OnFocus(false);
            saving = false;
            p.OnFocus(true);
            Assert.That(applied, Is.EqualTo(new[] { 60, 30, 60 }));
        }

        [Test]
        public void ASaverChangeWithoutAFocusChangeIsPickedUpWithinAFewSeconds()
        {
            var p = Make(RuntimePlatform.Android);
            p.Tick(0f);
            saving = true;
            p.Tick(1f);
            Assert.That(p.Current, Is.EqualTo(60), "not checked every frame");
            p.Tick(FrameRatePolicy.CheckEvery + 0.1f);
            Assert.That(p.Current, Is.EqualTo(30));
        }

        [Test]
        public void TheCapIsSetOnlyWhenItChanges()
        {
            var p = Make(RuntimePlatform.Android);
            p.Check();
            p.Check();
            p.OnFocus(true);
            p.Tick(0f);
            p.Tick(60f);
            Assert.That(applied, Is.EqualTo(new[] { 60 }));
        }
    }

    /// <summary>
    /// The Mobile quality level Android starts on (SPEC_ANDROID 10): render scale 0.8, 2x MSAA, one shadow cascade,
    /// soft shadows and ambient occlusion off. Read from the saved assets, so a change in the editor that undoes one
    /// fails here.
    /// </summary>
    public sealed class MobileQualityProfileTests
    {
        static string Settings(string file) => File.ReadAllText(Path.Combine(Application.dataPath, "Settings", file));

        static string Field(string yaml, string name)
        {
            var m = Regex.Match(yaml, @"^\s*" + name + @":\s*(.*)$", RegexOptions.Multiline);
            Assert.That(m.Success, name + " is in the asset");
            return m.Groups[1].Value.Trim();
        }

        [Test]
        public void TheMobilePipelineAssetHasTheSpecifiedSettings()
        {
            string asset = Settings("Mobile_RPAsset.asset");
            Assert.That(Field(asset, "m_RenderScale"), Is.EqualTo("0.8"));
            Assert.That(Field(asset, "m_MSAA"), Is.EqualTo("2"));
            Assert.That(Field(asset, "m_ShadowCascadeCount"), Is.EqualTo("1"));
            Assert.That(Field(asset, "m_SoftShadowsSupported"), Is.EqualTo("0"));
        }

        [Test]
        public void TheMobileRendererHasNoAmbientOcclusion()
        {
            Assert.That(Field(Settings("Mobile_Renderer.asset"), "m_RendererFeatures"), Is.EqualTo("[]"),
                "no renderer features, so no ambient occlusion");
        }

        [Test]
        public void AndroidStartsOnTheMobileLevel_WhichUsesTheMobileAsset()
        {
            string quality = File.ReadAllText(Path.Combine(Application.dataPath, "..", "ProjectSettings", "QualitySettings.asset"));
            int android = int.Parse(Regex.Match(quality, @"m_PerPlatformDefaultQuality:[\s\S]*?\n\s+Android: (\d+)").Groups[1].Value);
            var levels = Regex.Matches(quality, @"- serializedVersion: \d+\s*\n\s+name: (\w+)[\s\S]*?customRenderPipeline: \{fileID: \d+, guid: (\w+)");
            Assert.That(levels.Count, Is.GreaterThan(android));
            Assert.That(levels[android].Groups[1].Value, Is.EqualTo("Mobile"));
            string meta = Settings("Mobile_RPAsset.asset.meta");
            Assert.That(levels[android].Groups[2].Value, Is.EqualTo(Field(meta, "guid")), "the level uses Mobile_RPAsset");
        }
    }
}
