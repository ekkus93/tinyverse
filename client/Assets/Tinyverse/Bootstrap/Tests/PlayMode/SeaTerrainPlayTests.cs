using System.Collections;
using System.IO;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A sea world with terrain (SPEC 23.2) on the real server: a beach that falls into the sea, built from a height
    /// map imported as a picture. The avatar walks off the land into the water, swims at the surface over the sea bed
    /// without a correction, and the terrain it stands on is the one the server walks on.
    /// </summary>
    public sealed class SeaTerrainPlayTests
    {
        const float GroundSize = 128f;
        ServerFixture server;
        SessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            server = new ServerFixture("Sea", template: "empty");
            string toml = Path.Combine(server.WorldDir, "world.toml");
            string text = File.ReadAllText(toml);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"^ground_size = .*$",
                $"ground_size = {GroundSize}\nground = \"water\"", System.Text.RegularExpressions.RegexOptions.Multiline);
            File.WriteAllText(toml, text);

            // A picture 65 pixels square: black on the left (x = -64 m), white on the right (x = 64 m).
            var picture = new Texture2D(65, 65, TextureFormat.RGB24, false);
            for (int x = 0; x < 65; x++)
                for (int y = 0; y < 65; y++)
                    picture.SetPixel(x, y, new Color(x / 64f, x / 64f, x / 64f));
            picture.Apply();
            string png = Path.Combine(Path.GetTempPath(), "sea-" + System.Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            File.WriteAllBytes(png, picture.EncodeToPNG());
            Object.Destroy(picture);
            // Heights -4 m (black) to 6 m (white): the sea covers the western half of the square.
            server.Tool("terrain", "import", server.WorldDir, png, "--height", "10", "--base", "-4", "--name", "sea");
            File.Delete(png);

            yield return server.Start();
            h = new SessionHarness();
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
        }

        [UnityTest]
        public IEnumerator Swimmer_WalksOffTheBeach_AndSwimsAtTheSurfaceWithoutACorrection()
        {
            yield return h.Join(server.Url, "Swimmer");
            var s = h.Session;
            yield return Wait.For(() => !s.TerrainPending, 10f, "the sea's terrain to arrive");
            var map = s.Environment.Terrain;
            Assert.That(map, Is.Not.Null, "the world has terrain");
            Assert.That(s.Environment.Ground.GetComponent<BoxCollider>().enabled, Is.False, "the sea is not walked on");
            Assert.That(s.LocalAvatar.WaitingForGround, Is.False);

            var start = s.LocalAvatar.transform.position;
            // West is the sea: the avatar looks along -x and runs until the sea bed is well below the surface.
            s.LocalAvatar.ViewYaw = () => -90f;
            h.Input.Run = true;
            h.Input.Move = new Vector2(0f, 1f);
            yield return Wait.For(() => Horizontal(s.LocalAvatar.transform.position - start) >= 40f, 45f, "walking 40 m west");
            h.Input.Move = Vector2.zero;
            h.Input.Run = false;
            yield return Wait.Seconds(1.5f);

            var at = s.LocalAvatar.transform.position;
            float bed = map.HeightAt(at.x, at.z);
            Assert.That(bed, Is.LessThan(-1f), "the avatar is over deep water");
            Assert.That(at.y, Is.EqualTo(0f).Within(0.15f), "swimming at the sea's surface, not on the bed");
            Assert.AreEqual(0, s.CorrectionCount, "the server accepted the swim: " + s.LastCorrectionReason);
        }

        static float Horizontal(Vector3 v) => new Vector2(v.x, v.z).magnitude;
    }
}
