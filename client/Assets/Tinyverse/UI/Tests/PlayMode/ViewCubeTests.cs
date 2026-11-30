using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>SPEC 20.2: the view cube in the HUD.</summary>
    public class ViewCubeTests : UITestBase
    {
        ViewCube Cube => UI.ViewCube;

        [UnitySetUp]
        public IEnumerator ShowHud()
        {
            UI.ShowScreen(UIScreen.Hud);
            yield return null;
            yield return null;
        }

        static int Face(string label)
        {
            for (int i = 0; i < ViewCubeGeometry.Faces.Length; i++)
                if (ViewCubeGeometry.Faces[i].Label == label) return i;
            return -1;
        }

        [Test]
        public void ShownByDefaultInTheTopRightCorner()
        {
            Assert.That(Shown(Cube.Root), Is.True);
            var r = Cube.Root.worldBound;
            var panel = UI.RootElement.worldBound;
            Assert.That(r.width, Is.GreaterThan(80f));
            Assert.That(r.xMax, Is.GreaterThan(panel.width - 40f), "at the right edge");
            Assert.That(r.yMin, Is.GreaterThanOrEqualTo(UI.StatusBar.MenuButton.worldBound.yMax), "below the HUD buttons");
            Assert.That(r.yMax, Is.LessThan(panel.height / 3f), "in the top corner");
        }

        [UnityTest]
        public IEnumerator TheCubeTurnsWithTheView()
        {
            Cube.SetView(0f, 15f);
            yield return null;
            var s = Cube.CubeElement.LabelBoxOf(Face("S"));
            var n = Cube.CubeElement.LabelBoxOf(Face("N"));
            Assert.That(s.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "looking north, S faces us");
            Assert.That(n.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "and N is behind");
            Cube.SetView(180f, 15f);
            yield return null;
            Assert.That(n.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(s.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(Cube.Yaw, Is.EqualTo(180f));
        }

        [Test]
        public void ClickingAFaceAsksToLookFromIt()
        {
            var got = new List<Vector3>();
            int drags = 0;
            Cube.DirectionClicked += d => got.Add(d);
            Cube.Dragged += _ => drags++;
            Cube.SetView(0f, 15f);
            var c = Cube.FaceCentre(Face("S"), out bool visible);
            Assert.That(visible, Is.True);
            Cube.PointerDownAt(c);
            Cube.PointerMoveTo(c + new Vector2(1f, 1f));
            Cube.PointerUpAt(c + new Vector2(1f, 1f));
            Assert.That(got, Is.EqualTo(new[] { Vector3.back }));
            Assert.That(drags, Is.EqualTo(0));
        }

        [Test]
        public void DraggingTheCubeOrbitsAndIsNotAClick()
        {
            int clicks = 0;
            var moved = Vector2.zero;
            Cube.DirectionClicked += _ => clicks++;
            Cube.Dragged += d => moved += d;
            Cube.SetView(0f, 15f);
            var c = Cube.FaceCentre(Face("S"), out _);
            Cube.PointerDownAt(c);
            Cube.PointerMoveTo(c + new Vector2(10f, 0f));
            Cube.PointerMoveTo(c + new Vector2(25f, -5f));
            Assert.That(Cube.IsDragging, Is.True);
            Cube.PointerUpAt(c + new Vector2(25f, -5f));
            Assert.That(moved, Is.EqualTo(new Vector2(25f, -5f)), "the whole movement, in panel pixels, y down");
            Assert.That(clicks, Is.EqualTo(0));
        }

        [Test]
        public void HoverHighlightsTheEdgeUnderThePointer()
        {
            Cube.SetView(0f, 15f);
            var s = Cube.FaceCentre(Face("S"), out _);
            var top = Cube.FaceCentre(Face("Top"), out _);
            // The middle of the edge S and Top share, nudged onto S.
            var edge = s + top - Cube.CubeElement.contentRect.center;
            Cube.PointerMoveTo(edge + (s - edge) * 0.1f);
            Assert.That(Cube.Hovered, Is.EqualTo(new Vector3(0f, 1f, -1f)));
            Cube.PointerMoveTo(new Vector2(-50f, -50f));
            Assert.That(Cube.Hovered, Is.Null);
        }

        [Test]
        public void InactiveWhileTypingOrInMenus()
        {
            int events = 0;
            Cube.DirectionClicked += _ => events++;
            Cube.Dragged += _ => events++;
            Cube.HomeClicked += () => events++;
            Cube.Interactive = false;
            var c = Cube.FaceCentre(Face("S"), out _);
            Cube.PointerDownAt(c);
            Cube.PointerMoveTo(c + new Vector2(30f, 0f));
            Cube.PointerUpAt(c + new Vector2(30f, 0f));
            Cube.PointerDownAt(c);
            Cube.PointerUpAt(c);
            Click(Cube.HomeButton);
            Assert.That(events, Is.EqualTo(0));
        }

        [Test]
        public void HomeAndZoomButtons()
        {
            int home = 0;
            var zoom = new List<string>();
            Cube.HomeClicked += () => home++;
            Cube.ZoomPressed += s => zoom.Add(s > 0 ? "in" : "out");
            Cube.ZoomReleased += () => zoom.Add("up");
            Click(Cube.HomeButton);
            Assert.That(home, Is.EqualTo(1));
            Cube.PressZoom(1);
            Assert.That(Cube.ZoomHeld, Is.EqualTo(1));
            Cube.ReleaseZoom();
            Cube.PressZoom(-1);
            Cube.PressZoom(1); // a second button while the first is held releases the first
            Cube.ReleaseZoom();
            Cube.ReleaseZoom();
            Assert.That(zoom, Is.EqualTo(new[] { "in", "up", "out", "up", "in", "up" }));
        }

        [Test]
        public void AZoomButtonActsOnPressAndRelease()
        {
            var zoom = new List<int>();
            Cube.ZoomPressed += s => zoom.Add(s);
            Cube.ZoomReleased += () => zoom.Add(0);
            var b = Cube.ZoomOutButton;
            var down = new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = b.worldBound.center };
            using (var e = PointerDownEvent.GetPooled(down))
            {
                e.target = b;
                b.SendEvent(e);
            }
            Assert.That(zoom, Is.EqualTo(new[] { -1 }), "zooms on the press");
            var up = new Event { type = EventType.MouseUp, button = 0, clickCount = 1, mousePosition = b.worldBound.center };
            using (var e = PointerUpEvent.GetPooled(up))
            {
                e.target = b;
                b.SendEvent(e);
            }
            Assert.That(zoom, Is.EqualTo(new[] { -1, 0 }));
        }

        [Test]
        public void ThePointerOverTheCubeIsOverTheUI()
        {
            var c = Cube.CubeElement.worldBound.center;
            float scale = UI.PanelSettings.scale;
            var screen = new Vector2(c.x * scale, Screen.height - c.y * scale);
            Assert.That(UI.IsPointerOverUIAt(screen), Is.True, "no world click, touch, sit or build under the cube");
            var home = Cube.HomeButton.worldBound.center;
            Assert.That(UI.IsPointerOverUIAt(new Vector2(home.x * scale, Screen.height - home.y * scale)), Is.True, "nor under its buttons");
        }

        [UnityTest]
        public IEnumerator MovesLeftOfTheBuildPanel()
        {
            UI.SetBuildMode(true);
            yield return null;
            yield return null;
            yield return null;
            var cube = Cube.Root.worldBound;
            var build = UI.Build.Root.worldBound;
            Assert.That(cube.xMax, Is.LessThanOrEqualTo(build.xMin), $"cube {cube} clear of the build panel {build}");
            UI.SetBuildMode(false);
            yield return null;
            yield return null;
            Assert.That(Cube.Root.worldBound.xMax, Is.GreaterThan(build.xMin), "back in the corner");
        }

        [UnityTest]
        public IEnumerator TheSettingHidesIt()
        {
            var got = new List<ClientSettings>();
            UI.Settings.SettingsChanged += s => got.Add(s);
            Assert.That(UI.Settings.ViewCubeToggle.value, Is.True, "shown by default");
            UI.Settings.ViewCubeToggle.value = false;
            Assert.That(got.Count, Is.EqualTo(1));
            Assert.That(got[0].HideViewCube, Is.True);
            var s2 = ClientSettings.Default;
            s2.HideViewCube = true;
            UI.Settings.SetSettings(s2);
            Assert.That(UI.Settings.ViewCubeToggle.value, Is.False);
            yield return null;
        }
    }
}
