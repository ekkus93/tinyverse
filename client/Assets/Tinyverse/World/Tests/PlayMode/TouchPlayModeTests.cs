using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// A real <see cref="TouchController"/> running its own Update against a real camera, with scripted pointer
    /// input, and floating text following objects through the layer's own LateUpdate. A small fake session
    /// stands in for the glue: it sends a touch for each click and answers with an object update, as the server
    /// would after the object's script ran.
    /// </summary>
    public class TouchPlayModeTests
    {
        sealed class FakeSession
        {
            public readonly List<ulong> Sent = new List<ulong>();

            public FakeSession(ObjectRegistry reg, TouchController touch)
            {
                touch.Touched += id =>
                {
                    Sent.Add(id);
                    // The object's script toggles its text, like a lamp switch.
                    if (reg.TryGet(id, out var d))
                    {
                        d.Text = d.Text == "On" ? "Off" : "On";
                        reg.Upsert(d);
                    }
                };
            }
        }

        GameObject root, camGo, ground;
        Camera cam;
        ObjectRegistry reg;
        TouchController touch;
        ScriptedTouchInput input;
        FakeSession session;
        readonly List<bool> cursor = new List<bool>();

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("TouchPlayModeWorld");
            reg = new ObjectRegistry(root.transform);
            ground = new GameObject("Ground");
            ground.AddComponent<BoxCollider>().size = new Vector3(200, 1, 200);
            ground.transform.position = new Vector3(0, -0.5f, 0);
            camGo = new GameObject("TouchTestCamera");
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            camGo.transform.position = new Vector3(0, 2.5f, -6);
            camGo.transform.LookAt(new Vector3(0, 1, 0));
            reg.TextSettings.Camera = cam;

            input = new ScriptedTouchInput();
            touch = TouchController.Create(reg, cam, input);
            touch.ReferencePosition = () => new Vector3(0, 0, -4);
            cursor.Clear();
            touch.ApplyCursor = hand => cursor.Add(hand);
            session = new FakeSession(reg, touch);
        }

        [TearDown]
        public void TearDown()
        {
            Object.Destroy(touch.gameObject);
            reg.Clear();
            Object.Destroy(root);
            Object.Destroy(ground);
            Object.Destroy(camGo);
        }

        static PrimData Lamp(ulong id, Vector3 pos, bool touchable = true) => new PrimData
        {
            Id = id,
            Shape = PrimShape.Cylinder,
            Material = PrimMaterial.Emissive,
            Position = pos,
            Rotation = Quaternion.identity,
            Scale = new Vector3(0.6f, 1.2f, 0.6f),
            Color = new Color(1f, 0.85f, 0.4f, 1f),
            Solid = true,
            Scripted = touchable,
            Touchable = touchable,
            Text = "Off",
        };

        Vector2 ScreenOf(Vector3 world) => cam.WorldToScreenPoint(world);

        static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        [UnityTest]
        public IEnumerator HoverClickAndTextChangeThroughTheFrameLoop()
        {
            reg.Upsert(Lamp(5, new Vector3(0, 1, 0)));
            input.Pointer = ScreenOf(new Vector3(0, 1, 0));
            yield return Frames(2);
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)5));
            Assert.That(reg.IsHovered(5), Is.True);
            Assert.That(cursor, Is.EqualTo(new[] { true }));

            input.Click();
            yield return Frames(3);
            Assert.That(session.Sent, Is.EqualTo(new ulong[] { 5 }), "one click, one touch");
            Assert.That(reg.TryGetFloatingText(5, out var label), Is.True);
            Assert.That(label.Text, Is.EqualTo("On"), "the server's answer reaches the floating text");
            Assert.That(label.IsShown, Is.True, "the layer refreshes itself every frame");
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)5), "still hovered after the update");
        }

        [UnityTest]
        public IEnumerator DisablingRestoresAndIgnoresClicks()
        {
            reg.Upsert(Lamp(5, new Vector3(0, 1, 0)));
            input.Pointer = ScreenOf(new Vector3(0, 1, 0));
            yield return Frames(2);
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)5));

            touch.enabled = false; // build mode on
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(reg.IsHovered(5), Is.False);
            Assert.That(reg.GetOutlineRenderer(5), Is.Null);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
            input.Click();
            yield return Frames(3);
            Assert.That(session.Sent, Is.Empty);
            Assert.That(reg.IsHovered(5), Is.False);
            touch.Step(new TouchInputFrame { HasPointer = true, Pointer = input.Pointer, PrimaryPressed = true });
            Assert.That(session.Sent, Is.Empty, "Step does nothing while disabled");

            touch.enabled = true; // build mode off
            yield return Frames(2);
            Assert.That(session.Sent, Is.Empty, "a click from while disabled is not delivered late");
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)5));
            Assert.That(cursor, Is.EqualTo(new[] { true, false, true }));
            input.Click();
            yield return Frames(2);
            Assert.That(session.Sent, Is.EqualTo(new ulong[] { 5 }));
        }

        [UnityTest]
        public IEnumerator DestroyingRestoresTheCursor()
        {
            reg.Upsert(Lamp(5, new Vector3(0, 1, 0)));
            input.Pointer = ScreenOf(new Vector3(0, 1, 0));
            yield return Frames(2);
            Assert.That(touch.ShowsHandCursor, Is.True);
            var go = touch.gameObject;
            Object.Destroy(go);
            yield return null;
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
            Assert.That(reg.IsHovered(5), Is.False);
            touch = TouchController.Create(reg, cam, input); // for TearDown
        }

        [UnityTest]
        public IEnumerator OccludedAndOutOfReachObjectsAreNotTouched()
        {
            reg.Upsert(Lamp(5, new Vector3(0, 1, 0)));
            var wall = Lamp(6, new Vector3(0, 1, -2), touchable: false);
            wall.Shape = PrimShape.Box;
            wall.Scale = new Vector3(2, 2, 0.2f);
            wall.Text = null;
            reg.Upsert(wall);
            input.Pointer = ScreenOf(new Vector3(0, 1, 0));
            input.Click();
            yield return Frames(2);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(session.Sent, Is.Empty);

            reg.Remove(6);
            touch.ReferencePosition = () => new Vector3(0, 0, -40);
            input.Click();
            yield return Frames(2);
            Assert.That(touch.Hovered, Is.Null, "too far from the avatar");
            Assert.That(session.Sent, Is.Empty);

            touch.ReferencePosition = () => new Vector3(0, 0, -4);
            input.Click();
            yield return Frames(2);
            Assert.That(session.Sent, Is.EqualTo(new ulong[] { 5 }));
        }

        [UnityTest]
        public IEnumerator TextFollowsASmoothlyMovingObject()
        {
            camGo.transform.SetPositionAndRotation(new Vector3(0, 2, -6), Quaternion.identity); // level: text straight above
            reg.Upsert(Lamp(5, new Vector3(0, 1, 0)));
            yield return null;
            Assert.That(reg.TryGetFloatingText(5, out var label), Is.True);
            var target = Lamp(5, new Vector3(2, 2, 1));
            reg.Upsert(target, smooth: true);
            float start = Time.realtimeSinceStartup;
            while (reg.SmoothingCount > 0 && Time.realtimeSinceStartup - start < 2f)
            {
                reg.Tick(Time.deltaTime);
                yield return null;
                var obj = reg.GetGameObject(5).transform.position;
                Assert.That(label.Transform.position.x, Is.EqualTo(obj.x).Within(1e-3f), "stays above the object while it moves");
                Assert.That(label.Transform.position.z, Is.EqualTo(obj.z).Within(1e-3f));
            }
            yield return null;
            float top = 2f + 0.6f + reg.TextSettings.Gap;
            Assert.That(label.Transform.position.y, Is.EqualTo(top).Within(1e-3f));
            Assert.That(label.Transform.position.x, Is.EqualTo(2f).Within(1e-3f));
        }
    }
}
