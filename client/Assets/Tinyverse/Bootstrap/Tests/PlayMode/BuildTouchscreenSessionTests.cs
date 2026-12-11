using System.Collections;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Building;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Tinyverse.UI;
using P = Tinyverse.Proto;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;
using UIBuildTool = Tinyverse.UI.BuildTool;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Build mode by finger through the real session (SPEC_ANDROID 5): taps and handle drags from a simulated touchscreen,
    /// the toolbar's Multi, Undo and Redo buttons, and the camera and joystick held still while a build gesture runs.
    /// </summary>
    public sealed class BuildTouchscreenSessionTests
    {
        FakeSessionHarness h;
        Touchscreen screen;
        InputSystemBuildInput buildInput;
        float now = 10f;
        readonly Vector3 crate = new Vector3(0, 1, 3);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Objects.Add(FakeServer.Object(5, "Crate", crate));
            yield return h.Join();
            yield return Wait.For(() => h.Session.Touchscreen != null && h.Session.Build != null && h.Session.LocalAvatar != null, 5f, "the session");
            screen = InputSystem.AddDevice<Touchscreen>();
            h.Session.Touchscreen.Device = screen;
            h.Session.Touchscreen.DpScaleOverride = 1f;
            buildInput = new InputSystemBuildInput { Device = screen, Clock = () => now, DpScaleOverride = 1f };
            h.Session.Build.Input = new GatedBuildInput(buildInput, false, () => h.UI.IsModalOpen || h.UI.IsTextInputFocused);
            h.Session.Build.DpScale = 1f;
            h.Session.Build.enabled = false; // stepped by hand with the fingers (Finger)
            h.Session.Touchscreen.enabled = false;
            h.UI.InputMode = UIInputMode.Touchscreen;
            h.Session.SetBuildMode(true);
            yield return Wait.Seconds(0.6f); // the camera settles behind the avatar
        }

        [TearDown]
        public void TearDown()
        {
            UIDensity.DpiOverride = 0f;
            if (screen != null && screen.added) InputSystem.RemoveDevice(screen);
            h?.Dispose();
            buildInput?.Dispose();
        }

        BuildController Build => h.Session.Build;

        Vector2 Px(Vector3 world) => h.Camera.WorldToScreenPoint(world);

        float GizmoSize(Vector3 p)
        {
            var t = h.Camera.transform;
            return BuildMath.ScreenConstantSize(false, h.Camera.fieldOfView, 0f, t.position, t.forward, p, BuildController.GizmoScreenFraction);
        }

        IEnumerator Finger(TouchPhase phase, Vector2 at, int id = 1)
        {
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = phase, position = at, pressure = 1f });
            // As a frame does: the Input System, then the finger controller (it runs first), then the build tools.
            InputSystem.Update();
            h.Session.Touchscreen.Step();
            Build.Step(Build.Input.Poll(), Time.unscaledTime);
            yield return null;
        }

        IEnumerator Tap(Vector2 at)
        {
            yield return Finger(TouchPhase.Began, at);
            now += 0.1f;
            yield return Finger(TouchPhase.Ended, at);
            yield return null;
        }

        static void Click(Button b)
        {
            Assert.That(b.panel, Is.Not.Null, b.name);
            using (var e = NavigationSubmitEvent.GetPooled())
            {
                e.target = b;
                b.SendEvent(e);
            }
        }

        Button PanelButton(string name) => h.UI.Build.Root.Q<Button>(name);

        // A place right of the joystick zone, clear of the panels, the gizmo and the HUD.
        Vector2 LookSpot()
        {
            var a = new Vector2(Screen.width * 0.45f, Screen.height * 0.88f);
            Assert.That(h.UI.IsPointerOverUIAt(a), Is.False, $"{a} is over UI on a {Screen.width}x{Screen.height} screen");
            return a;
        }

        Vector3 CratePosition()
        {
            Assert.That(h.Session.Objects.TryGet(5, out var d), Is.True);
            return d.Position;
        }

        [UnityTest]
        public IEnumerator TheCrateIsInViewForTheseTests()
        {
            var p = h.Camera.WorldToScreenPoint(crate);
            Assert.That(p.z, Is.GreaterThan(0f));
            Assert.That(p.x, Is.InRange(0f, Screen.width));
            Assert.That(p.y, Is.InRange(0f, Screen.height));
            yield return null;
        }

        [UnityTest]
        public IEnumerator TappingSelectsAndTheMultiButtonAddsAndTappingGroundClears()
        {
            h.UI.Build.ChooseTool(UIBuildTool.Select);
            h.Server.Send(new P.ServerMessage
            {
                ObjectCreated = new P.ObjectCreated { Object = FakeServer.Object(6, "Second", crate + new Vector3(-2.5f, 0, 0)) },
            });
            yield return Wait.For(() => h.Session.Objects.Contains(6), 5f, "the second object");
            yield return Wait.Seconds(0.2f);

            yield return Tap(Px(crate + new Vector3(0, 0, -0.1f)));
            Assert.That(Build.SelectedId, Is.EqualTo(5UL));
            Assert.That(h.UI.Build.HasSelection, Is.True, "the panel shows it");

            Click(PanelButton("buildMulti"));
            Assert.That(Build.MultiSelect, Is.True, "the button reaches the tools");
            yield return Tap(Px(crate + new Vector3(-2.5f, 0, -0.1f)));
            Assert.That(Build.PickedIds.OrderBy(x => x), Is.EqualTo(new ulong[] { 5, 6 }));

            Click(PanelButton("buildMulti"));
            Assert.That(Build.MultiSelect, Is.False);
            yield return Tap(Px(new Vector3(6, 0, 1.5f)));
            Assert.That(Build.SelectedId, Is.Null, "a tap on empty ground clears");
            Assert.That(h.UI.Build.HasSelection, Is.False);
        }

        [UnityTest]
        public IEnumerator GrabbingAHandleHoldsTheCameraAndTheJoystickStillUntilItLifts()
        {
            h.UI.Build.ChooseTool(UIBuildTool.Move);
            Build.Select(5);
            yield return Wait.Seconds(0.2f);
            var orbit = h.Session.Orbit;
            float yaw = orbit.Yaw, pitch = orbit.Pitch, distance = orbit.Distance;
            float size = GizmoSize(crate);
            var onArrow = Px(crate + Vector3.right * 0.6f * size);
            var finger = onArrow + new Vector2(0, -25f);

            yield return Finger(TouchPhase.Began, finger);
            yield return null;
            Assert.That(Build.IsFingerGestureActive, Is.True);
            Assert.That(h.Session.Touchscreen.Gestures.JoystickActive, Is.False);
            for (int i = 1; i <= 8; i++)
            {
                now += 0.1f;
                yield return Finger(TouchPhase.Moved, finger + new Vector2(25f * i, -6f * i));
            }
            Assert.That(orbit.Yaw, Is.EqualTo(yaw).Within(1e-4f), "a slip of the finger does not turn the view");
            Assert.That(orbit.Pitch, Is.EqualTo(pitch).Within(1e-4f));
            Assert.That(h.Session.Objects.GetGameObject(5).transform.position.x, Is.GreaterThan(crate.x + 0.5f), "while the object moves");

            // A second finger in the joystick's zone does not become a joystick, and a pinch does not zoom.
            float left = Screen.width * 0.1f;
            yield return Finger(TouchPhase.Began, new Vector2(left, 300f), 2);
            yield return Finger(TouchPhase.Moved, new Vector2(left, 360f), 2);
            Assert.That(h.Session.Touchscreen.Gestures.JoystickActive, Is.False);
            Assert.That(h.Session.TouchscreenControls.Move, Is.EqualTo(Vector2.zero));
            Assert.That(orbit.Distance, Is.EqualTo(distance).Within(1e-4f));
            yield return Finger(TouchPhase.Ended, new Vector2(left, 360f), 2);

            yield return Finger(TouchPhase.Ended, finger + new Vector2(200f, -48f));
            yield return null;
            Assert.That(Build.IsDragging, Is.False);
            Assert.That(Build.IsFingerGestureActive, Is.False);
            Assert.That(h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Count, Is.GreaterThanOrEqualTo(1));

            // After the gesture a look drag turns the view again, as the tool's own tap and look do.
            h.UI.Build.ChooseTool(UIBuildTool.Select);
            yield return null;
            float yaw1 = orbit.Yaw;
            var a = LookSpot();
            yield return Finger(TouchPhase.Began, a);
            for (int i = 1; i <= 5; i++) yield return Finger(TouchPhase.Moved, a + new Vector2(30f * i, 0));
            yield return Finger(TouchPhase.Ended, a + new Vector2(150f, 0));
            Assert.That(orbit.Yaw, Is.Not.EqualTo(yaw1).Within(1e-3f), "looking resumes");
        }

        [UnityTest]
        public IEnumerator AFingerAwayFromTheHandlesStillLooksAroundInBuildMode()
        {
            h.UI.Build.ChooseTool(UIBuildTool.Move);
            Build.Select(5);
            yield return Wait.Seconds(0.2f);
            var orbit = h.Session.Orbit;
            float yaw = orbit.Yaw;
            var a = LookSpot();
            Assert.That(Build.ClaimsFinger(a), Is.False);
            yield return Finger(TouchPhase.Began, a);
            for (int i = 1; i <= 5; i++) yield return Finger(TouchPhase.Moved, a + new Vector2(30f * i, 0));
            Assert.That(Build.IsFingerGestureActive, Is.False);
            yield return Finger(TouchPhase.Ended, a + new Vector2(150f, 0));
            Assert.That(orbit.Yaw, Is.Not.EqualTo(yaw).Within(1e-3f));
            Assert.That(CratePosition(), Is.EqualTo(crate));
        }

        [UnityTest]
        public IEnumerator UndoAndRedoButtonsRevertAndRepeatAFingerMove()
        {
            h.UI.Build.ChooseTool(UIBuildTool.Move);
            Build.Select(5);
            Build.SnapEnabled = true;
            Build.MoveSnap = 0.5f;
            yield return Wait.Seconds(0.2f);
            float size = GizmoSize(crate);
            var onArrow = Px(crate + Vector3.right * 0.6f * size);
            yield return Finger(TouchPhase.Began, onArrow);
            for (int i = 1; i <= 8; i++)
            {
                now += 0.1f;
                yield return Finger(TouchPhase.Moved, onArrow + new Vector2(30f * i, 0));
            }
            yield return Finger(TouchPhase.Ended, onArrow + new Vector2(240f, 0));
            yield return null;
            var sent = h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate);
            Assert.That(sent.Count, Is.GreaterThanOrEqualTo(1));
            float moved = sent.Last().ObjectUpdate.Position.X;
            Assert.That(moved, Is.GreaterThan(1f));
            // The server's answer: the object is where it was dragged to.
            h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = FakeServer.Object(5, "Crate", new Vector3(moved, crate.y, crate.z)), ByAvatarId = 7 } });
            yield return Wait.For(() => Mathf.Abs(CratePosition().x - moved) < 1e-3f, 5f, "the echo");
            yield return Wait.Seconds(0.8f); // past the drag's hold on the object
            Assert.That(h.UI.Build.CanUndo, Is.True, "the Undo button is enabled");
            int before = h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Count;

            Click(PanelButton("buildUndo"));
            yield return Wait.For(() => h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Count > before, 5f, "the undo's update");
            var undo = h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Last().ObjectUpdate;
            Assert.That(undo.Position.X, Is.EqualTo(crate.x).Within(1e-3f), "back where it was");
            Assert.That(h.UI.Build.CanRedo, Is.True);
            h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = FakeServer.Object(5, "Crate", crate), ByAvatarId = 7 } });
            yield return Wait.For(() => Mathf.Abs(CratePosition().x - crate.x) < 1e-3f, 5f, "the echo of the undo");
            yield return Wait.Seconds(0.8f);

            before = h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Count;
            Click(PanelButton("buildRedo"));
            yield return Wait.For(() => h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Count > before, 5f, "the redo's update");
            var redo = h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectUpdate).Last().ObjectUpdate;
            Assert.That(redo.Position.X, Is.EqualTo(moved).Within(0.01f), "and forward again");
        }

        [UnityTest]
        public IEnumerator WithTheBuildSheetOpenTheJoystickKeepsOnlyFortyPercentOfTheWorldLeftOfIt()
        {
            // A phone: the build panel is a sheet on the right. The joystick's zone (where the Place tool places
            // nothing) is 40% of the world left of the sheet, not of the whole screen, so most of the visible world
            // is left for placing (Android phone check, December 10: only 14% of the width was).
            UIDensity.DpiOverride = 1000f;
            yield return null;
            yield return null;
            Assert.That(h.UI.IsSheetLayout, Is.True);
            Assert.That(h.UI.Build.IsVisible, Is.True);
            float sheetLeft = h.UI.OpenSheetLeftPx;
            Assert.That(sheetLeft, Is.GreaterThan(0f).And.LessThan(Screen.width));
            h.Session.Touchscreen.Step();
            var g = h.Session.Touchscreen.Gestures;
            Assert.That(g.JoystickZoneRight, Is.EqualTo(sheetLeft * g.JoystickZone).Within(0.5f));
            float y = Screen.height * 0.5f;
            Assert.That(Build.IsFingerReserved(new Vector2(g.JoystickZoneRight - 2f, y)), Is.True, "the joystick keeps its zone");
            Assert.That(Build.IsFingerReserved(new Vector2(g.JoystickZoneRight + 2f, y)), Is.False, "the world past it is for placing");

            h.Session.SetBuildMode(false);
            yield return null;
            yield return null;
            Assert.That(h.UI.OpenSheetLeftPx, Is.EqualTo(-1f), "no sheet open");
            h.Session.Touchscreen.Step();
            Assert.That(g.JoystickZoneRight, Is.EqualTo(Screen.width * g.JoystickZone).Within(0.5f), "the whole screen again");
        }

        [UnityTest]
        public IEnumerator PlacingByFingerThroughTheSessionSendsOneCreate()
        {
            h.UI.Build.ChooseTool(UIBuildTool.Place);
            Build.SnapEnabled = true;
            yield return null;
            var at = Px(new Vector3(2f, 0, 2f));
            Assume.That(at.x, Is.GreaterThan(Screen.width * 0.4f), "right of the joystick zone");
            yield return Finger(TouchPhase.Began, at);
            yield return Finger(TouchPhase.Moved, at + new Vector2(10f, 0));
            Assert.That(Build.PreviewVisible, Is.True);
            Assert.That(Build.IsFingerGestureActive, Is.True);
            Assert.That(h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectCreate), Is.Empty);
            yield return Finger(TouchPhase.Ended, at + new Vector2(10f, 0));
            yield return Wait.For(() => h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectCreate).Count == 1, 5f, "the create");
            Assert.That(Build.IsFingerGestureActive, Is.False);
        }

        [UnityTest]
        public IEnumerator TheQuickDeleteButtonDeletesTheSelectionByFinger()
        {
            h.UI.Build.ChooseTool(UIBuildTool.Select);
            yield return Tap(Px(crate + new Vector3(0, 0, -0.1f)));
            Assert.That(Build.SelectedId, Is.EqualTo(5UL));
            Click(PanelButton("buildQuickDelete"));
            yield return Wait.For(() => h.Server.Of(P.ClientMessage.BodyOneofCase.ObjectDelete).Count == 1, 5f, "the delete");
        }
    }
}
