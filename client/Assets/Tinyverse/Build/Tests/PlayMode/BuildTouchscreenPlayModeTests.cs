using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace Tinyverse.Building.Tests
{
    /// <summary>
    /// Build mode by finger (SPEC_ANDROID 5): a real <see cref="BuildController"/> and <see cref="ObjectRegistry"/> driven by
    /// a simulated <see cref="Touchscreen"/> through <see cref="InputSystemBuildInput"/>. The fingers' clock is set by hand,
    /// so a tap is a tap however slow the frames are.
    /// </summary>
    public class BuildTouchscreenPlayModeTests
    {
        GameObject root, ground, camGo;
        Camera cam;
        ObjectRegistry reg;
        BuildController c;
        InputSystemBuildInput input;
        Touchscreen screen;
        float now;
        bool overUI;
        readonly List<PrimData> creates = new List<PrimData>();
        readonly List<ulong> deletes = new List<ulong>();
        ulong nextId = 1000;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("BuildTouchWorld");
            reg = new ObjectRegistry(root.transform);
            ground = new GameObject("Ground");
            var box = ground.AddComponent<BoxCollider>();
            box.size = new Vector3(200, 1, 200);
            ground.transform.position = new Vector3(0, -0.5f, 0);
            camGo = new GameObject("BuildTouchCamera");
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            camGo.transform.position = new Vector3(0, 6, -9);
            camGo.transform.LookAt(new Vector3(0, 0.5f, 0));

            screen = InputSystem.AddDevice<Touchscreen>();
            now = 10f;
            input = new InputSystemBuildInput { Device = screen, Clock = () => now, DpScaleOverride = 1f };
            c = BuildController.Create(reg, cam, input);
            c.IsPlacementSurface = col => col.gameObject == ground;
            c.SetLimits(new Vector3(-50, -1, -50), new Vector3(50, 40, 50), 0.01f, 64f);
            c.DpScale = 1f;
            c.IsPositionOverUI = p => overUI;
            c.Enabled = true;
            c.enabled = false; // stepped by hand (Pump)
            overUI = false;
            creates.Clear();
            deletes.Clear();
            c.CreateRequested += (d, token) =>
            {
                creates.Add(d);
                d.Id = nextId++;
                d.OwnerId = "me";
                reg.Upsert(d);
                c.NotifyCreated(token, d.Id);
            };
            c.UpdateRequested += (id, d) => reg.Upsert(d, smooth: true);
            c.DeleteRequested += id =>
            {
                deletes.Add(id);
                reg.Remove(id);
            };
            Physics.SyncTransforms();
        }

        [TearDown]
        public void TearDown()
        {
            Object.Destroy(c.gameObject);
            input.Dispose();
            if (screen.added) InputSystem.RemoveDevice(screen);
            reg.Clear();
            Object.Destroy(root);
            Object.Destroy(ground);
            Object.Destroy(camGo);
        }

        static PrimData Box(ulong id, Vector3 pos) => new PrimData
        {
            Id = id,
            OwnerId = "me",
            Shape = PrimShape.Box,
            Material = PrimMaterial.Matte,
            Position = pos,
            Rotation = Quaternion.identity,
            Scale = Vector3.one,
            Color = Color.white,
            Solid = true,
        };

        Vector2 Px(Vector3 world) => cam.WorldToScreenPoint(world);

        float GizmoSize(Vector3 p) => BuildMath.ScreenConstantSize(false, cam.fieldOfView, cam.orthographicSize,
            cam.transform.position, cam.transform.forward, p, BuildController.GizmoScreenFraction);

        // The controller is stepped by hand, right after the Input System has taken the event, so a finger's phases reach it
        // exactly once each however the test player schedules its input updates.
        void Pump()
        {
            InputSystem.Update();
            c.Step(input.Poll(), Time.unscaledTime);
        }

        // One finger event.
        IEnumerator Finger(TouchPhase phase, Vector2 at, int id = 1)
        {
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = id, phase = phase, position = at, pressure = 1f });
            Pump();
            yield return null;
        }

        IEnumerator Tap(Vector2 at)
        {
            yield return Finger(TouchPhase.Began, at);
            now += 0.1f;
            yield return Finger(TouchPhase.Ended, at);
            yield return null;
        }

        // A quick tap as a phone delivers it: the finger lands and lifts within one input update, so the build tools
        // never see it Began, only Ended. Then a few quiet frames, in which the lifted finger stays Ended.
        IEnumerator QuickTap(Vector2 at)
        {
            // Build mode is already polling when a finger lands, as in the app (a lift found on the first poll is old).
            for (int i = 0; i < 2; i++)
            {
                Pump();
                yield return null;
            }
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 7, phase = TouchPhase.Began, position = at, startPosition = at, pressure = 1f });
            InputSystem.QueueStateEvent(screen, new TouchState { touchId = 7, phase = TouchPhase.Ended, position = at, startPosition = at, pressure = 0f });
            Pump();
            for (int i = 0; i < 3; i++)
            {
                Pump();
                yield return null;
            }
        }

        // Lands at path(0), follows the path in steps, and lifts (unless told not to) a little over a second later.
        IEnumerator Drag(System.Func<float, Vector2> path, int steps = 12, bool lift = true)
        {
            yield return Finger(TouchPhase.Began, path(0f));
            for (int i = 1; i <= steps; i++)
            {
                now += 0.1f;
                yield return Finger(TouchPhase.Moved, path(i / (float)steps));
            }
            if (lift)
            {
                yield return Finger(TouchPhase.Ended, path(1f));
                yield return null;
            }
        }

        // ------------------------------------------------------------------ select

        [UnityTest]
        public IEnumerator ATapSelectsWhereItLiftsAndNotWhereItLands()
        {
            reg.Upsert(Box(1, new Vector3(0, 0.5f, 0)));
            c.Tool = BuildTool.Select;
            var at = Px(new Vector3(0, 0.5f, -0.5f));
            yield return Finger(TouchPhase.Began, at);
            yield return null;
            Assert.That(c.SelectedId, Is.Null, "a finger landing selects nothing: it may be the start of a look drag");
            now += 0.1f;
            yield return Finger(TouchPhase.Ended, at);
            Assert.That(c.SelectedId, Is.EqualTo(1UL));
            Assert.That(reg.IsHighlighted(1), Is.True);
        }

        [UnityTest]
        public IEnumerator AQuickTapWithinOneFrameSelects()
        {
            reg.Upsert(Box(1, new Vector3(0, 0.5f, 0)));
            c.Tool = BuildTool.Select;
            yield return QuickTap(Px(new Vector3(0, 0.5f, -0.5f)));
            Assert.That(c.SelectedId, Is.EqualTo(1UL));
        }

        [UnityTest]
        public IEnumerator ATapOnEmptyGroundClearsTheSelection()
        {
            reg.Upsert(Box(1, new Vector3(0, 0.5f, 0)));
            c.Tool = BuildTool.Select;
            yield return Tap(Px(new Vector3(0, 0.5f, -0.5f)));
            Assert.That(c.SelectedId, Is.EqualTo(1UL));
            yield return Tap(Px(new Vector3(-4, 0, 3)));
            Assert.That(c.SelectedId, Is.Null);
            Assert.That(reg.IsHighlighted(1), Is.False);
        }

        [UnityTest]
        public IEnumerator ADragAcrossAnObjectIsALookNotASelection()
        {
            reg.Upsert(Box(1, new Vector3(0, 0.5f, 0)));
            c.Tool = BuildTool.Select;
            var from = Px(new Vector3(-3, 0.5f, -0.5f));
            var to = Px(new Vector3(0, 0.5f, -0.5f));
            yield return Drag(t => Vector2.Lerp(from, to, t));
            Assert.That(c.SelectedId, Is.Null);
        }

        [UnityTest]
        public IEnumerator ATapOverUIDoesNotSelect()
        {
            reg.Upsert(Box(1, new Vector3(0, 0.5f, 0)));
            c.Tool = BuildTool.Select;
            overUI = true;
            yield return Tap(Px(new Vector3(0, 0.5f, -0.5f)));
            Assert.That(c.SelectedId, Is.Null);
        }

        [UnityTest]
        public IEnumerator TheMultiToggleMakesTapsAddAndRemove()
        {
            reg.Upsert(Box(1, new Vector3(-2, 0.5f, 0)));
            reg.Upsert(Box(2, new Vector3(2, 0.5f, 0)));
            c.Tool = BuildTool.Select;
            var a = Px(new Vector3(-2, 0.5f, -0.5f));
            var b = Px(new Vector3(2, 0.5f, -0.5f));
            var ground0 = Px(new Vector3(0, 0, 4));

            c.MultiSelect = true;
            yield return Tap(a);
            yield return Tap(b);
            Assert.That(c.PickedIds, Is.EquivalentTo(new ulong[] { 1, 2 }));
            Assert.That(c.SelectedIds.Count, Is.EqualTo(2));

            yield return Tap(ground0);
            Assert.That(c.PickedIds.Count, Is.EqualTo(2), "a tap on nothing keeps a multi-selection");

            yield return Tap(a);
            Assert.That(c.PickedIds, Is.EquivalentTo(new ulong[] { 2 }), "a tap on a picked object removes it");

            c.MultiSelect = false;
            yield return Tap(a);
            Assert.That(c.PickedIds, Is.EquivalentTo(new ulong[] { 1 }), "without Multi a tap replaces the selection");
            yield return Tap(ground0);
            Assert.That(c.SelectedId, Is.Null);
        }

        // ------------------------------------------------------------------ handles

        [UnityTest]
        public IEnumerator AHandleIsGrabbedFromAFingerWidthAwayAndTheMouseWouldMissIt()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            float size = GizmoSize(start);
            var onArrow = Px(start + Vector3.right * 0.6f * size);
            var finger = onArrow + new Vector2(0, -32f);

            Assert.That(c.ClaimsFinger(finger), Is.True, "within 48 dp of the X arrow");
            Assert.That(c.PickHandleByScreen(finger), Is.EqualTo(BuildHandle.MoveX));
            Assert.That(c.ClaimsFinger(onArrow + new Vector2(0, -200f)), Is.False, "far from every handle");
            Assert.That(c.ClaimsFinger(onArrow + new Vector2(0, -32f)), Is.True);
            c.IsPositionOverUI = p => true;
            Assert.That(c.ClaimsFinger(finger), Is.False, "UI under the finger keeps it");
            c.IsPositionOverUI = p => false;

            // The exact ray misses: this is what a mouse hover would see there.
            var ray = cam.ScreenPointToRay(finger);
            Assert.That(GizmoGeometry.Pick(BuildTool.Move, start, Quaternion.identity, size, ray), Is.Not.EqualTo(BuildHandle.MoveX));
        }

        [UnityTest]
        public IEnumerator MovingByFingerMovesTheObjectAlongTheAxisAndUndoPutsItBack()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.SnapEnabled = true;
            c.MoveSnap = 0.5f;
            c.Select(1);
            yield return null;
            float size = GizmoSize(start);
            float grab = 0.6f * size;
            var off = new Vector2(0, -20f);

            Assert.That(c.IsFingerGestureActive, Is.False);
            bool activeDuring = false;
            yield return Drag(t =>
            {
                activeDuring |= c.IsFingerGestureActive;
                return Px(start + Vector3.right * (grab + 3.1f * t)) + off;
            }, 12, lift: false);
            Assert.That(activeDuring, Is.True, "the gesture was active as the finger moved");
            Assert.That(c.IsDragging, Is.True);
            Assert.That(c.ActiveHandle, Is.EqualTo(BuildHandle.MoveX));
            Assert.That(c.IsFingerGestureActive, Is.True, "the build gesture holds the finger");
            yield return Finger(TouchPhase.Ended, Px(start + Vector3.right * (grab + 3.1f)) + off);
            yield return null;
            Assert.That(c.IsDragging, Is.False);
            Assert.That(c.IsFingerGestureActive, Is.False, "and lets go of it");

            reg.TryGet(1, out var d);
            Assert.That(d.Position.x, Is.EqualTo(3f).Within(0.75f), "moved about 3 m along x, snapped to the grid");
            Assert.That(Mathf.Abs(d.Position.x * 2f - Mathf.Round(d.Position.x * 2f)), Is.LessThan(1e-3f), "on the 0.5 grid");
            Assert.That(d.Position.y, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(d.Position.z, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(c.CanUndo, Is.True);
            Assert.That(c.SelectedId, Is.EqualTo(1UL), "grabbing a handle does not change the selection");

            c.Undo();
            yield return null;
            reg.TryGet(1, out d);
            Assert.That(d.Position.x, Is.EqualTo(0f).Within(1e-3f));
        }

        [UnityTest]
        public IEnumerator ASecondFingerCancelsAHandleDragAndPutsTheObjectBack()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            float grab = 0.6f * GizmoSize(start);
            var off = new Vector2(0, -20f);
            var end = Px(start + Vector3.right * (grab + 3f)) + off;

            yield return Drag(t => Px(start + Vector3.right * (grab + 3f * t)) + off, 12, lift: false);
            Assert.That(c.IsDragging, Is.True);
            reg.TryGet(1, out var moving);
            Assert.That(moving.Position.x, Is.GreaterThan(0.1f), "the server has been sent the object moving (updates are throttled)");

            yield return Finger(TouchPhase.Began, new Vector2(cam.pixelWidth * 0.9f, cam.pixelHeight * 0.5f), id: 2);
            Assert.That(c.IsDragging, Is.False, "the second finger cancels the drag");
            Assert.That(c.IsFingerGestureActive, Is.False, "and the build tools let go of the finger");
            reg.TryGet(1, out var back);
            Assert.That(back.Position.x, Is.EqualTo(0f).Within(1e-3f), "the object is back where it was");
            Assert.That(c.CanUndo, Is.False, "nothing was committed to the history");

            now += 0.1f;
            yield return Finger(TouchPhase.Moved, end + new Vector2(80f, 0), id: 1);
            yield return Finger(TouchPhase.Ended, new Vector2(cam.pixelWidth * 0.9f, cam.pixelHeight * 0.5f), id: 2);
            yield return Finger(TouchPhase.Ended, end + new Vector2(80f, 0), id: 1);
            yield return null;
            reg.TryGet(1, out back);
            Assert.That(back.Position.x, Is.EqualTo(0f).Within(1e-3f), "moving and lifting the fingers afterwards changes nothing");
            Assert.That(c.CanUndo, Is.False);
            Assert.That(c.SelectedId, Is.EqualTo(1UL), "the selection is kept");
        }

        [UnityTest]
        public IEnumerator ATouchTheSystemCancelsPutsAHandleDragBack()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            float grab = 0.6f * GizmoSize(start);
            var off = new Vector2(0, -20f);
            var end = Px(start + Vector3.right * (grab + 3f)) + off;

            yield return Drag(t => Px(start + Vector3.right * (grab + 3f * t)) + off, 12, lift: false);
            Assert.That(c.IsDragging, Is.True);

            // Home, a call or an edge gesture: Android cancels the touch instead of lifting it.
            yield return Finger(TouchPhase.Canceled, end, id: 1);
            Assert.That(c.IsDragging, Is.False);
            reg.TryGet(1, out var back);
            Assert.That(back.Position.x, Is.EqualTo(0f).Within(1e-3f), "the object is back where it was");
            Assert.That(c.CanUndo, Is.False, "nothing was committed");
            Assert.That(c.SelectedId, Is.EqualTo(1UL), "the selection is kept");
        }

        [UnityTest]
        public IEnumerator RotatingByFingerTurnsTheObjectAboutTheRing()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Rotate;
            c.SnapEnabled = true;
            c.RotateSnap = 15f;
            c.Select(1);
            yield return null;
            float size = GizmoSize(start);
            Vector3 Ring(float deg, float radius = 1f) =>
                start + new Vector3(Mathf.Cos(deg * Mathf.Deg2Rad), 0, Mathf.Sin(deg * Mathf.Deg2Rad)) * size * radius;

            // Some point on the Y ring that the other rings are not near on this screen.
            float a0 = float.NaN;
            foreach (var cand in new[] { 45f, 135f, -135f, -45f, 90f, -90f })
                if (c.PickHandleByScreen(Px(Ring(cand))) == BuildHandle.RotateY && c.PickHandleByScreen(Px(Ring(cand + 90f))) == BuildHandle.RotateY)
                {
                    a0 = cand;
                    break;
                }
            Assume.That(a0, Is.Not.NaN, "a free stretch of the Y ring");
            yield return Drag(t => Px(Ring(a0 + 90f * t)));

            reg.TryGet(1, out var d);
            float expected = Vector3.SignedAngle(Ring(a0) - start, Ring(a0 + 90f) - start, Vector3.up);
            Assert.That(Mathf.Abs(expected), Is.EqualTo(90f).Within(0.1f));
            Assert.That(BuildMath.AngleBetween(d.Rotation, Quaternion.AngleAxis(expected, Vector3.up)), Is.LessThan(1f));
        }

        [UnityTest]
        public IEnumerator ScalingByFingerStretchesAnAxisAndTheUniformHandleScalesAll()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Scale;
            c.SnapEnabled = true;
            c.ScaleSnap = 0.25f;
            c.Select(1);
            yield return null;
            float size = GizmoSize(start);
            float h = GizmoGeometry.ScaleHandleDistance * size;
            Assert.That(c.PickHandleByScreen(Px(start + Vector3.right * h) + new Vector2(8f, -20f)), Is.EqualTo(BuildHandle.ScaleX));
            yield return Drag(t => Px(start + Vector3.right * (h * (1f + t))));
            reg.TryGet(1, out var d);
            Assert.That(d.Scale.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(d.Scale.y, Is.EqualTo(1f).Within(1e-4f));

            var centre = Px(start);
            Assert.That(c.PickHandleByScreen(centre + new Vector2(6f, 6f)), Is.EqualTo(BuildHandle.ScaleUniform));
            yield return Drag(t => centre + new Vector2(6f, 6f) + new Vector2(100f, 100f) * t);
            reg.TryGet(1, out d);
            float largest = BuildMath.Snap(2f * Mathf.Exp(1f), 0.25f);
            Assert.That(d.Scale.x, Is.EqualTo(largest).Within(1e-3f));
            Assert.That(d.Scale.y, Is.EqualTo(largest / 2f).Within(1e-3f));
        }

        [UnityTest]
        public IEnumerator AFingerFarFromEveryHandleGrabsNothingAndATapClearsTheSelection()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            var far = Px(new Vector3(-6, 0, 3));
            yield return Drag(t => far + new Vector2(60f, 0) * t);
            reg.TryGet(1, out var d);
            Assert.That(d.Position, Is.EqualTo(start));
            Assert.That(c.IsFingerGestureActive, Is.False);
            Assert.That(c.SelectedId, Is.EqualTo(1UL), "a drag is a look, not a clear");
            yield return Tap(far);
            Assert.That(c.SelectedId, Is.Null);
        }

        [UnityTest]
        public IEnumerator ATapOnAHandleKeepsTheSelection()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            float size = GizmoSize(start);
            yield return Tap(Px(start + Vector3.up * 0.6f * size));
            Assert.That(c.SelectedId, Is.EqualTo(1UL));
        }

        // ------------------------------------------------------------------ placing

        [UnityTest]
        public IEnumerator TheNewObjectFollowsTheFingerAndIsPlacedWhereItLifts()
        {
            c.Tool = BuildTool.Place;
            c.CurrentShape = PrimShape.Cylinder;
            c.SnapEnabled = true;
            c.MoveSnap = 0.5f;
            var from = Px(new Vector3(1.2f, 0, 2.1f));
            var to = Px(new Vector3(-2.2f, 0, 1.1f));

            yield return Finger(TouchPhase.Began, from);
            yield return null;
            Assert.That(c.PreviewVisible, Is.True, "the preview shows under the finger");
            Assert.That(c.IsFingerGestureActive, Is.True);
            Assert.That(creates, Is.Empty, "nothing is placed while the finger is down");
            var firstPreview = c.PreviewData.Position;
            now += 0.5f;
            yield return Finger(TouchPhase.Moved, to);
            yield return Finger(TouchPhase.Moved, to + new Vector2(1f, 0));
            Assert.That(c.PreviewData.Position.x, Is.LessThan(firstPreview.x - 2f), "and follows it");
            Assert.That(creates, Is.Empty);

            yield return Finger(TouchPhase.Ended, to);
            yield return null;
            Assert.That(creates.Count, Is.EqualTo(1), "placed on lifting");
            Assert.That(creates[0].Shape, Is.EqualTo(PrimShape.Cylinder));
            Assert.That(creates[0].Position.x, Is.EqualTo(-2f).Within(0.51f));
            Assert.That(creates[0].Position.z, Is.EqualTo(1f).Within(0.51f));
            Assert.That(c.PreviewVisible, Is.False);
            Assert.That(c.IsFingerGestureActive, Is.False);
            Assert.That(c.SelectedId, Is.EqualTo(nextId - 1), "the new object is selected as with a click");
            Assert.That(c.CanUndo, Is.True);
        }

        [UnityTest]
        public IEnumerator ASecondFingerCancelsAPlacementAndNothingIsPlaced()
        {
            c.Tool = BuildTool.Place;
            var at = Px(new Vector3(1.2f, 0, 2.1f));
            yield return Finger(TouchPhase.Began, at);
            yield return null;
            Assert.That(c.PreviewVisible, Is.True);

            var second = at + new Vector2(150f, 0);
            yield return Finger(TouchPhase.Began, second, id: 2);
            Assert.That(c.PreviewVisible, Is.False, "the second finger drops the preview");
            Assert.That(c.IsFingerGestureActive, Is.False);

            now += 0.2f;
            yield return Finger(TouchPhase.Ended, second, id: 2);
            yield return Finger(TouchPhase.Ended, at, id: 1);
            yield return null;
            Assert.That(creates, Is.Empty, "lifting the fingers afterwards places nothing");
            Assert.That(c.PreviewVisible, Is.False);

            yield return Tap(Px(new Vector3(-1f, 0, 1f)));
            Assert.That(creates.Count, Is.EqualTo(1), "and the next tap places as usual");
        }

        [UnityTest]
        public IEnumerator ATapPlacesOnceAtThatSpot()
        {
            c.Tool = BuildTool.Place;
            yield return Tap(Px(new Vector3(1f, 0, 2f)));
            Assert.That(creates.Count, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator AQuickTapWithinOneFramePlacesOnce()
        {
            c.Tool = BuildTool.Place;
            yield return QuickTap(Px(new Vector3(1f, 0, 2f)));
            Assert.That(creates.Count, Is.EqualTo(1), "placed once, though the lifted finger stays Ended for several frames");
            Assert.That(creates[0].Position.x, Is.EqualTo(1f).Within(0.6f));
            Assert.That(c.IsFingerGestureActive, Is.False);
        }

        [UnityTest]
        public IEnumerator AQuickTapOnAHandleKeepsTheSelectionAndStartsNoDrag()
        {
            var start = new Vector3(0, 0.5f, 0);
            reg.Upsert(Box(1, start));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            float size = GizmoSize(start);
            yield return QuickTap(Px(start + Vector3.up * 0.6f * size));
            Assert.That(c.SelectedId, Is.EqualTo(1UL));
            Assert.That(c.IsFingerGestureActive, Is.False, "a tap that never stayed down drags nothing");
            Assert.That(reg.TryGet(1, out var after) ? after.Position : Vector3.zero, Is.EqualTo(start));
        }

        [UnityTest]
        public IEnumerator LiftingOverTheUIPlacesNothing()
        {
            c.Tool = BuildTool.Place;
            var at = Px(new Vector3(1f, 0, 2f));
            yield return Finger(TouchPhase.Began, at);
            yield return Finger(TouchPhase.Moved, at + new Vector2(20f, 0));
            overUI = true; // dragged onto the panel
            yield return Finger(TouchPhase.Moved, at + new Vector2(40f, 0));
            Assert.That(c.PreviewVisible, Is.False);
            yield return Finger(TouchPhase.Ended, at + new Vector2(40f, 0));
            yield return null;
            Assert.That(creates, Is.Empty);
            Assert.That(c.IsFingerGestureActive, Is.False);
        }

        [UnityTest]
        public IEnumerator AFingerStartingOnUIPlacesNothing()
        {
            c.Tool = BuildTool.Place;
            overUI = true;
            yield return Tap(Px(new Vector3(1f, 0, 2f)));
            Assert.That(creates, Is.Empty);
        }

        [UnityTest]
        public IEnumerator TheJoystickZoneIsLeftToTheJoystickInThePlaceTool()
        {
            c.Tool = BuildTool.Place;
            var at = Px(new Vector3(1f, 0, 2f));
            c.IsFingerReserved = p => true;
            Assert.That(c.ClaimsFinger(at), Is.False);
            yield return Tap(at);
            Assert.That(creates, Is.Empty);
            c.IsFingerReserved = null;
            Assert.That(c.ClaimsFinger(at), Is.True, "elsewhere the Place tool owns the finger");
            yield return Tap(at);
            Assert.That(creates.Count, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator ChangingToolEndsAPlacementWithoutPlacing()
        {
            c.Tool = BuildTool.Place;
            yield return Finger(TouchPhase.Began, Px(new Vector3(1f, 0, 2f)));
            yield return null;
            Assert.That(c.IsFingerGestureActive, Is.True);
            c.Tool = BuildTool.Select;
            Assert.That(c.IsFingerGestureActive, Is.False);
            yield return Finger(TouchPhase.Ended, Px(new Vector3(1f, 0, 2f)));
            Assert.That(creates, Is.Empty);
        }

        // ------------------------------------------------------------------ mouse unchanged

        [UnityTest]
        public IEnumerator WithNoFingerThereIsNoPointerAndNothingMoves()
        {
            reg.Upsert(Box(1, new Vector3(0, 0.5f, 0)));
            c.Tool = BuildTool.Move;
            c.Select(1);
            yield return null;
            yield return null;
            Assert.That(c.HoveredHandle, Is.EqualTo(BuildHandle.None));
            Assert.That(c.IsFingerGestureActive, Is.False);
        }
    }
}
