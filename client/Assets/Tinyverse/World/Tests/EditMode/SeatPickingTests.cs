using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>
    /// Seats in <see cref="TouchController"/>: they hover and click like touchable objects within the same reach; a
    /// click sits (also on an object that is a seat and touchable); the seat the avatar sits on is left alone; a seat
    /// someone else sits on is still offered (the server says no).
    /// </summary>
    public class SeatPickingTests
    {
        GameObject root, ground;
        ObjectRegistry reg;
        TouchController touch;
        readonly List<ulong> touched = new List<ulong>();
        readonly List<ulong> sits = new List<ulong>();
        readonly List<bool> cursor = new List<bool>();
        Ray ray;
        Vector3 avatar;
        bool blocked;
        ulong seatedOn;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("SeatTestRoot");
            reg = new ObjectRegistry(root.transform);
            ground = new GameObject("Ground");
            ground.AddComponent<BoxCollider>().size = new Vector3(200, 1, 200);
            ground.transform.position = new Vector3(0, -0.5f, 0);

            touch = TouchController.Create(reg, null, new ScriptedTouchInput());
            touch.PointerRay = _ => ray;
            touch.ReferencePosition = () => avatar;
            touch.IsPointerBlocked = () => blocked;
            touch.ApplyCursor = hand => cursor.Add(hand);
            touch.CurrentSeat = () => seatedOn;
            touch.Touched += touched.Add;
            touch.SitRequested += sits.Add;
            touched.Clear();
            sits.Clear();
            cursor.Clear();
            blocked = false;
            seatedOn = 0;
            avatar = Vector3.zero;
            ray = new Ray(new Vector3(0, 0.5f, -2), Vector3.forward);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(touch.gameObject);
            reg.Clear();
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(ground);
        }

        static PrimData Chair(ulong id, float z, bool seat = true, bool touchable = false) => new PrimData
        {
            Id = id,
            Name = "chair",
            Shape = PrimShape.Box,
            Material = PrimMaterial.Matte,
            Position = new Vector3(0, 0.5f, z),
            Rotation = Quaternion.identity,
            Scale = new Vector3(0.5f, 1f, 0.5f),
            Color = Color.white,
            Solid = true,
            Seat = seat,
            Scripted = touchable,
            Touchable = touchable,
        };

        void Frame(bool click = false, bool pointer = true) =>
            touch.Step(new TouchInputFrame { HasPointer = pointer, Pointer = new Vector2(100, 100), PrimaryPressed = click });

        [Test]
        public void ASeatHoversWithTheOutlineAndHand_AndAClickSits()
        {
            reg.Upsert(Chair(1, 3));
            Frame();
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)1));
            Assert.That(reg.IsHovered(1), Is.True);
            Assert.That(reg.GetOutlineRenderer(1).sharedMaterials, Is.EqualTo(PrimMaterials.GetHoverOutlineMaterials()));
            Assert.That(cursor, Is.EqualTo(new[] { true }));
            Frame(click: true);
            Assert.That(sits, Is.EqualTo(new ulong[] { 1 }));
            Assert.That(touched, Is.Empty, "a plain seat is not touched");
        }

        [Test]
        public void ASeatThatIsTouchableToo_Sits()
        {
            reg.Upsert(Chair(2, 3, seat: true, touchable: true));
            Frame(click: true);
            Assert.That(sits, Is.EqualTo(new ulong[] { 2 }));
            Assert.That(touched, Is.Empty, "the click sits instead of touching");
        }

        [Test]
        public void TouchableObjectsAreStillTouched()
        {
            reg.Upsert(Chair(3, 3, seat: false, touchable: true));
            Frame(click: true);
            Assert.That(touched, Is.EqualTo(new ulong[] { 3 }));
            Assert.That(sits, Is.Empty);
        }

        [Test]
        public void ATakenSeatIsStillClickable_TheServerRefuses()
        {
            // The picker knows nothing of who sits where: someone else's seat is offered like any other.
            reg.Upsert(Chair(4, 3));
            seatedOn = 0;
            Frame(click: true);
            Assert.That(sits, Is.EqualTo(new ulong[] { 4 }));
        }

        [Test]
        public void TheOwnSeatIsIgnored_UnlessItIsTouchable()
        {
            reg.Upsert(Chair(5, 3));
            seatedOn = 5;
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null, "no outline on the seat you sit on");
            Assert.That(cursor, Is.Empty);
            Assert.That(sits, Is.Empty, "clicking it does nothing");
            Assert.That(touched, Is.Empty);

            reg.Upsert(Chair(5, 3, seat: true, touchable: true));
            Frame(click: true);
            Assert.That(sits, Is.Empty);
            Assert.That(touched, Is.EqualTo(new ulong[] { 5 }), "a touchable seat you sit on is touched");
        }

        [Test]
        public void SittingDownReleasesTheHighlightOfTheSeat()
        {
            reg.Upsert(Chair(6, 3));
            Frame();
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)6));
            seatedOn = 6;
            Frame();
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(reg.IsHovered(6), Is.False);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void ASeatOutOfReachIsNotOffered()
        {
            reg.Upsert(Chair(7, 30));
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(sits, Is.Empty);
            avatar = new Vector3(0f, 0f, 25f);
            Frame(click: true);
            Assert.That(sits, Is.EqualTo(new ulong[] { 7 }), "walking closer brings it in reach");
        }

        [Test]
        public void ABlockedPointerDoesNotSit()
        {
            reg.Upsert(Chair(8, 3));
            blocked = true;
            Frame(click: true);
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(sits, Is.Empty);
            blocked = false;
            Frame(click: true, pointer: false);
            Assert.That(sits, Is.Empty, "no pointer (mouse-look)");
        }

        [Test]
        public void InBuildModeNothingSits()
        {
            reg.Upsert(Chair(9, 3));
            touch.enabled = false; // build mode
            Frame(click: true);
            Assert.That(sits, Is.Empty);
            Assert.That(touch.Hovered, Is.Null);
            touch.enabled = true;
            Frame();
            Frame(click: true);
            Assert.That(sits, Is.EqualTo(new ulong[] { 9 }), "out of build mode, a click sits again");
        }

        [Test]
        public void ASeatThatStopsBeingOneIsReleased()
        {
            reg.Upsert(Chair(10, 3));
            Frame();
            Assert.That(touch.Hovered, Is.EqualTo((ulong?)10));
            reg.Upsert(Chair(10, 3, seat: false));
            Assert.That(touch.Hovered, Is.Null);
            Assert.That(cursor, Is.EqualTo(new[] { true, false }));
        }
    }
}
