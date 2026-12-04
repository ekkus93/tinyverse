using System.Collections;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The open-water test wired into <see cref="Tinyverse.Avatars.AvatarWater"/> for a "water" ground.</summary>
    public sealed class OpenWaterTests
    {
        GameObject root;
        ObjectRegistry objects;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("OpenWaterTests");
            objects = new ObjectRegistry(root.transform);
        }

        [TearDown]
        public void TearDown()
        {
            objects.Clear();
            Object.Destroy(root);
        }

        static PrimData Disc(ulong id, Vector3 position, Vector3 scale, bool solid) => new PrimData
        {
            Id = id,
            Name = solid ? "beach" : "shallows",
            Shape = PrimShape.Cylinder,
            Position = position,
            Rotation = Quaternion.identity,
            Scale = scale,
            Color = Color.white,
            Solid = solid,
        };

        [UnityTest]
        public IEnumerator TheSeaOverTerrainIsWhereTheBedIsDeepEnough()
        {
            // A shore rising along +x: 4 m under the sea at x = -32, 4 m above it at x = 32 (0.125 m per metre).
            var h = new float[65 * 65];
            for (int k = 0; k < h.Length; k++) h[k] = -4f + (k % 65) * 0.125f;
            var terrain = new TerrainMap(65, 64f, h);
            // A jetty over deep water at x = -20.
            objects.Upsert(Disc(1, new Vector3(-20f, -0.05f, 0f), new Vector3(3f, 0.1f, 3f), true));
            yield return new WaitForFixedUpdate();
            Physics.SyncTransforms();

            Assert.That(OpenWater.SeaAt(new Vector3(-10f, 0f, 0f), terrain, objects), Is.EqualTo(0f), "deep water: swim at the surface");
            Assert.That(OpenWater.SeaAt(new Vector3(-25f, -1.5f, 0f), terrain, objects), Is.EqualTo(0f), "under the surface, above the bed (-3.1 m): float up");
            Assert.That(OpenWater.SeaAt(new Vector3(-25f, -3.5f, 0f), terrain, objects), Is.Null, "under the bed");
            Assert.That(OpenWater.SeaAt(new Vector3(-1f, 0f, 0f), terrain, objects), Is.Null, "the bed 0.125 m down: wading");
            Assert.That(OpenWater.SeaAt(new Vector3(5f, 0.6f, 0f), terrain, objects), Is.Null, "on the beach");
            Assert.That(OpenWater.SeaAt(new Vector3(-10f, 1f, 0f), terrain, objects), Is.Null, "in the air");
            Assert.That(OpenWater.SeaAt(new Vector3(-20f, 0f, 0f), terrain, objects), Is.Null, "on the jetty");

            var surface = OpenWater.SurfaceOverTerrain(objects, terrain, true, _ => false);
            Assert.That(surface(new Vector3(-10f, 0f, 0f)), Is.EqualTo(0f));
            var dry = OpenWater.SurfaceOverTerrain(objects, terrain, false, _ => false);
            Assert.That(dry(new Vector3(-10f, -2f, 0f)), Is.Null, "no sea on a land ground: low terrain is dry");
        }

        [UnityTest]
        public IEnumerator SolidObjectsAreLandAndPaintedWaterIsWater()
        {
            // A solid sand disc around x = 10 and a non-solid disc of shallows around x = -10, a few centimetres thick.
            objects.Upsert(Disc(1, new Vector3(10f, 0.017f, 0f), new Vector3(8f, 0.034f, 8f), true));
            objects.Upsert(Disc(2, new Vector3(-10f, 0.005f, 0f), new Vector3(8f, 0.01f, 8f), false));
            yield return new WaitForFixedUpdate();
            Physics.SyncTransforms();

            Assert.That(OpenWater.At(new Vector3(0f, 0f, 0f), objects), Is.True, "the open sea");
            Assert.That(OpenWater.At(new Vector3(-10f, 0f, 0f), objects), Is.True, "painted shallows are still water");
            Assert.That(OpenWater.At(new Vector3(10f, 0.034f, 0f), objects), Is.False, "standing on the sand");
            Assert.That(OpenWater.At(new Vector3(0f, 2f, 0f), objects), Is.False, "in the air over the sea");
            Assert.That(OpenWater.At(new Vector3(10f, 2f, 0f), objects), Is.False, "in the air over the sand");

            Assert.That(OpenWater.For("water", objects), Is.Not.Null);
            Assert.That(OpenWater.For("grass", objects), Is.Null, "no sea, nobody swims");
            Assert.That(OpenWater.For("", objects), Is.Null);
        }

        static PrimData Prim(ulong id, string name, PrimShape shape, Vector3 position, Vector3 scale, bool water, bool solid = true,
            Quaternion? rotation = null) => new PrimData
        {
            Id = id,
            Name = name,
            Shape = shape,
            Position = position,
            Rotation = rotation ?? Quaternion.identity,
            Scale = scale,
            Color = new Color(0.2f, 0.45f, 0.8f, 0.6f),
            Material = PrimMaterial.Glass,
            Solid = solid,
            Water = water,
        };

        GameObject Ground()
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
            g.name = "Ground";
            g.transform.SetParent(root.transform, false);
            g.transform.position = new Vector3(0f, -0.5f, 0f);
            g.transform.localScale = new Vector3(200f, 1f, 200f);
            return g;
        }

        [UnityTest]
        public IEnumerator WaterObjectsHaveASurface_StonesInThemAreLand()
        {
            var ground = Ground();
            // A pond (solid, but water never blocks), a stepping stone in it, a water ball, a tilted water slab,
            // a shallow puddle and a plain solid box.
            objects.Upsert(Prim(1, "pond", PrimShape.Box, new Vector3(0f, 0.3f, 0f), new Vector3(6f, 0.6f, 6f), true));
            objects.Upsert(Prim(2, "stone", PrimShape.Cylinder, new Vector3(2f, 0.3f, 0f), new Vector3(1f, 0.6f, 1f), false));
            objects.Upsert(Prim(3, "ball", PrimShape.Sphere, new Vector3(20f, 1f, 0f), new Vector3(2f, 2f, 2f), true, solid: false));
            objects.Upsert(Prim(4, "slab", PrimShape.Box, new Vector3(-20f, 0.5f, 0f), new Vector3(4f, 1f, 4f), true,
                rotation: Quaternion.Euler(0f, 0f, 20f)));
            objects.Upsert(Prim(5, "puddle", PrimShape.Box, new Vector3(0f, 0.05f, 20f), new Vector3(3f, 0.1f, 3f), true));
            objects.Upsert(Prim(6, "box", PrimShape.Box, new Vector3(0f, 0.5f, -20f), new Vector3(1f, 1f, 1f), false));
            yield return new WaitForFixedUpdate();
            Physics.SyncTransforms();

            Assert.That(objects.WaterCount, Is.EqualTo(4));
            Assert.That(objects.GetGameObject(1).GetComponent<Collider>().isTrigger, Is.True, "water never blocks, solid or not");
            Assert.That(objects.GetGameObject(2).GetComponent<Collider>().isTrigger, Is.False, "the stone is solid");

            float? At(float x, float y, float z) => OpenWater.SurfaceAt(new Vector3(x, y, z), objects, ground);
            Assert.That(At(0f, 0f, 0f), Is.EqualTo(0.6f).Within(1e-3f), "on the pond's floor: its top");
            Assert.That(At(0f, 0.6f, 0f), Is.EqualTo(0.6f).Within(1e-3f), "at the surface");
            Assert.That(At(-2.5f, 0.7f, 2.5f), Is.EqualTo(0.6f).Within(1e-3f), "just above it");
            Assert.That(At(0f, 0.8f, 0f), Is.Null, "above the band");
            Assert.That(At(4f, 0f, 0f), Is.Null, "beside the pond");
            Assert.That(At(2f, 0.6f, 0f), Is.Null, "on the stepping stone: land");
            Assert.That(At(2f, 0f, 0f), Is.Null, "under the stone too");
            Assert.That(At(1.2f, 0.6f, 0f), Is.EqualTo(0.6f).Within(1e-3f), "next to the stone: water");

            // A ball: the surface is its highest point above the feet.
            Assert.That(At(20f, 0.5f, 0f), Is.EqualTo(2f).Within(0.02f), "the top of the ball");
            Assert.That(At(20.5f, 1f, 0f), Is.EqualTo(1f + Mathf.Sqrt(0.75f)).Within(0.02f), "off-centre, lower");
            Assert.That(At(20f, -0.2f, 0f), Is.Null, "under the ball, not in it");
            // A tilted slab: the surface follows the slope.
            float high = At(-19f, 0.5f, 0f) ?? float.NaN, low = At(-21f, 0.5f, 0f) ?? float.NaN;
            Assert.That(high, Is.GreaterThan(low + 0.5f), "the surface of a tilted box slopes");

            // Too shallow to swim: the ground is land there. Where the ground is the sea it is not.
            Assert.That(At(0f, 0f, 20f), Is.Null, "a puddle is waded");
            Assert.That(OpenWater.SurfaceAt(new Vector3(0f, 0f, 20f), objects, (GameObject)null), Is.EqualTo(0.1f).Within(1e-3f), "over the sea");
            Assert.That(At(0f, 1f, -20f), Is.Null, "a plain box is not water");

            // Clearing the flag makes it solid again; deleting it forgets it.
            var dry = Prim(1, "pond", PrimShape.Box, new Vector3(0f, 0.3f, 0f), new Vector3(6f, 0.6f, 6f), false);
            objects.Upsert(dry);
            Physics.SyncTransforms();
            Assert.That(objects.GetGameObject(1).GetComponent<Collider>().isTrigger, Is.False);
            Assert.That(At(0f, 0f, 0f), Is.Null, "drained");
            Assert.That(objects.WaterCount, Is.EqualTo(3));
            objects.Remove(3);
            Assert.That(objects.WaterCount, Is.EqualTo(2));
            Assert.That(OpenWater.SurfaceFor(objects, ground), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator TheLocalAvatarSwimsInAPondAndStandsOnItsSteppingStone()
        {
            var ground = Ground();
            objects.Upsert(Prim(1, "pond", PrimShape.Box, new Vector3(0f, 0.3f, 0f), new Vector3(6f, 0.6f, 6f), true));
            // The stone's top is 5 cm under the surface: standing on it, the feet are in the water but on land.
            objects.Upsert(Prim(2, "stone", PrimShape.Cylinder, new Vector3(-1.5f, 0.275f, 0f), new Vector3(1.2f, 0.55f, 1.2f), false));
            yield return new WaitForFixedUpdate();
            Physics.SyncTransforms();
            Time.captureDeltaTime = 1f / 60f;
            Avatars.AvatarWater.Surface = OpenWater.SurfaceFor(objects, ground);
            var avatar = Avatars.LocalAvatar.Create("Swimmer", Avatars.AvatarLook.Default, Avatars.MoveLimits.Default,
                new Avatars.AvatarPose(new Vector3(1.5f, 0.6f, 0f), 270f));
            var input = new Avatars.ScriptedAvatarInput();
            avatar.InputSource = input;
            avatar.ViewYaw = () => 0f;
            try
            {
                for (int i = 0; i < 60; i++) yield return null;
                Assert.That(avatar.IsSwimming, Is.True, "in the pond");
                Assert.That(avatar.transform.position.y, Is.EqualTo(0.6f).Within(0.01f), "at its surface");

                // Swim onto the stone: it stands there, a little lower, and is no longer swimming.
                input.Move = Vector2.left;
                for (int i = 0; i < 600 && avatar.transform.position.x > -1.5f; i++) yield return null;
                input.Reset();
                for (int i = 0; i < 60; i++) yield return null;
                var at = avatar.transform.position;
                Assert.That(avatar.IsSwimming, Is.False,
                    $"on the stepping stone (at {at.x:0.000}, {at.y:0.000}, {at.z:0.000}; surface {OpenWater.SurfaceAt(at, objects, ground)})");
                Assert.That(avatar.IsGrounded, Is.True);
                Assert.That(avatar.transform.position.y, Is.EqualTo(0.55f).Within(0.05f), "standing on the stone's top");
            }
            finally
            {
                Avatars.AvatarWater.Surface = null;
                Time.captureDeltaTime = 0f;
                Object.Destroy(avatar.gameObject);
            }
        }
    }
}
