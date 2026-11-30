using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>
    /// Renders the build panel's Script section to PNGs for review. Runs only with a graphics device and
    /// <c>TV_SCREENSHOT_DIR</c> set (the normal batch runs use -nographics and skip it), for example:
    /// <c>TV_SCREENSHOT_DIR=$PWD/tmp/shots Unity -batchmode -projectPath client -runTests -testPlatform PlayMode -testFilter ScriptEditorScreenshots</c>.
    /// The UI draws into a 1280x720 render texture at the scale it would have in a 1280x720 window.
    /// </summary>
    public class ScriptEditorScreenshots : UITestBase
    {
        const int Width = 1280, Height = 720;
        string _dir;
        RenderTexture _rt;

        const string Door = @"-- A door: touch it to open, it closes itself after five seconds.
local open = false
local closed_at = self.position

local function set_open(value)
  open = value
  local p = closed_at
  if open then p = { p[1] + 1.0, p[2], p[3] } end
  self:set{ position = p, solid = not open }
end

function on_touch(who)
  set_open(not open)
  if open then timer(""close"", 5) end
end

function on_timer(name)
  if name == ""close"" then set_open(false) end
end
";

        [UnitySetUp]
        public IEnumerator Prepare()
        {
            _dir = System.Environment.GetEnvironmentVariable("TV_SCREENSHOT_DIR");
            if (string.IsNullOrEmpty(_dir) || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("needs a graphics device and TV_SCREENSHOT_DIR");
            Directory.CreateDirectory(_dir);
            _rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            _rt.Create();
            UI.PanelSettings.targetTexture = _rt;
            UI.PanelSettings.clearColor = true;
            UI.PanelSettings.colorClearValue = new Color(0.36f, 0.52f, 0.66f); // a hazy sky behind the panels
            UI.PanelSettings.scale = UIRoot.ComputeScale(Width, Height, 1f);
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            yield return null;
        }

        [TearDown]
        public void Release()
        {
            if (_rt != null)
            {
                if (UI != null) UI.PanelSettings.targetTexture = null;
                _rt.Release();
                Object.Destroy(_rt);
            }
        }

        static SelectedObjectInfo Obj(string name, string text) => new SelectedObjectInfo
        {
            Id = 12, Name = name, Shape = ShapeKind.Box, Position = new Vector3(2, 1, 6), Scale = new Vector3(1, 2, 0.1f),
            Color = new Color(0.55f, 0.35f, 0.2f), Material = MaterialKind.Matte, Solid = true, OwnerName = "you", Text = text,
        };

        IEnumerator Shot(string file, float scroll)
        {
            // Show the script section: scroll the panel's body down to it.
            yield return null;
            yield return null;
            var body = (ScrollView)UI.Build.Root.Q("buildTools");
            var section = UI.Build.Root.Q("scriptSection");
            if (!float.IsNaN(scroll)) body.scrollOffset = new Vector2(0, section.layout.y - scroll); // NaN: as the caller left it
            yield return null;
            yield return null;
            yield return null; // (WaitForEndOfFrame never fires in batch mode)
            var prev = RenderTexture.active;
            RenderTexture.active = _rt;
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            var path = Path.Combine(_dir, file);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.Destroy(tex);
            Debug.Log("[ScriptEditorScreenshots] wrote " + path);
        }

        [UnityTest]
        public IEnumerator Empty()
        {
            UI.Build.SetSelection(Obj("Button", ""));
            UI.Build.Script.ShowScript(12, "", ScriptState.None);
            yield return Shot("script-empty.png", 260f);
        }

        [UnityTest]
        public IEnumerator Running()
        {
            UI.Build.SetSelection(Obj("Front door", "Touch to open"));
            UI.Build.Script.ShowScript(12, Door, ScriptState.Running);
            UI.Build.Script.Code.Field.value = Door.Replace("five seconds", "5 s");
            yield return Shot("script-running-unsaved.png", 260f);
        }

        [UnityTest]
        public IEnumerator Failed()
        {
            UI.Build.SetSelection(Obj("Front door", ""));
            UI.Build.Script.SetWide(true);
            string broken = Door.Replace("set_open(not open)", "set_opn(not open)");
            UI.Build.Script.ShowScript(12, broken, ScriptState.Failed, "attempt to call a nil value (global 'set_opn')", 13);
            yield return null;
            UI.Build.Script.GoToErrorLine();
            yield return Shot("script-failed-wide.png", 40f);
        }

        /// <summary>The narrow panel (no script editor open wide) with the Solid / Locked / Seat row in view.</summary>
        [UnityTest]
        public IEnumerator NarrowFlags()
        {
            var o = Obj("A rather long name for the garden door", "Ring twice");
            o.Scripted = true;
            UI.Build.SetSelection(o);
            UI.Build.Script.ShowScript(12, Door, ScriptState.Running);
            UI.Build.Script.SetWide(false);
            yield return null;
            yield return null;
            var body = (ScrollView)UI.Build.Root.Q("buildTools");
            var row = UI.Build.Root.Q<Toggle>("inspectorSeat").parent;
            body.scrollOffset = new Vector2(0, row.worldBound.y - body.contentContainer.worldBound.y - 120f);
            yield return Shot("build-narrow-flags.png", float.NaN);
        }

        [UnityTest]
        public IEnumerator Help()
        {
            UI.Build.SetSelection(Obj("Sign", "Hello"));
            UI.Build.Script.ShowScript(12, "", ScriptState.None);
            UI.Build.Script.SetHelpOpen(true);
            yield return Shot("script-help.png", 40f);
        }
    }
}
