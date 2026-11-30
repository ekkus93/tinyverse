using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>SPEC 20 glue that needs no session: the view cube setting, the drag units and the demo option.</summary>
    public sealed class ViewCubeGlueTests
    {
        [Test]
        public void TheViewCubeSetting_IsStored_AndShownByDefault()
        {
            Assert.IsFalse(UI.ClientSettings.Default.HideViewCube, "shown by default");
            string dir = Path.Combine(Path.GetTempPath(), "tv-viewcube-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SettingsStore(dir);
                Assert.IsFalse(store.Load().client.HideViewCube, "no file: shown");
                store.Current.client.HideViewCube = true;
                store.Save();
                Assert.IsTrue(new SettingsStore(dir).Load().client.HideViewCube, "hidden, after a restart");

                // A settings file from before the cube has no such field: the cube is shown.
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "{\"client\":{\"FieldOfView\":80.0,\"UIScale\":1.0}}");
                var old = new SettingsStore(dir).Load();
                Assert.IsFalse(old.client.HideViewCube);
                Assert.AreEqual(80f, old.client.FieldOfView);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Test]
        public void ADragOnTheCube_IsInScreenPixels_YUp()
        {
            Assert.AreEqual(new Vector2(20f, -8f), WorldSession.ViewCubeDragToScreen(new Vector2(10f, 4f), 2f));
            Assert.AreEqual(new Vector2(10f, -4f), WorldSession.ViewCubeDragToScreen(new Vector2(10f, 4f), 0f), "no scale yet: 1");
        }

        [Test]
        public void DemoCamera_IsAnOption()
        {
            Assert.IsTrue(CommandLine.Parse(new[] { "--demo-camera" }).DemoCamera);
            Assert.IsFalse(CommandLine.Parse(new string[0]).DemoCamera);
        }
    }
}
