using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Review pictures (R7.2) from the real session on the real server: a seated avatar with long hair, seen from
    /// close up and from a third-person camera, and hills meeting the sea, seen from the shore and from above.
    /// Runs only with a graphics device and when <c>TINYVERSE_REVIEW_DIR</c> names the folder to write to:
    /// <c>TINYVERSE_REVIEW_DIR=$PWD/tmp/review TMPDIR=$PWD/tmp Unity -batchmode -projectPath client -runTests
    /// -testPlatform PlayMode -testFilter ReviewPictureTests</c>.
    /// The outfit pictures cover every body in <c>tools/avatars/presets.json</c> (12), each asserted to carry the preset and
    /// outfit it is meant to show; the pond pictures are taken only once the avatar is swimming.
    /// </summary>
    public sealed class ReviewPictureTests
    {
        const int Width = 1280, Height = 720;
        const float GroundSize = 128f;
        /// <summary>How far the close outfit pictures are taken from the seated avatar's head (horizontally), in metres.</summary>
        const float CloseDistance = 2.9f;
        ServerFixture server;
        SessionHarness viewer;
        Observer pat;
        readonly System.Collections.Generic.List<GameObject> cameras = new System.Collections.Generic.List<GameObject>();
        readonly System.Collections.Generic.List<string> files = new System.Collections.Generic.List<string>();

        [TearDown]
        public void TearDown()
        {
            pat?.Dispose();
            viewer?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
            foreach (var go in cameras) if (go != null) UnityEngine.Object.Destroy(go);
            cameras.Clear();
            foreach (var f in files) if (File.Exists(f)) File.Delete(f);
            files.Clear();
            NameTag.ViewCamera = null;
        }

        static string ReviewDir()
        {
            string dir = Environment.GetEnvironmentVariable("TINYVERSE_REVIEW_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set TINYVERSE_REVIEW_DIR to render review pictures");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Directory.CreateDirectory(dir);
            return dir;
        }

        Camera MakeCamera(string name, Vector3 at, Vector3 lookAt)
        {
            var go = new GameObject(name);
            cameras.Add(go);
            var cam = go.AddComponent<Camera>();
            cam.fieldOfView = 50f;
            cam.farClipPlane = 600f;
            go.transform.position = at;
            go.transform.LookAt(lookAt);
            return cam;
        }

        /// <summary>Name tags face <see cref="NameTag.ViewCamera"/>; one frame lets them turn to this camera before its picture.</summary>
        static IEnumerator Facing(Camera cam)
        {
            NameTag.ViewCamera = cam;
            yield return null;
            yield return null;
        }

        static void Save(Camera cam, string path)
        {
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = prev;
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.Destroy(tex);
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(rt);
            Debug.Log("[ReviewPictures] wrote " + path);
        }

        static P.Color Rgb(float r, float g, float b) => new P.Color { R = r, G = g, B = b, A = 1f };

        static RemoteAvatar Find(SessionHarness v, string name) =>
            v.Session.RemoteAvatars.Values.FirstOrDefault(a => a.DisplayName == name);

        /// <summary>A water object (SPEC 18) at the origin, an avatar walking into it: standing in the water and swimming
        /// across it, one picture each from close up and from the side (R7.5).</summary>
        [UnityTest]
        public IEnumerator SwimmingAvatarInAPondFromClose()
        {
            string dir = ReviewDir();
            server = new ServerFixture("Pond Review", template: "empty");
            yield return server.Start();
            viewer = new SessionHarness();
            yield return viewer.Join(server.Url, "Viewer", "");
            pat = new Observer();
            yield return pat.Join(server.Url, "Pat", server.OwnerToken);

            var pond = pat.Conn.RequestAsync(new P.ClientMessage
            {
                ObjectCreate = new P.ObjectCreate
                {
                    Spec = new P.ObjectSpec
                    {
                        Name = "pond", Shape = P.Shape.Cylinder, Position = new P.Vec3 { X = 0, Y = 0.25f, Z = 0 },
                        Scale = new P.Vec3 { X = 7f, Y = 0.5f, Z = 7f }, Rotation = new P.Quat { X = 0, Y = 0, Z = 0, W = 1 },
                        Color = Rgb(0.25f, 0.5f, 0.61f), Material = P.Material.Glass, Water = true,
                    },
                },
            });
            yield return Wait.For(() => pond.IsCompleted, 15f, "the server to answer the pond");
            Assert.That(pond.Result.BodyCase, Is.EqualTo(P.ServerMessage.BodyOneofCase.ObjectCreated), pond.Result.ToString());

            // Walk in from the edge, to the middle, then across the pond.
            pat.Conn.MoveTo(new P.Vec3 { X = -4f, Y = 0f, Z = 0f });
            yield return Wait.For(() => Find(viewer, "Pat") is RemoteAvatar a && a.transform.position.x < -3.5f, 30f, "Pat to reach the pond's edge");
            pat.Conn.MoveTo(new P.Vec3 { X = 0f, Y = 0f, Z = 0f });
            yield return Wait.For(() => Find(viewer, "Pat") is RemoteAvatar a && HorizontalDistance(a.transform.position, Vector3.zero) < 0.5f, 30f, "Pat to reach the middle");
            // Treading water: the swimming clips have taken over from the walking ones (the blend takes 1 / SwimBlendRate).
            yield return Wait.For(() => PatFigure() is HumanFigure f && f.SwimShare > 0.999f
                && f.Player.Weights[(int)HumanClip.SwimIdle] > 0.99f, 15f, "Pat to tread water");
            AssertSwimming(PatFigure(), HumanClip.SwimIdle);

            Shoot("pond-standing", dir);
            pat.Conn.MoveTo(new P.Vec3 { X = 3f, Y = 0f, Z = 0f });
            // Mid-crossing: the stroke (SwimForward) carries most of the weight.
            yield return Wait.For(() => PatFigure() is HumanFigure f && Find(viewer, "Pat").transform.position.x > 0.8f
                && f.SwimShare > 0.999f && f.Player.Weights[(int)HumanClip.SwimForward] > 0.5f, 15f, "Pat to swim across the pond");
            AssertSwimming(PatFigure(), HumanClip.SwimForward);
            Shoot("pond-swimming", dir);
            yield return Wait.For(() => Find(viewer, "Pat") is RemoteAvatar a && HorizontalDistance(a.transform.position, new Vector3(3f, 0f, 0f)) < 0.5f, 30f, "Pat to cross the pond");
        }

        HumanFigure PatFigure() => Find(viewer, "Pat") is RemoteAvatar a ? a.GetComponentInChildren<HumanFigure>() : null;

        /// <summary>The figure is swimming, not walking or flying: all the weight is on the swimming clips and the given one leads.</summary>
        static void AssertSwimming(HumanFigure figure, HumanClip lead)
        {
            Assert.That(figure, Is.Not.Null, "Pat's figure");
            Assert.That(figure.SwimShare, Is.GreaterThan(0.999f), "the swimming clips carry the pose");
            Assert.That(figure.Player.Weights[(int)HumanClip.Walk] + figure.Player.Weights[(int)HumanClip.Hover]
                + figure.Player.Weights[(int)HumanClip.FlyForward], Is.LessThan(0.01f), "no walking or flying clip is drawn");
            Assert.That(figure.Player.Weights[(int)lead], Is.GreaterThan(lead == HumanClip.SwimIdle ? 0.99f : 0.5f), lead + " leads");
        }

        /// <summary>Distance on the ground, ignoring height (Pat floats at the surface).</summary>
        static float HorizontalDistance(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        /// <summary>Close and side pictures of Pat in the pond (her figure alone, as in <see cref="HideOtherFigures"/>).</summary>
        void Shoot(string name, string dir)
        {
            var pose = Find(viewer, "Pat").transform;
            HideOtherFigures(pose);
            Vector3 head = pose.position + Vector3.up * 0.9f;
            Camera front = MakeCamera(name + " front", head + pose.forward * 2.4f + Vector3.up * 0.3f, pose.position + Vector3.up * 0.2f);
            Save(front, Path.Combine(dir, "avatar-" + name + ".png"));
            Camera side = MakeCamera(name + " side", head + pose.right * 2.4f + Vector3.up * 0.3f, pose.position + Vector3.up * 0.2f);
            Save(side, Path.Combine(dir, "avatar-" + name + "-side.png"));
        }

        /// <summary>Hides every figure but the one under <paramref name="keep"/>: the viewer's own avatar stands on the
        /// same spot as a seated test avatar and would otherwise block the picture of it.</summary>
        static void HideOtherFigures(Transform keep)
        {
            foreach (var figure in UnityEngine.Object.FindObjectsByType<Tinyverse.Avatars.HumanFigure>(FindObjectsSortMode.None))
            {
                if (keep != null && figure.transform.IsChildOf(keep)) continue;
                foreach (var r in figure.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            }
        }

        [UnityTest]
        public IEnumerator SeatedAvatarWithLongHairFromCloseAndFromTheCamera()
        {
            string dir = ReviewDir();
            server = new ServerFixture("Seat Review", template: "empty");
            yield return server.Start();
            viewer = new SessionHarness();
            yield return viewer.Join(server.Url, "Viewer", "");
            pat = new Observer();
            // The owner, so that Pat may build a seat and sit; the viewer joins without a token.
            yield return pat.Join(server.Url, "Pat", server.OwnerToken);

            var chair = pat.Conn.RequestAsync(new P.ClientMessage
            {
                ObjectCreate = new P.ObjectCreate
                {
                    Spec = new P.ObjectSpec
                    {
                        Name = "chair", Shape = P.Shape.Box, Position = new P.Vec3 { X = 0, Y = 0.225f, Z = 0 },
                        Scale = new P.Vec3 { X = 0.5f, Y = 0.45f, Z = 0.5f }, Rotation = new P.Quat { X = 0, Y = 0, Z = 0, W = 1 },
                        Color = Rgb(0.55f, 0.36f, 0.2f), Material = P.Material.Matte, Seat = true,
                    },
                },
            });
            yield return Wait.For(() => chair.IsCompleted, 15f, "the server to answer the seat");
            Assert.That(chair.Result.BodyCase, Is.EqualTo(P.ServerMessage.BodyOneofCase.ObjectCreated), chair.Result.ToString());
            ulong seat = chair.Result.ObjectCreated.Object.Id;

            // A long-haired look, set before sitting so that the viewer draws it with the seat.
            pat.Conn.SetAppearance(new P.Appearance
            {
                BodyPreset = "feminine", HairStyle = "long", HairColor = Rgb(0.42f, 0.25f, 0.12f),
                BodyColor = Rgb(0.3f, 0.55f, 0.85f), SkinColor = Rgb(0.87f, 0.70f, 0.58f),
                TopColor = Rgb(0.85f, 0.35f, 0.4f), BottomColor = Rgb(0.2f, 0.22f, 0.28f), Outfit = "casual",
            });
            pat.Conn.Sit(seat);
            yield return Wait.For(() => Find(viewer, "Pat") is RemoteAvatar a && a.Look.HairStyle == "long"
                && a.CurrentPose.SeatedOn != 0, 15f, "the viewer to see Pat seated with long hair");
            // Let the sit pose settle for a moment before the picture.
            yield return Wait.Seconds(1.5f);

            var pose = Find(viewer, "Pat").transform;
            Vector3 head = pose.position + Vector3.up * 0.9f;
            Camera close = MakeCamera("Close", head + pose.forward * 1.6f + Vector3.up * 0.1f, head);
            string closePath = Path.Combine(dir, "avatar-seated-long-hair-close.png");
            yield return Facing(close);
            Save(close, closePath);

            Camera third = MakeCamera("Third", pose.position + pose.forward * 4.2f + Vector3.up * 2.1f, pose.position + Vector3.up * 0.8f);
            string thirdPath = Path.Combine(dir, "avatar-seated-third-person.png");
            yield return Facing(third);
            Save(third, thirdPath);

            Assert.That(File.Exists(closePath) && File.Exists(thirdPath), Is.True, "both pictures are written");
        }

        /// <summary>Every body of <c>tools/avatars/presets.json</c> (four presets, each in its casual clothes and its two
        /// outfits: 12), seated and seen from close up and from the side, one picture each (SPEC 5.2, M11.D).</summary>
        [UnityTest]
        public IEnumerator SeatedAvatarInEachFeminineOutfitFromClose()
        {
            string dir = ReviewDir();
            server = new ServerFixture("Outfit Review", template: "empty");
            yield return server.Start();
            viewer = new SessionHarness();
            yield return viewer.Join(server.Url, "Viewer", "");
            pat = new Observer();
            yield return pat.Join(server.Url, "Pat", server.OwnerToken);

            var chair = pat.Conn.RequestAsync(new P.ClientMessage
            {
                ObjectCreate = new P.ObjectCreate
                {
                    Spec = new P.ObjectSpec
                    {
                        Name = "chair", Shape = P.Shape.Box, Position = new P.Vec3 { X = 0, Y = 0.225f, Z = 0 },
                        Scale = new P.Vec3 { X = 0.5f, Y = 0.45f, Z = 0.5f }, Rotation = new P.Quat { X = 0, Y = 0, Z = 0, W = 1 },
                        Color = Rgb(0.55f, 0.36f, 0.2f), Material = P.Material.Matte, Seat = true,
                    },
                },
            });
            yield return Wait.For(() => chair.IsCompleted, 15f, "the server to answer the seat");
            Assert.That(chair.Result.BodyCase, Is.EqualTo(P.ServerMessage.BodyOneofCase.ObjectCreated), chair.Result.ToString());
            ulong seat = chair.Result.ObjectCreated.Object.Id;
            pat.Conn.Sit(seat);
            yield return Wait.For(() => Find(viewer, "Pat") is RemoteAvatar a && a.CurrentPose.SeatedOn != 0, 15f, "the viewer to see Pat seated");

            // Every body the presets offer: each preset in its casual clothes and in its two outfits, with its default hair.
            var looks = new[]
            {
                (preset: "feminine", outfit: "casual"), (preset: "feminine", outfit: "shorts"), (preset: "feminine", outfit: "formal"),
                (preset: "feminine_slim", outfit: "casual"), (preset: "feminine_slim", outfit: "shorts"), (preset: "feminine_slim", outfit: "formal"),
                (preset: "masculine", outfit: "casual"), (preset: "masculine", outfit: "sweater"), (preset: "masculine", outfit: "formal"),
                (preset: "masculine_heavy", outfit: "casual"), (preset: "masculine_heavy", outfit: "sweater"), (preset: "masculine_heavy", outfit: "formal"),
            };
            Assert.That(looks.Length, Is.EqualTo(12));
            var looksSeen = new System.Collections.Generic.HashSet<string>();
            foreach (var (preset, outfit) in looks)
            {
                string hair = preset.StartsWith("feminine") ? "long" : "short";
                pat.Conn.SetAppearance(new P.Appearance
                {
                    BodyPreset = preset, HairStyle = hair, HairColor = Rgb(0.42f, 0.25f, 0.12f),
                    BodyColor = Rgb(0.3f, 0.55f, 0.85f), SkinColor = Rgb(0.87f, 0.70f, 0.58f),
                    TopColor = Rgb(0.85f, 0.35f, 0.4f), BottomColor = Rgb(0.2f, 0.22f, 0.28f), Outfit = outfit,
                });
                yield return Wait.For(() => Find(viewer, "Pat") is RemoteAvatar a && a.Look.BodyPreset == preset && a.Look.Outfit == outfit, 15f,
                    "the viewer to see Pat as " + preset + " in the " + outfit + " outfit");
                yield return Wait.For(() => PatFigure() is HumanFigure f && f.Preset.Id == preset && f.Outfit.Id == outfit, 15f,
                    "Pat's figure to be built as " + preset + " in the " + outfit + " outfit");
                yield return Wait.Seconds(1.5f);
                var figure = PatFigure();
                Assert.That(figure.Preset.Id, Is.EqualTo(preset), "the figure's body");
                Assert.That(figure.Outfit.Id, Is.EqualTo(outfit), "the figure's outfit");
                Assert.That(figure.SitShare, Is.GreaterThan(0.99f), preset + " " + outfit + " is seated");
                looksSeen.Add(preset + "/" + outfit);

                var pose = Find(viewer, "Pat").transform;
                HideOtherFigures(pose);
                // Far enough and aimed low enough that the feet on the ground stay in the frame.
                Vector3 head = pose.position + Vector3.up * 0.9f;
                Vector3 aim = pose.position + Vector3.up * 0.4f;
                Camera close = MakeCamera("Close " + outfit, head + pose.forward * CloseDistance, aim);
                yield return Facing(close);
                // Every picture names its preset, so the slim and standard bodies are told apart by the file.
                string name = preset + "-" + outfit;
                Save(close, Path.Combine(dir, "avatar-seated-outfit-" + name + ".png"));

                // The same look from the side (the avatar's right), where a skirt or a sleeve pulled by the knees shows.
                Camera side = MakeCamera("Side " + outfit, head + pose.right * CloseDistance, aim);
                yield return Facing(side);
                Save(side, Path.Combine(dir, "avatar-seated-outfit-" + name + "-side.png"));
            }
            Assert.That(looksSeen.Count, Is.EqualTo(12), "twelve different bodies were pictured");
        }

        [UnityTest]
        public IEnumerator HillsMeetingTheSeaFromTheShoreAndFromAbove()
        {
            string dir = ReviewDir();
            server = new ServerFixture("Hills Review", template: "empty");
            string toml = Path.Combine(server.WorldDir, "world.toml");
            string text = File.ReadAllText(toml);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"^ground_size = .*$",
                $"ground_size = {GroundSize}\nground = \"water\"", System.Text.RegularExpressions.RegexOptions.Multiline);
            File.WriteAllText(toml, text);

            // Brightness is height: -4 m (black) to 6 m (white). The left side is sea; hills rise from its edge.
            const int N = 65;
            var picture = new Texture2D(N, N, TextureFormat.RGB24, false);
            for (int x = 0; x < N; x++)
                for (int y = 0; y < N; y++)
                {
                    float sea = 0.1f;
                    float hills = 0.5f + 0.5f * Mathf.Sin(x * 0.35f) * Mathf.Cos(y * 0.28f);
                    float blend = Mathf.Clamp01((x - 20f) / 8f);
                    float v = Mathf.Lerp(sea, hills, blend);
                    picture.SetPixel(x, y, new Color(v, v, v));
                }
            picture.Apply();
            string png = Path.Combine(Path.GetTempPath(), "hills-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            files.Add(png);
            File.WriteAllBytes(png, picture.EncodeToPNG());
            UnityEngine.Object.Destroy(picture);
            server.Tool("terrain", "import", server.WorldDir, png, "--height", "10", "--base", "-4", "--name", "hills");

            yield return server.Start();
            viewer = new SessionHarness();
            yield return viewer.Join(server.Url, "Viewer", "");
            yield return Wait.For(() => !viewer.Session.TerrainPending, 15f, "the terrain to arrive");
            yield return Wait.Seconds(1f);

            Camera shore = MakeCamera("Shore", new Vector3(20f, 2.5f, -22f), new Vector3(-6f, 1.5f, 8f));
            yield return Facing(shore);
            Save(shore, Path.Combine(dir, "hills-and-sea-from-shore.png"));

            Camera above = MakeCamera("Above", new Vector3(-34f, 30f, -44f), new Vector3(8f, 0f, 6f));
            yield return Facing(above);
            Save(above, Path.Combine(dir, "hills-and-sea-from-above.png"));
        }
    }
}
