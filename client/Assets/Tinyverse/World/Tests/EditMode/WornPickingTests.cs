using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>Worn items in <see cref="TouchController"/>: a resolver names the collider's item, the click reports its id.</summary>
    public class WornPickingTests
    {
        GameObject root, wornGo;
        ObjectRegistry reg;
        TouchController touch;
        readonly List<ulong> touched = new List<ulong>();
        readonly List<ulong> wornTouched = new List<ulong>();
        Vector3 avatar, wearer;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("WornTestRoot");
            reg = new ObjectRegistry(root.transform);
            wornGo = new GameObject("WornShape");
            var box = wornGo.AddComponent<BoxCollider>();
            box.isTrigger = true;
            wornGo.transform.position = new Vector3(0, 1, 3);
            touch = TouchController.Create(reg, null, new ScriptedTouchInput());
            touch.PointerRay = _ => new Ray(new Vector3(0, 1, -2), Vector3.forward);
            touch.ReferencePosition = () => avatar;
            touch.ApplyCursor = _ => { };
            touch.WornResolver = Resolve;
            touch.Touched += touched.Add;
            touch.WornTouched += (id, _) => wornTouched.Add(id);
            avatar = Vector3.zero;
            wearer = new Vector3(0, 0, 3);
            touched.Clear();
            wornTouched.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(touch.gameObject);
            reg.Clear();
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(wornGo);
        }

        bool Resolve(Collider c, out ulong id, out Vector3 at, out uint member)
        {
            id = 77;
            at = wearer;
            member = 0;
            return c.gameObject == wornGo;
        }

        void Frame(bool click) =>
            touch.Step(new TouchInputFrame { HasPointer = true, Pointer = new Vector2(100, 100), PrimaryPressed = click });

        static PrimData Prim(ulong id, bool touchable) => new PrimData
        {
            Id = id, Shape = PrimShape.Box, Material = PrimMaterial.Matte, Position = new Vector3(0, 1, 1), Rotation = Quaternion.identity,
            Scale = Vector3.one, Color = Color.white, Solid = true, Scripted = touchable, Touchable = touchable,
        };

        [Test]
        public void AClickOnAWornItemReportsItsId_AndNotAsAnObject()
        {
            Frame(click: true);
            Assert.That(wornTouched, Is.EqualTo(new ulong[] { 77 }));
            Assert.That(touched, Is.Empty);
            Assert.That(touch.HoveredWorn, Is.EqualTo((ulong?)77));
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(touch.ShowsHandCursor, Is.True);
        }

        [Test]
        public void PickWorn_ReportsTheId_AndPickKeepsTheObjectPath()
        {
            var ray = new Ray(new Vector3(0, 1, -2), Vector3.forward);
            Assert.That(touch.PickWorn(ray), Is.EqualTo((ulong?)77));
            Assert.That(touch.Pick(ray), Is.Null);
        }

        [Test]
        public void ADistantWearerIsOutOfReach()
        {
            wearer = new Vector3(0, 0, 50);
            Frame(click: true);
            Assert.That(wornTouched, Is.Empty);
            Assert.That(touch.HoveredWorn, Is.Null);
            Assert.That(touch.ShowsHandCursor, Is.False);
        }

        [Test]
        public void ANearerPlainPrimHidesAWornItem()
        {
            reg.Upsert(Prim(1, false));
            Frame(click: true);
            Assert.That(wornTouched, Is.Empty);
        }

        [Test]
        public void WithoutAResolver_NothingWornIsPicked()
        {
            touch.WornResolver = null;
            Frame(click: true);
            Assert.That(wornTouched, Is.Empty);
        }

        [Test]
        public void AnObjectClickStillTouchesTheObject()
        {
            reg.Upsert(Prim(2, true));
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 2 }));
            Assert.That(wornTouched, Is.Empty);
        }
    }
}
