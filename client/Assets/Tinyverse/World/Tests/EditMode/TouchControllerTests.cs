using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Picking, distance, blocking and the click event of <see cref="TouchController"/>, driven frame by frame
    /// through <see cref="TouchController.Step"/> with a fake pointer ray (no camera, no real input).
    /// </summary>
    public class TouchControllerTests
    {
        GameObject root, ground;
        ObjectRegistry reg;
        TouchController touch;
        readonly List<ulong> touched = new List<ulong>();
        readonly List<bool> cursor = new List<bool>();
        Ray ray;
        Vector3 avatar;
        bool blocked;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("TouchTestRoot");
            reg = new ObjectRegistry(root.transform);
            ground = new GameObject("Ground");
            var box = ground.AddComponent<BoxCollider>();
            box.size = new Vector3(200, 1, 200);
            ground.transform.position = new Vector3(0, -0.5f, 0);

            touch = TouchController.Create(reg, null, new ScriptedTouchInput());
            touch.PointerRay = _ => ray;
            touch.ReferencePosition = () => avatar;
            touch.IsPointerBlocked = () => blocked;
            touch.ApplyCursor = hand => cursor.Add(hand);
            touch.Touched += id => touched.Add(id);
            touched.Clear();
            cursor.Clear();
            blocked = false;
            avatar = Vector3.zero;
            // Looking along +Z at height 1 from the avatar's position.
            ray = new Ray(new Vector3(0, 1, -2), Vector3.forward);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(touch.gameObject);
            reg.Clear();
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(ground);
        }

        static PrimData Prim(ulong id, float z, bool touchable, float size = 1f) => new PrimData
        {
            Id = id,
            Shape = PrimShape.Box,
            Material = PrimMaterial.Matte,
            Position = new Vector3(0, 1, z),
            Rotation = Quaternion.identity,
            Scale = Vector3.one * size,
            Color = Color.white,
            Solid = true,
            Scripted = touchable,
            Touchable = touchable,
        };

        void Frame(bool click = false, bool pointer = true) =>
            touch.Step(new TouchInputFrame { HasPointer = pointer, Pointer = new Vector2(100, 100), PrimaryPressed = click });

        [Test]
        public void TouchableObjectIsHighlightedWithAHandCursor()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            Frame();
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)1));
            Assert.That(reg.IsHovered(1), Is.True);
            Assert.That(touch.ShowsHandCursor, Is.True);
            Assert.That(cursor, Is.EqualTo(new[] { true }));
            var outline = reg.GetOutlineRenderer(1);
            Assert.That(outline, Is.Not.Null);
            Assert.That(outline.sharedMaterials, Is.EqualTo(PrimMaterials.GetHoverOutlineMaterials()));
            Assert.That(touched, Is.Empty, "no click, no touch");

            Frame();
            Assert.That(cursor, Is.EqualTo(new[] { true }), "the cursor is set once, not every frame");
        }

        [Test]
        public void NonTouchableObjectIsIgnored()
        {
            reg.Upsert(Prim(1, 4, touchable: false));
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(reg.IsHovered(1), Is.False);
            Assert.That(reg.GetOutlineRenderer(1), Is.Null);
            Assert.That(cursor, Is.Empty);
            Assert.That(touched, Is.Empty);
        }

        [Test]
        public void ClickRaisesTouchedOnceWithTheId()
        {
            reg.Upsert(Prim(7, 4, touchable: true));
            reg.Upsert(Prim(8, 30, touchable: true));
            Frame();
            Frame(click: true);
            Frame();
            Frame();
            Assert.That(touched, Is.EqualTo(new ulong[] { 7 }));
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 7, 7 }), "each click touches once");
        }

        [Test]
        public void ClickOnTheFirstFrameStillTouches()
        {
            reg.Upsert(Prim(3, 4, touchable: true));
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 3 }));
        }

        [Test]
        public void NearerNonTouchableObjectBlocks()
        {
            reg.Upsert(Prim(1, 6, touchable: true));
            reg.Upsert(Prim(2, 3, touchable: false));
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(touched, Is.Empty);

            // A non-solid prim (a trigger) still blocks: what you see in front is what you click.
            var p2 = Prim(2, 3, touchable: false);
            p2.Solid = false;
            reg.Upsert(p2);
            Frame(click: true);
            Assert.That(touched, Is.Empty);

            // Out of the way: the touchable one behind is reachable.
            p2.Position = new Vector3(5, 1, 3);
            reg.Upsert(p2);
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 1 }));
        }

        [Test]
        public void GroundBlocksButAvatarsDoNot()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            // An avatar capsule between the pointer and the object does not block.
            var avatarGo = new GameObject("Avatar");
            avatarGo.AddComponent<CapsuleCollider>();
            avatarGo.transform.position = new Vector3(0, 1, 0);
            try
            {
                Frame();
                Assert.That(touch.Hovered, Is.EqualTo((ulong?)1));
            }
            finally
            {
                Object.DestroyImmediate(avatarGo);
            }

            // Looking at the object through the ground (from below): the ground is hit first.
            ray = new Ray(new Vector3(0, -5, 4), Vector3.up);
            Frame();
            Assert.That(touch.Hovered, Is.Null);
        }

        [Test]
        public void DistanceRuleMatchesTheServerAtTheEdge()
        {
            var eye = new Vector3(0, 1, 0);
            Assert.That(TouchController.DistanceTo(eye, Prim(1, 10.5f, true)), Is.EqualTo(10f).Within(1e-5f));
            Assert.That(TouchController.DistanceTo(eye, Prim(1, 10.5f, true, size: 4)), Is.EqualTo(8.5f).Within(1e-5f), "less half the largest scale");
            var tall = Prim(1, 10.5f, true);
            tall.Scale = new Vector3(1, 7, 2);
            Assert.That(TouchController.DistanceTo(eye, tall), Is.EqualTo(7f).Within(1e-5f));
            Assert.That(TouchController.DistanceTo(new Vector3(0, 1, 0.2f), Prim(1, 0, true)), Is.EqualTo(0f), "never below zero");

            avatar = new Vector3(0, 1, 0);
            Assert.That(touch.TouchDistance, Is.EqualTo(10f), "default as the server's");
            // Exactly at the limit: centre 10.5 m away, half size 0.5 m.
            reg.Upsert(Prim(1, 10.5f, touchable: true));
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 1 }), "at the edge is in reach");

            // Just beyond it.
            reg.Upsert(Prim(1, 10.52f, touchable: true));
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(touched, Is.EqualTo(new ulong[] { 1 }), "beyond the edge is not");

            // A larger object reaches further.
            reg.Upsert(Prim(1, 12f, touchable: true, size: 4));
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 1, 1 }));

            // The distance is settable, and measured from the reference position, not the camera ray.
            touch.TouchDistance = 5f;
            Frame(click: true);
            Assert.That(touched.Count, Is.EqualTo(2));
            avatar = new Vector3(0, 1, 6);
            Frame(click: true);
            Assert.That(touched.Count, Is.EqualTo(3));
        }

        [Test]
        public void HighlightFollowsTheAvatarMovingOutOfReach()
        {
            reg.Upsert(Prim(1, 8, touchable: true));
            Frame();
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)1));
            avatar = new Vector3(0, 0, -10);
            Frame();
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(reg.IsHovered(1), Is.False);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void BlockedPointerShowsNothingAndDoesNotTouch()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            Frame();
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)1));
            blocked = true;
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(reg.IsHovered(1), Is.False);
            Assert.That(touch.ShowsHandCursor, Is.False);
            Assert.That(touched, Is.Empty);
            blocked = false;
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 1 }));
        }

        [Test]
        public void NoPointerShowsNothing()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            Frame();
            Frame(click: true, pointer: false);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(touched, Is.Empty);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void PointerLeavingRestoresHighlightAndCursor()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            Frame();
            ray = new Ray(new Vector3(0, 1, -2), Vector3.left);
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(reg.IsHovered(1), Is.False);
            Assert.That(reg.GetOutlineRenderer(1), Is.Null);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
            Assert.That(touched, Is.Empty);
        }

        [Test]
        public void MovingBetweenTwoTouchablesKeepsTheHand()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            var p2 = Prim(2, 4, touchable: true);
            p2.Position = new Vector3(3, 1, 4);
            reg.Upsert(p2);
            var hovers = new List<ulong?>();
            touch.HoverChanged += h => hovers.Add(h);
            Frame();
            ray = new Ray(new Vector3(3, 1, -2), Vector3.forward);
            Frame();
            Assert.That(hovers, Is.EqualTo(new ulong?[] { 1, 2 }));
            Assert.That(reg.IsHovered(1), Is.False);
            Assert.That(reg.IsHovered(2), Is.True);
            Assert.That(cursor, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void ObjectThatStopsBeingTouchableIsReleasedAtOnce()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            Frame();
            reg.Upsert(Prim(1, 4, touchable: false));
            Assert.That(touch.Hovered, Is.Null, "without waiting for the next frame");
            Assert.That(reg.IsHovered(1), Is.False);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
            Frame(click: true);
            Assert.That(touched, Is.Empty);
        }

        [Test]
        public void RemovedObjectIsReleasedAtOnce()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            Frame();
            reg.Remove(1);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(touch.ShowsHandCursor, Is.False);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
            Frame(click: true);
            Assert.That(touched, Is.Empty);
        }

        [Test]
        public void HoverAndSelectionOutlinesShareOneRenderer()
        {
            reg.Upsert(Prim(1, 4, touchable: true));
            reg.SetHovered(1, true);
            var r = reg.GetOutlineRenderer(1);
            Assert.That(r.sharedMaterials, Is.EqualTo(PrimMaterials.GetHoverOutlineMaterials()));
            reg.SetHighlighted(1, true);
            Assert.That(reg.GetOutlineRenderer(1), Is.SameAs(r));
            Assert.That(r.sharedMaterials, Is.EqualTo(PrimMaterials.GetOutlineMaterials()), "selection wins");
            reg.SetHighlighted(1, false);
            Assert.That(reg.GetOutlineRenderer(1).sharedMaterials, Is.EqualTo(PrimMaterials.GetHoverOutlineMaterials()));
            reg.SetHovered(1, false);
            Assert.That(reg.GetOutlineRenderer(1), Is.Null);
            Assert.That(reg.GetGameObject(1).transform.childCount, Is.EqualTo(0));
        }

        [Test]
        public void HoverLeavesThePrimMaterialAlone([ValueSource(nameof(AllPresets))] PrimMaterial preset)
        {
            var p = Prim(1, 4, touchable: true);
            p.Material = preset;
            reg.Upsert(p);
            var go = reg.GetGameObject(1);
            reg.SetHovered(1, true);
            Assert.That(go.GetComponent<MeshRenderer>().sharedMaterial, Is.SameAs(PrimMaterials.Get(preset)));
            var block = new MaterialPropertyBlock();
            go.GetComponent<MeshRenderer>().GetPropertyBlock(block);
            Assert.That(block.GetFloat(PrimMaterials.HighlightId), Is.EqualTo(0f), "the body is not tinted");
            Assert.That(reg.GetOutlineRenderer(1), Is.Not.Null, "the outline is drawn around every preset");
        }

        static IEnumerable<PrimMaterial> AllPresets() => (PrimMaterial[])System.Enum.GetValues(typeof(PrimMaterial));

        [Test]
        public void HoverOutlineMaterialsLoadFromResources()
        {
            var mats = PrimMaterials.GetHoverOutlineMaterials();
            Assert.That(mats.Length, Is.EqualTo(4), "mask, rim, band, inner line");
            var sel = PrimMaterials.GetOutlineMaterials();
            Assert.That(mats[0], Is.SameAs(sel[(int)PrimMaterials.OutlineLayer.Mask]));
            foreach (PrimMaterials.HoverLayer layer in System.Enum.GetValues(typeof(PrimMaterials.HoverLayer)))
            {
                var m = mats[(int)layer + 1];
                Assert.That(m, Is.SameAs(Resources.Load<Material>(PrimMaterials.HoverOutlineLayerPath(layer))), "a real asset: " + layer);
                Assert.That(m.shader.name, Is.EqualTo(PrimMaterials.OutlineShaderName));
            }
            for (int i = 1; i < mats.Length; i++)
                Assert.That(mats[i].renderQueue, Is.GreaterThan(mats[i - 1].renderQueue), "drawn in order");

            var rim = mats[1 + (int)PrimMaterials.HoverLayer.Rim];
            var band = mats[1 + (int)PrimMaterials.HoverLayer.Band];
            var inner = mats[1 + (int)PrimMaterials.HoverLayer.Inner];
            // Clearly visible: a band wider than the selection's, framed by dark lines on both sides.
            Assert.That(band.GetFloat("_Grow"), Is.GreaterThan(sel[(int)PrimMaterials.OutlineLayer.Outer].GetFloat("_Grow")));
            Assert.That(rim.GetFloat("_Grow"), Is.GreaterThan(band.GetFloat("_Grow")));
            Assert.That(inner.GetFloat("_Grow"), Is.LessThan(band.GetFloat("_Grow") * 0.5f));
            Assert.That(band.GetColor("_OutlineColor").grayscale, Is.GreaterThan(0.6f), "a light band");
            Assert.That(rim.GetColor("_OutlineColor").grayscale, Is.LessThan(0.1f), "a dark rim");
            Assert.That(rim.GetColor("_OutlineColor").a, Is.InRange(0.3f, 0.9f), "a translucent rim");
            Assert.That(rim.GetFloat("_SrcBlend"), Is.EqualTo((float)UnityEngine.Rendering.BlendMode.SrcAlpha));
            Assert.That(inner.GetColor("_OutlineColor").grayscale, Is.LessThan(0.1f), "a dark inner line");
            Assert.That(band.GetFloat("_SrcBlend"), Is.EqualTo((float)UnityEngine.Rendering.BlendMode.One), "the band is opaque");
            Assert.That(band.GetFloat("_DstBlend"), Is.EqualTo((float)UnityEngine.Rendering.BlendMode.Zero));
            // The assets match what the code would build.
            foreach (PrimMaterials.HoverLayer layer in System.Enum.GetValues(typeof(PrimMaterials.HoverLayer)))
            {
                var built = new Material(Shader.Find(PrimMaterials.OutlineShaderName));
                PrimMaterials.ConfigureHoverOutline(built, layer);
                var asset = mats[(int)layer + 1];
                foreach (var prop in new[] { "_Grow", "_MinWidth", "_SrcBlend", "_DstBlend", "_StencilComp", "_PulseAmount" })
                    Assert.That(asset.GetFloat(prop), Is.EqualTo(built.GetFloat(prop)).Within(1e-4f), layer + " " + prop);
                Assert.That(asset.renderQueue, Is.EqualTo(built.renderQueue), layer + " queue");
                Object.DestroyImmediate(built);
            }
        }

        [Test]
        public void HandCursorTexture()
        {
            var t = HandCursor.Texture;
            Assert.That(t, Is.SameAs(HandCursor.Texture), "made once");
            Assert.That(t.width, Is.EqualTo(HandCursor.Size));
            Assert.That(t.height, Is.EqualTo(HandCursor.Size));
            Assert.That(t.format, Is.EqualTo(TextureFormat.RGBA32));
            Assert.That(t.isReadable, Is.True);
            Assert.That(t.mipmapCount, Is.EqualTo(1));
            var px = t.GetPixels32();
            int opaque = 0, white = 0, dark = 0;
            foreach (var c in px)
            {
                if (c.a > 200) opaque++;
                if (c.a > 200 && c.r > 200) white++;
                if (c.a > 200 && c.r < 60) dark++;
            }
            Assert.That(opaque, Is.InRange(150, 700), "a hand, not a block");
            Assert.That(white, Is.GreaterThan(100));
            Assert.That(dark, Is.GreaterThan(60), "outlined");
            // The hotspot is at the fingertip: opaque just below it, transparent at the corners.
            var hs = HandCursor.Hotspot;
            Assert.That(t.GetPixel((int)hs.x, HandCursor.Size - 1 - (int)hs.y - 2).a, Is.GreaterThan(0.5f));
            Assert.That(t.GetPixel(0, 0).a, Is.EqualTo(0f));
            Assert.That(t.GetPixel(HandCursor.Size - 1, HandCursor.Size - 1).a, Is.EqualTo(0f));
        }
    }
}
