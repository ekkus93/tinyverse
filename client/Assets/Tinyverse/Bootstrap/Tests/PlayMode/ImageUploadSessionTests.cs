using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A picture uploaded from the build panel (SPEC 21.1) on the real server: a builder's upload is stored, read back
    /// byte for byte and cached, a name that is refused is never sent, and a visitor's upload is refused with the
    /// server's reason shown in the panel.
    /// </summary>
    public sealed class ImageUploadSessionTests
    {
        ServerFixture server;
        SessionHarness builder, visitor;
        Observer reader;
        readonly System.Collections.Generic.List<string> files = new System.Collections.Generic.List<string>();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            server = new ServerFixture("Pictures", template: "empty");
            // Joiners without a token are visitors, so the refusal test can use a plain join.
            string toml = Path.Combine(server.WorldDir, "world.toml");
            string text = File.ReadAllText(toml);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"^default_role = .*$", "default_role = \"visitor\"",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            File.WriteAllText(toml, text);
            yield return server.Start();
            builder = new SessionHarness();
            visitor = new SessionHarness();
            reader = new Observer();
        }

        [TearDown]
        public void TearDown()
        {
            reader?.Dispose();
            visitor?.Dispose();
            builder?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
            foreach (var f in files) if (File.Exists(f)) File.Delete(f);
            TextureAssets.Clear();
        }

        string WritePicture(int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            for (int x = 0; x < width; x++)
                for (int y = 0; y < height; y++)
                    texture.SetPixel(x, y, new Color(x / (float)width, y / (float)height, 0.5f));
            texture.Apply();
            string path = Path.Combine(Path.GetTempPath(), "upload-" + System.Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.Destroy(texture);
            files.Add(path);
            return path;
        }

        [UnityTest]
        public IEnumerator ABuildersPictureIsStoredOnTheServerAndCachedHere()
        {
            yield return builder.Join(server.Url, "Builder", server.OwnerToken);
            string path = WritePicture(64, 48);
            byte[] sent = File.ReadAllBytes(path);
            var panel = builder.UI.Build;

            builder.Session.UploadImage(path, "upload-test", panel);
            yield return Wait.For(() => panel.UploadStatus.StartsWith("Uploaded"), 15f, "the server to acknowledge the upload");
            Assert.That(TextureAssets.Get("upload-test"), Is.Not.Null, "the picture is decoded into this client's cache");
            Assert.That(panel.UploadStatus, Does.Contain("upload-test"));

            yield return reader.Join(server.Url, "Reader", "");
            var read = reader.Conn.RequestAsync(new P.ClientMessage { AssetGet = new P.AssetGet { Name = "upload-test" } });
            yield return Wait.For(() => read.IsCompleted, 15f, "the server to return the picture");
            Assert.That(read.Result.AssetData, Is.Not.Null);
            CollectionAssert.AreEqual(sent, read.Result.AssetData.Data.ToByteArray(), "the server holds the file as it was sent");
        }

        [UnityTest]
        public IEnumerator APictureChosenInThePanelIsSavedOnTheObject()
        {
            yield return builder.Join(server.Url, "Builder", server.OwnerToken);
            // The reader must build (it creates the frame), so it is a second builder with its own token. Joining with
            // the owner's token would remove the builder, since the world drops an older avatar of the same user.
            string helper = server.Tool("token", "create", "--name", "Helper", "--role", "builder", "--kind", "human", server.WorldDir);
            // The output has a line "token:   <hex>"; the token is shown only once, so it is read from here.
            string helperToken = helper.Split('\n', '\r').Select(l => l.Trim())
                .First(l => l.StartsWith("token:")).Substring("token:".Length).Trim();
            yield return reader.Join(server.Url, "Helper", helperToken);
            // Observer records creates and snapshots; this test needs the updates it is told about too.
            reader.Conn.ObjectUpdated += (m, _) => reader.Objects[m.Object.Id] = m.Object;
            var panel = builder.UI.Build;

            builder.Session.UploadImage(WritePicture(32, 32), "frame-art", panel);
            // Wait by hand so that a timeout reports the panel's status, which says why the upload did not finish.
            for (float waited = 0f; waited < 15f && !panel.UploadStatus.StartsWith("Uploaded"); waited += Time.unscaledDeltaTime)
                yield return null;
            Assert.That(panel.UploadStatus, Does.StartWith("Uploaded"), "the upload to be acknowledged");

            var created = reader.Conn.RequestAsync(new P.ClientMessage
            {
                ObjectCreate = new P.ObjectCreate
                {
                    Spec = new P.ObjectSpec
                    {
                        Name = "frame", Shape = P.Shape.Box, Position = new P.Vec3 { X = 0, Y = 1, Z = -3 },
                        Scale = new P.Vec3 { X = 2, Y = 2, Z = 0.1f }, Color = new P.Color { R = 1, G = 1, B = 1, A = 1 },
                        Material = P.Material.Matte,
                    },
                },
            });
            yield return Wait.For(() => created.IsCompleted, 15f, "the server to answer the create");
            // The reply says what happened: ObjectCreated on success, otherwise the refusal.
            Assert.That(created.Result.BodyCase, Is.EqualTo(P.ServerMessage.BodyOneofCase.ObjectCreated), created.Result.ToString());
            ulong id = created.Result.ObjectCreated.Object.Id;
            yield return Wait.For(() => builder.Session.Build.TryGetShownData(id, out _), 15f, "the builder to see the frame");

            builder.Session.Build.Select(id);
            yield return Wait.For(() => panel.HasSelection, 5f, "the frame to be selected in the panel");
            panel.CommitTexture("frame-art");

            yield return Wait.For(() => reader.Objects.TryGetValue(id, out var o) && o.Spec.Texture == "frame-art", 15f,
                "the server to store the picture on the frame");
            Assert.That(TextureAssets.Get("frame-art"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator AVisitorsUploadIsRefusedAndTheReasonIsShown()
        {
            yield return visitor.Join(server.Url, "Guest", "");
            string path = WritePicture(16, 16);
            var panel = visitor.UI.Build;

            visitor.Session.UploadImage(path, "guest-try", panel);
            yield return Wait.For(() => panel.UploadStatus.Length > 0 && !panel.UploadStatus.StartsWith("Uploading"),
                15f, "the server to refuse the upload");
            Assert.That(panel.UploadStatus, Does.Contain("visitors cannot upload images"));
            Assert.That(TextureAssets.Get("guest-try"), Is.Null, "a refused picture is not cached");
        }

        [UnityTest]
        public IEnumerator ABadNameIsRefusedBeforeAnythingIsSent()
        {
            yield return builder.Join(server.Url, "Builder", server.OwnerToken);
            string path = WritePicture(16, 16);
            var panel = builder.UI.Build;

            builder.Session.UploadImage(path, "Bad Name", panel);
            // The name is checked before the file is read or sent, so the reason is there at once.
            Assert.That(panel.UploadStatus, Does.Contain("1 to 32 characters"));
            Assert.That(TextureAssets.Get("Bad Name"), Is.Null);
            yield return null;
        }
    }
}
