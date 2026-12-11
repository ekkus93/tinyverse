using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    public class BuildPanelTests : UITestBase
    {
        BuildPanel B => UI.Build;

        [SetUp]
        public void ShowBuild()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
        }

        static SelectedObjectInfo Sample => new SelectedObjectInfo
        {
            Id = 4242, Name = "Door", Shape = ShapeKind.Wedge, Position = new Vector3(1, 2, 3), Rotation = new Vector3(0, 90, 0),
            Scale = new Vector3(1, 2, 0.1f), Color = new Color(0.8f, 0.2f, 0.2f), Material = MaterialKind.Metal,
            Solid = true, Locked = false, OwnerName = "Ada",
        };

        [Test]
        public void TheMultiToggleReplacesShiftClick()
        {
            var got = new List<bool>();
            B.MultiSelectChanged += got.Add;
            Assert.That(B.MultiSelect, Is.False);
            Click(B.MultiButton);
            Assert.That(B.MultiSelect, Is.True);
            Assert.That(B.MultiButton.ClassListContains("tv-segment--active"), Is.True);
            Click(B.MultiButton);
            Assert.That(B.MultiSelect, Is.False);
            Assert.That(got, Is.EqualTo(new[] { true, false }));
            B.SetMultiSelect(true); // the glue shows it without raising
            Assert.That(got.Count, Is.EqualTo(2));
            Assert.That(B.MultiButton.ClassListContains("tv-segment--active"), Is.True);
        }

        [Test]
        public void TheQuickDuplicateAndDeleteButtonsActOnTheSelection()
        {
            int dup = 0, del = 0;
            B.DuplicateRequested += () => dup++;
            B.DeleteRequested += () => del++;
            Assert.That(B.QuickDuplicateButton.enabledSelf, Is.False, "nothing selected");
            Assert.That(B.QuickDeleteButton.enabledSelf, Is.False);
            Click(B.QuickDeleteButton);
            Assert.That(del, Is.EqualTo(0));

            B.SetSelection(Sample);
            Assert.That(B.QuickDuplicateButton.enabledSelf, Is.True);
            Assert.That(B.QuickDeleteButton.enabledSelf, Is.True);
            Click(B.QuickDuplicateButton);
            Click(B.QuickDeleteButton);
            Assert.That((dup, del), Is.EqualTo((1, 1)));

            B.SetSelection(Sample, editable: false);
            Assert.That(B.QuickDeleteButton.enabledSelf, Is.False, "read-only");
            B.SetSelection(Sample, canDuplicate: false);
            Assert.That(B.QuickDuplicateButton.enabledSelf, Is.False, "the creator forbids copies");
            B.ClearSelection();
            Assert.That(B.QuickDeleteButton.enabledSelf, Is.False);
        }

        [Test]
        public void APictureNameRaisesOnceAndClearingItRaisesNone()
        {
            var got = new List<string>();
            B.TextureChanged += got.Add;
            B.SetSelection(Sample);
            B.CommitTexture("starry");
            B.CommitTexture("starry");
            B.CommitTexture("  ");
            Assert.That(got, Is.EqualTo(new[] { "starry", "" }), "one change per real edit: the name, then none");
        }

        [Test]
        public void AnUploadStatusShowsItsTextAndErrorStyle()
        {
            B.SetUploadStatus("Uploaded starry.", error: false);
            Assert.That(B.UploadStatus, Is.EqualTo("Uploaded starry."));
            B.SetUploadStatus("visitors cannot upload images", error: true);
            var label = B.Root.Q<Label>("uploadStatus");
            Assert.That(label.ClassListContains("tv-error-text"), Is.True);
        }

        [Test]
        public void ShapePaletteRaisesEveryShape()
        {
            var got = new List<ShapeKind>();
            B.ShapeSelected += got.Add;
            foreach (ShapeKind s in System.Enum.GetValues(typeof(ShapeKind)))
            {
                Click(B.ShapeButton(s));
                Assert.That(B.Shape, Is.EqualTo(s));
                Assert.That(B.ShapeButton(s).ClassListContains("tv-tile--active"), Is.True);
            }
            Assert.That(got, Is.EqualTo(new[] { ShapeKind.Box, ShapeKind.Sphere, ShapeKind.Cylinder, ShapeKind.Cone, ShapeKind.Wedge, ShapeKind.Plane }));
            Assert.That(B.ShapeButton(ShapeKind.Box).ClassListContains("tv-tile--active"), Is.False);
        }

        [Test]
        public void ToolSelectorRaisesEveryTool()
        {
            var got = new List<BuildTool>();
            B.ToolSelected += got.Add;
            foreach (BuildTool t in System.Enum.GetValues(typeof(BuildTool))) Click(B.ToolButton(t));
            Assert.That(got, Is.EqualTo(new[] { BuildTool.Place, BuildTool.Select, BuildTool.Move, BuildTool.Rotate, BuildTool.Scale }));
            Assert.That(B.Tool, Is.EqualTo(BuildTool.Scale));
            B.SetTool(BuildTool.Select);
            Assert.That(got.Count, Is.EqualTo(5), "setters do not raise events");
        }

        [Test]
        public void SnapToggleAndStep()
        {
            var got = new List<(bool, float)>();
            B.SnapChanged += (e, s) => got.Add((e, s));
            B.SetSnap(true, 0.5f);
            Assert.That(got, Is.Empty);
            Change(B.SnapToggle, false);
            Assert.That(got[0], Is.EqualTo((false, 0.5f)));
            Change(B.SnapToggle, true);
            Change(B.SnapStepField, "0,25");
            PressKey(B.SnapStepField, KeyCode.Return);
            Assert.That(got[2], Is.EqualTo((true, 0.25f)));
            Assert.That(B.SnapStep, Is.EqualTo(0.25f));
            Assert.That(B.CommitSnapStep("nope"), Is.False);
            Assert.That(B.SnapStepField.value, Is.EqualTo("0.25"), "reverts");
            Assert.That(B.CommitSnapStep("-1"), Is.False);
            B.CommitSnapStep("100");
            Assert.That(B.SnapStep, Is.EqualTo(BuildPanel.MaxSnapStep), "clamped");
        }

        [Test]
        public void MaterialPickerRaisesEveryMaterial()
        {
            var got = new List<MaterialKind>();
            B.MaterialSelected += got.Add;
            foreach (MaterialKind m in System.Enum.GetValues(typeof(MaterialKind))) Click(B.MaterialButton(m));
            Assert.That(got, Is.EqualTo(new[] { MaterialKind.Matte, MaterialKind.Glossy, MaterialKind.Metal, MaterialKind.Glass, MaterialKind.Emissive }));
            Assert.That(B.MaterialButton(MaterialKind.Emissive).ClassListContains("tv-material--active"), Is.True);
        }

        [Test]
        public void ColourPickerRoundTrip()
        {
            var live = new List<Color>();
            var committed = new List<Color>();
            B.ColorChanged += live.Add;
            B.ColorCommitted += committed.Add;
            var picker = B.ColorPicker;

            picker.SetColor(new Color(1f, 0f, 0f));
            Assert.That(picker.HexText, Is.EqualTo("#FF0000"));
            Assert.That(live, Is.Empty, "SetColor is silent");

            picker.SetHue(1f / 3f);
            Assert.That(ColorMath.Approximately(picker.Color, Color.green), Is.True, picker.Color.ToString());
            Assert.That(picker.HexText, Is.EqualTo("#00FF00"));
            picker.SetSv(0.5f, 0.5f);
            Assert.That(ColorMath.Approximately(picker.Color, new Color(0.25f, 0.5f, 0.25f)), Is.True, picker.Color.ToString());
            Assert.That(live.Count, Is.EqualTo(2));
            Assert.That(committed, Is.Empty, "dragging is not committed");
            picker.Commit();
            Assert.That(committed.Count, Is.EqualTo(1));

            Change(picker.HexField, "#3366cc");
            PressKey(picker.HexField, KeyCode.Return);
            Assert.That(ColorMath.ToHex(B.Color), Is.EqualTo("#3366CC"));
            Assert.That(committed.Count, Is.EqualTo(2));
            var hsv = picker.Hsv;
            Assert.That(ColorMath.Approximately(ColorMath.HsvToRgb(hsv), B.Color), Is.True, "HSV state matches RGB");

            Assert.That(picker.SubmitHex("zzz"), Is.False);
            Assert.That(picker.HexText, Is.EqualTo("#3366CC"), "invalid hex reverts");
            Assert.That(committed.Count, Is.EqualTo(2));
        }

        [Test]
        public void GreyKeepsHue()
        {
            var picker = B.ColorPicker;
            picker.SetHue(0.6f);
            picker.SetColor(Color.gray);
            Assert.That(picker.Hsv.H, Is.EqualTo(0.6f).Within(1e-4f));
        }

        [Test]
        public void OpacityAndRecentColours()
        {
            var picker = B.ColorPicker;
            var committed = new List<Color>();
            B.ColorCommitted += committed.Add;
            picker.SetColor(Color.blue);
            Change(picker.AlphaSlider, 0.5f);
            Assert.That(B.Color.a, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(committed.Count, Is.EqualTo(1), "keyboard/programmatic slider change commits");
            picker.SubmitHex("#FFFF00");
            Assert.That(B.Color.a, Is.EqualTo(0.5f).Within(1e-4f), "RGB hex keeps opacity");
            Assert.That(picker.RecentColors.Count, Is.EqualTo(2));
            Assert.That(ColorMath.ToHex(picker.RecentColors[0]), Is.EqualTo("#FFFF00"), "newest first");

            for (int i = 0; i < ColorPicker.MaxRecent + 3; i++) picker.SubmitHex(ColorMath.ToHex(new Color(i / 20f, 0.3f, 0.3f)));
            Assert.That(picker.RecentColors.Count, Is.EqualTo(ColorPicker.MaxRecent));

            var target = picker.RecentColors[4];
            int before = committed.Count;
            var swatches = B.Root.Q("colorRecent").Query<Button>(className: "tv-swatch").ToList();
            Click(swatches[4]);
            Assert.That(ColorMath.Approximately(B.Color, target), Is.True);
            Assert.That(committed.Count, Is.EqualTo(before + 1));
            Assert.That(ColorMath.Approximately(picker.RecentColors[0], target), Is.True, "picked swatch moves to the front");
        }

        [Test]
        public void NothingSelectedThenSelection()
        {
            Assert.That(B.HasSelection, Is.False);
            Assert.That(B.NothingSelectedShown, Is.True);
            B.SetSelection(Sample);
            Assert.That(B.NothingSelectedShown, Is.False);
            Assert.That(B.NameField.value, Is.EqualTo("Door"));
            Assert.That(B.PositionFields.Field(1).value, Is.EqualTo("2"));
            Assert.That(B.RotationFields.Field(1).value, Is.EqualTo("90"));
            Assert.That(B.ScaleFields.Field(2).value, Is.EqualTo("0.1"));
            Assert.That(B.SolidToggle.value, Is.True);
            Assert.That(B.LockedToggle.value, Is.False);
            Assert.That(B.SeatToggle.value, Is.False);
            Assert.That(B.OwnerText, Is.EqualTo("Ada"));
            Assert.That(B.IdText, Is.EqualTo("#4242"));
            Assert.That(B.Shape, Is.EqualTo(ShapeKind.Wedge));
            Assert.That(B.Material, Is.EqualTo(MaterialKind.Metal));
            Assert.That(ColorMath.ToHex(B.Color), Is.EqualTo(ColorMath.ToHex(Sample.Color)));
            B.ClearSelection();
            Assert.That(B.HasSelection, Is.False);
            Assert.That(B.NothingSelectedShown, Is.True);
        }

        [Test]
        public void InspectorEditsRaiseEvents()
        {
            B.SetSelection(Sample);
            var names = new List<string>();
            var pos = new List<Vector3>();
            var rot = new List<Vector3>();
            var scl = new List<Vector3>();
            var solid = new List<bool>();
            var locked = new List<bool>();
            int dup = 0, del = 0;
            B.NameChanged += names.Add;
            B.PositionChanged += pos.Add;
            B.RotationChanged += rot.Add;
            B.ScaleChanged += scl.Add;
            B.SolidChanged += solid.Add;
            B.LockedChanged += locked.Add;
            B.DuplicateRequested += () => dup++;
            B.DeleteRequested += () => del++;

            Change(B.NameField, "Front door ");
            PressKey(B.NameField, KeyCode.Return);
            Assert.That(names, Is.EqualTo(new[] { "Front door" }));

            Change(B.PositionFields.Field(0), "4,5");
            PressKey(B.PositionFields.Field(0), KeyCode.Return);
            Assert.That(pos, Is.EqualTo(new[] { new Vector3(4.5f, 2, 3) }));

            Change(B.RotationFields.Field(1), "270");
            PressKey(B.RotationFields.Field(1), KeyCode.Return);
            Assert.That(rot[0].y, Is.EqualTo(-90f).Within(1e-3f), "wrapped to -180..180");

            Change(B.ScaleFields.Field(0), "0");
            PressKey(B.ScaleFields.Field(0), KeyCode.Return);
            Assert.That(scl[0].x, Is.EqualTo(BuildPanel.MinScale), "scale clamped to 0.01");
            Assert.That(B.ScaleFields.Field(0).value, Is.EqualTo("0.01"));

            PressKey(B.PositionFields.Field(2), KeyCode.UpArrow);
            Assert.That(pos[1].z, Is.EqualTo(3.1f).Within(1e-4f), "arrow nudges");

            Change(B.SolidToggle, false);
            Change(B.LockedToggle, true);
            Assert.That(solid, Is.EqualTo(new[] { false }));
            Assert.That(locked, Is.EqualTo(new[] { true }));
            Assert.That(B.Selection.Locked, Is.True);

            Click(B.DuplicateButton);
            Click(B.DeleteButton);
            Assert.That(dup, Is.EqualTo(1));
            Assert.That(del, Is.EqualTo(1));
        }

        [Test]
        public void TheSeatCheckboxSitsNextToSolidAndLocked()
        {
            var seated = Sample;
            seated.Seat = true;
            B.SetSelection(seated);
            Assert.That(B.SeatToggle.value, Is.True, "shows the selected object's flag");
            Assert.That(B.SeatToggle.text, Is.EqualTo("Seat"));
            Assert.That(B.SeatToggle.parent, Is.SameAs(B.SolidToggle.parent), "in the row with Solid and Locked");
            Assert.That(B.SeatToggle.enabledSelf, Is.True);

            var seat = new List<bool>();
            var solid = new List<bool>();
            B.SeatChanged += seat.Add;
            B.SolidChanged += solid.Add;
            Change(B.SeatToggle, false);
            Assert.That(seat, Is.EqualTo(new[] { false }));
            Assert.That(solid, Is.Empty);
            Assert.That(B.Selection.Seat, Is.False);
            Change(B.SeatToggle, true);
            Assert.That(seat, Is.EqualTo(new[] { false, true }));

            // Showing another object sets the box without raising anything.
            B.SetSelection(Sample);
            Assert.That(B.SeatToggle.value, Is.False);
            Assert.That(seat.Count, Is.EqualTo(2));
        }

        [Test]
        public void TheWaterCheckboxSitsBesideSeat()
        {
            var pond = Sample;
            pond.Water = true;
            B.SetSelection(pond);
            Assert.That(B.WaterToggle.value, Is.True, "shows the selected object's flag");
            Assert.That(B.WaterToggle.text, Is.EqualTo("Water"));
            Assert.That(B.WaterToggle.parent, Is.SameAs(B.SeatToggle.parent), "in the row with Seat");
            Assert.That(B.WaterToggle.parent.IndexOf(B.WaterToggle), Is.EqualTo(B.SeatToggle.parent.IndexOf(B.SeatToggle) + 1), "right after Seat");
            Assert.That(B.WaterToggle.enabledSelf, Is.True);

            var water = new List<bool>();
            var seat = new List<bool>();
            B.WaterChanged += water.Add;
            B.SeatChanged += seat.Add;
            Change(B.WaterToggle, false);
            Assert.That(water, Is.EqualTo(new[] { false }));
            Assert.That(seat, Is.Empty);
            Assert.That(B.Selection.Water, Is.False);
            Change(B.WaterToggle, true);
            Assert.That(water, Is.EqualTo(new[] { false, true }));

            // Showing another object sets the box without raising anything.
            B.SetSelection(Sample);
            Assert.That(B.WaterToggle.value, Is.False);
            Assert.That(water.Count, Is.EqualTo(2));
        }

        [Test]
        public void TheScriptTabSaysWhatTheScriptDoes()
        {
            Assert.That(B.ScriptTabButton.enabledSelf, Is.False, "nothing selected: no script to show");
            var door = Sample;
            door.Scripted = true;
            B.SetSelection(door);
            Assert.That(B.ScriptTabButton.enabledSelf, Is.True);
            Assert.That(B.ScriptTabStatus, Is.EqualTo("Script"), "loading");
            B.Script.ShowScript(door.Id, "function on_touch(who) end", ScriptState.Running);
            Assert.That(B.ScriptTabStatus, Is.EqualTo("Script running"));
            Assert.That(B.ScriptTabButton.tooltip, Is.EqualTo("Script running"));
            Assert.That(UIUtil.IsShown(B.ScriptTabDot), Is.True);
            Assert.That(B.ScriptTabDot.ClassListContains("tv-dot--running"), Is.True);
            B.Script.ShowScript(door.Id, "x =", ScriptState.Failed, "oops", 1);
            Assert.That(B.ScriptTabStatus, Is.EqualTo("Script error"));
            Assert.That(B.ScriptTabDot.ClassListContains("tv-dot--failed"), Is.True);

            // An object without a script: no dot, and the tooltip invites one.
            var box = Sample;
            box.Id = 7;
            B.SetSelection(box);
            B.Script.ShowScript(box.Id, "", ScriptState.None);
            Assert.That(B.ScriptTabStatus, Is.EqualTo("Add script"));
            Assert.That(UIUtil.IsShown(B.ScriptTabDot), Is.False);

            // Someone else's object: the tab still says whether it has a script.
            var theirs = door;
            theirs.Id = 8;
            B.SetSelection(theirs, editable: false);
            Assert.That(B.ScriptTabStatus, Is.EqualTo("Scripted"));

            B.ClearSelection();
            Assert.That(B.ScriptTabButton.enabledSelf, Is.False);
            B.SetSelection(door);
            B.SetBuildAllowed(false);
            Assert.That(UIUtil.IsShown(B.Root.Q("buildTabs")), Is.False, "no tabs while building is off");
        }

        [Test]
        public void EachTabShowsItsOwnPage()
        {
            bool Shown(string page) => UIUtil.IsShown(B.Root.Q(page));
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Build));
            Assert.That(Shown("buildPageBuild") && !Shown("buildPageObject") && !Shown("buildPageScript"), Is.True);
            Assert.That(B.BuildTabButton.ClassListContains("tv-segment--active"), Is.True);

            Click(B.ObjectTabButton);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Object));
            Assert.That(!Shown("buildPageBuild") && Shown("buildPageObject") && !Shown("buildPageScript"), Is.True);
            Assert.That(B.NothingSelectedShown, Is.True, "with nothing selected the Object page says how to select");
            Assert.That(B.ObjectTabButton.ClassListContains("tv-segment--active"), Is.True);
            Assert.That(B.BuildTabButton.ClassListContains("tv-segment--active"), Is.False);

            B.SetSelection(Sample);
            Click(B.ScriptTabButton);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Script));
            Assert.That(!Shown("buildPageBuild") && !Shown("buildPageObject") && Shown("buildPageScript"), Is.True);

            B.ClearSelection();
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Object), "no script page without an object");
            Click(B.BuildTabButton);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Build));
            B.ShowScriptEditor();
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Build), "nothing to show");
        }

        [Test]
        public void SelectingWithTheSelectToolShowsTheObject_PlacingAndTheGizmoToolsStayOnTheTools()
        {
            B.SetTool(BuildTool.Place);
            B.SetSelection(Sample);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Build), "a placed object is selected; the tools stay");
            B.ClearSelection();
            B.SetTool(BuildTool.Move);
            B.SetSelection(Sample);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Build), "Move acts through the gizmo");
            B.ClearSelection();

            B.SetTool(BuildTool.Select);
            B.SetSelection(Sample);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Object), "the Select tool shows what was picked");
            Click(B.BuildTabButton);
            B.SetSelection(Sample);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Build), "the same object again (an update) does not pull the page away");
            var other = Sample;
            other.Id = 99;
            B.SetSelection(other);
            Assert.That(B.Tab, Is.EqualTo(BuildTab.Object), "another object does");
        }

        [UnityTest]
        public System.Collections.IEnumerator TheScriptTabShowsTheScriptWithTheCaretIn()
        {
            var door = Sample;
            door.Scripted = true;
            B.SetSelection(door);
            B.Script.ShowScript(door.Id, "function on_touch(who) end", ScriptState.Running);
            B.Body.scrollOffset = new Vector2(0f, 200f);
            Click(B.ScriptTabButton);
            yield return null;
            yield return null;
            Assert.That(B.Body.scrollOffset.y, Is.EqualTo(0f), "the page starts at its top");
            var section = B.Root.Q("scriptSection");
            float top = section.worldBound.y - B.Body.contentViewport.worldBound.y;
            Assert.That(top, Is.LessThan(12f), "the script's header at the top of the view");
            Assert.That(B.Script.Code.Field.focusController?.focusedElement, Is.Not.Null, "and the code has the caret");

            Click(B.ObjectTabButton);
            yield return null;
            yield return null;
            var header = B.Root.Q(className: "tv-inspector__header");
            float headerTop = header.worldBound.y - B.Body.contentViewport.worldBound.y;
            Assert.That(headerTop, Is.InRange(-1f, 12f), "the Object page starts with the selection's header");
        }

        [UnityTest]
        public System.Collections.IEnumerator AtTheNarrowWidthTheFlagsAndTheTabsShowInFull()
        {
            var door = Sample;
            door.Name = "A rather long name for a door in the garden wall";
            door.Scripted = true;
            B.SetSelection(door);
            B.Script.ShowScript(door.Id, "", ScriptState.None);
            B.Script.SetWide(false);
            B.ShowTab(BuildTab.Object);
            yield return null;
            yield return null;
            var view = B.Body.contentViewport.worldBound;
            Assert.That(B.Root.worldBound.width, Is.LessThan(320f), "the narrow panel");
            foreach (var name in new[] { "inspectorSolid", "inspectorLocked", "inspectorSeat", "inspectorWater" })
            {
                var t = B.Root.Q<Toggle>(name);
                var b = t.worldBound;
                Assert.That(b.xMax, Is.LessThanOrEqualTo(view.xMax + 0.5f), $"{name} inside the panel");
                Assert.That(b.xMin, Is.GreaterThanOrEqualTo(view.xMin - 0.5f), name);
                var label = t.Q<Label>(className: "unity-toggle__text") ?? t.Q<Label>();
                Assert.That(label, Is.Not.Null, name);
                float need = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
                Assert.That(label.layout.width, Is.GreaterThanOrEqualTo(need - 0.5f), $"{name}: \"{label.text}\" not cut short");
                Assert.That(label.worldBound.xMax, Is.LessThanOrEqualTo(view.xMax + 0.5f), $"{name}: its text inside the panel");
            }
            var nameField = B.Root.Q<TextField>("inspectorName");
            Assert.That(nameField.worldBound.xMax, Is.LessThanOrEqualTo(B.Root.Q<TextField>("inspectorText").worldBound.xMax + 0.5f),
                "a long name does not widen its field past the others");
            Assert.That(B.Root.Q<Toggle>("inspectorSeat").worldBound.y, Is.EqualTo(B.Root.Q<Toggle>("inspectorSolid").worldBound.y).Within(1f),
                "all four on one line");
            Assert.That(B.Root.Q<Toggle>("inspectorWater").worldBound.y, Is.EqualTo(B.Root.Q<Toggle>("inspectorSolid").worldBound.y).Within(1f),
                $"Water too (row {B.Root.Q<Toggle>("inspectorWater").parent.layout.width:0.0} wide; toggles " +
                string.Join(", ", new[] { "inspectorSolid", "inspectorLocked", "inspectorSeat", "inspectorWater" }.Select(n =>
                    { var t = B.Root.Q<Toggle>(n); return $"{t.layout.width:0.0}+{t.resolvedStyle.marginLeft:0}/{t.resolvedStyle.marginRight:0}"; })) + ")");
            // The tabs: all three, and the undo, redo and close buttons, on the header's one row inside the panel,
            // each tab's word whole.
            var panel = B.Root.worldBound;
            foreach (var tab in new[] { B.BuildTabButton, B.ObjectTabButton, B.ScriptTabButton })
            {
                Assert.That(tab.worldBound.xMax, Is.LessThanOrEqualTo(panel.xMax + 0.5f), tab.name + " inside the panel");
                Assert.That(tab.worldBound.y, Is.EqualTo(B.BuildTabButton.worldBound.y).Within(1f), tab.name + " on one row");
                var word = tab.Q<Label>(className: "tv-build__tab-text") ?? (TextElement)tab;
                float need = word.MeasureTextSize(word.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
                Assert.That(word.contentRect.width, Is.GreaterThanOrEqualTo(need - 0.5f), $"{tab.name}: \"{word.text}\" not cut short");
            }
            var close = B.Root.Q<Button>("buildClose");
            Assert.That(close.worldBound.xMax, Is.LessThanOrEqualTo(panel.xMax + 0.5f), "close inside the panel");
            Assert.That(close.worldBound.xMin, Is.GreaterThanOrEqualTo(B.ScriptTabButton.worldBound.xMax - 0.5f), "right of the tabs");
        }

        [Test]
        public void BadNumbersRevertWithoutEvents()
        {
            B.SetSelection(Sample);
            var pos = new List<Vector3>();
            B.PositionChanged += pos.Add;
            Assert.That(B.PositionFields.Commit(0, "abc"), Is.False);
            Assert.That(B.PositionFields.Field(0).value, Is.EqualTo("1"));
            Assert.That(B.PositionFields.Commit(0, "1"), Is.True);
            Assert.That(pos, Is.Empty, "unchanged value raises nothing");
            Assert.That(B.PositionFields.Commit(0, " 1e1 "), Is.True);
            Assert.That(pos, Is.EqualTo(new[] { new Vector3(10, 2, 3) }));
        }

        [Test]
        public void ReadOnlyInspector()
        {
            B.SetSelection(Sample, editable: false);
            B.ShowTab(BuildTab.Object);
            Assert.That(B.IsInspectorReadOnly, Is.True);
            Assert.That(B.NameField.isReadOnly, Is.True);
            Assert.That(B.PositionFields.Field(0).isReadOnly, Is.True);
            Assert.That(B.ScaleFields.IsReadOnly, Is.True);
            Assert.That(B.SolidToggle.enabledSelf, Is.False);
            Assert.That(B.SeatToggle.enabledSelf, Is.False);
            Assert.That(B.WaterToggle.enabledSelf, Is.False);
            Assert.That(B.DeleteButton.enabledSelf, Is.False);
            Assert.That(Shown(B.Root.Q("inspectorReadOnly")), Is.True);

            var pos = new List<Vector3>();
            var names = new List<string>();
            int del = 0;
            B.PositionChanged += pos.Add;
            B.NameChanged += names.Add;
            B.DeleteRequested += () => del++;
            Assert.That(B.PositionFields.Commit(0, "9"), Is.False);
            B.CommitName("Hacked");
            Click(B.DeleteButton);
            Assert.That(pos, Is.Empty);
            Assert.That(names, Is.Empty);
            Assert.That(del, Is.EqualTo(0));

            B.SetInspectorReadOnly(false);
            Assert.That(B.NameField.isReadOnly, Is.False);
            Assert.That(B.DeleteButton.enabledSelf, Is.True);
            Assert.That(Shown(B.Root.Q("inspectorReadOnly")), Is.False);
        }

        [Test]
        public void LiveTransformUpdatesFields()
        {
            B.SetSelection(Sample);
            B.UpdateSelectionTransform(new Vector3(7, 8, 9), Vector3.zero, Vector3.one);
            Assert.That(B.PositionFields.Field(0).value, Is.EqualTo("7"));
            Assert.That(B.Selection.Position, Is.EqualTo(new Vector3(7, 8, 9)));
        }

        [Test]
        public void UndoRedoEnabledByGlue()
        {
            int undo = 0, redo = 0;
            B.UndoRequested += () => undo++;
            B.RedoRequested += () => redo++;
            Assert.That(B.CanUndo, Is.False);
            Click(B.UndoButton);
            Assert.That(undo, Is.EqualTo(0), "disabled");
            B.SetUndoRedo(true, false);
            Assert.That(B.CanUndo && !B.CanRedo, Is.True);
            Click(B.UndoButton);
            Click(B.RedoButton);
            Assert.That(undo, Is.EqualTo(1));
            Assert.That(redo, Is.EqualTo(0));
            B.SetUndoRedo(true, true);
            Click(B.RedoButton);
            Assert.That(redo, Is.EqualTo(1));
        }

        [Test]
        public void VisitorsSeeDisabledState()
        {
            B.SetBuildAllowed(false, "Ask an owner to make you a builder.");
            Assert.That(B.BuildAllowed, Is.False);
            Assert.That(B.DisabledReason, Is.EqualTo("Ask an owner to make you a builder."));
            Assert.That(Shown(B.Root.Q("buildDisabled")), Is.True);
            Assert.That(Shown(B.Root.Q("buildTools")), Is.False);
            var tools = new List<BuildTool>();
            B.ToolSelected += tools.Add;
            B.ChooseTool(BuildTool.Move);
            Assert.That(tools, Is.Empty);
            B.SetBuildAllowed(true);
            Assert.That(Shown(B.Root.Q("buildTools")), Is.True);
            Assert.That(B.DisabledReason, Is.Null);
        }
        [Test]
        public void CopyAndEditControlsFollowIndependentPermissions()
        {
            B.SetSelection(Sample, editable: false, canDuplicate: true);
            Assert.IsTrue(B.IsInspectorReadOnly);
            Assert.IsTrue(B.DuplicateButton.enabledSelf);
            B.SetSelection(Sample, editable: true, canDuplicate: false);
            Assert.IsFalse(B.IsInspectorReadOnly);
            Assert.IsFalse(B.DuplicateButton.enabledSelf);
            Assert.That(B.DuplicateButton.tooltip, Does.Contain("creator"));
        }

    }
}
