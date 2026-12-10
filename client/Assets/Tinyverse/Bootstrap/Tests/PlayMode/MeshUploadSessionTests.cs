using System;
using System.Collections;
using System.IO;
using System.Text;
using NUnit.Framework;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// A GLB file uploaded from the build panel (SPEC 22.1, SPEC_ANDROID 8): the first bytes say it is a mesh, so it
    /// has the 1 MiB mesh limit instead of the picture limit and joins the mesh cache on Ack. Pictures are unchanged.
    /// </summary>
    public sealed class MeshUploadSessionTests
    {
        FakeSessionHarness h;
        string folder;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            TextureAssets.Clear();
            h = new FakeSessionHarness();
            yield return h.Join();
            folder = Path.Combine(Path.GetTempPath(), "mesh-upload-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            MeshAssets.Clear();
            TextureAssets.Clear();
        }

        BuildPanel Panel => h.UI.Build;

        string Write(string fileName, byte[] bytes)
        {
            string path = Path.Combine(folder, fileName);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        /// <summary>The one-triangle GLB with its JSON chunk padded with spaces, so the file is exactly <paramref name="total"/> bytes.</summary>
        internal static byte[] PaddedGlb(int total)
        {
            byte[] glb = MeshSessionTests.Glb();
            int jsonLength = BitConverter.ToInt32(glb, 12);
            int extra = total - glb.Length;
            Assert.That(extra, Is.GreaterThanOrEqualTo(0));
            Assert.That(extra % 4, Is.EqualTo(0), "chunks stay 4-byte aligned");
            var result = new byte[total];
            Array.Copy(glb, 0, result, 0, 20 + jsonLength);
            for (int i = 0; i < extra; i++) result[20 + jsonLength + i] = (byte)' ';
            Array.Copy(glb, 20 + jsonLength, result, 20 + jsonLength + extra, glb.Length - 20 - jsonLength);
            BitConverter.GetBytes(jsonLength + extra).CopyTo(result, 12);
            BitConverter.GetBytes((uint)total).CopyTo(result, 8);
            return result;
        }

        [UnityTest]
        public IEnumerator AGlbIsSentAsAnAssetAndJoinsTheMeshCacheOnAck()
        {
            byte[] glb = MeshSessionTests.Glb();
            h.Session.UploadImage(Write("Chair Model.glb", glb), "", Panel);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            Assert.That(put.AssetPut.Name, Is.EqualTo("chair-model"));
            Assert.That(put.AssetPut.Data.ToByteArray(), Is.EqualTo(glb));
            Assert.That(MeshAssets.Get("chair-model"), Is.Null, "nothing is cached before the Ack");

            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => Panel.UploadStatus.StartsWith("Uploaded"), 5f, "the upload to be acknowledged");
            Assert.That(MeshAssets.Get("chair-model"), Is.Not.Null, "the mesh cache has it, so objects show it at once");
            Assert.That(TextureAssets.Get("chair-model"), Is.Null, "it is not a picture");
            Assert.That(Panel.UploadStatus, Does.Not.Contain("Picture"));
            Assert.That(Panel.Root.Q<Button>("uploadImage").enabledSelf);
        }

        [UnityTest]
        public IEnumerator AGlbBetweenThePictureLimitAndTheMeshLimitIsAccepted()
        {
            int total = ImageUploadRules.MaxBytes + 4096; // over 512 KiB, under 1 MiB
            byte[] glb = PaddedGlb(total);
            h.Session.UploadImage(Write("big.glb", glb), "big", Panel);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            Assert.That(put.AssetPut.Data.Length, Is.EqualTo(total));
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => Panel.UploadStatus.StartsWith("Uploaded"), 5f, "the upload to be acknowledged");
            Assert.That(MeshAssets.Get("big"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator AGlbOfExactlyOneMiBIsSent_AndOneByteMoreIsRefusedBeforeSending()
        {
            h.Session.UploadImage(Write("max.glb", PaddedGlb(ImageUploadRules.MaxMeshBytes)), "max", Panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });

            var huge = new byte[ImageUploadRules.MaxMeshBytes + 1];
            Encoding.ASCII.GetBytes("glTF").CopyTo(huge, 0);
            h.Session.UploadImage(Write("huge.glb", huge), "huge", Panel);
            yield return FakeSessionHarness.Frames(3);
            Assert.That(Panel.UploadStatus, Is.EqualTo(ImageUploadRules.CheckSize(huge.Length, mesh: true)));
            Assert.That(Panel.UploadStatus, Does.Contain("1024 KiB"));
            Assert.That(h.Server.Of(Kind.AssetPut).Count, Is.EqualTo(1), "the oversize mesh is not sent");
        }

        [UnityTest]
        public IEnumerator ABrokenGlbThatTheServerAcksIsReportedAndNotCached()
        {
            var broken = new byte[64];
            Encoding.ASCII.GetBytes("glTF").CopyTo(broken, 0);
            h.Session.UploadImage(Write("broken.glb", broken), "broken", Panel);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => !Panel.UploadStatus.StartsWith("Uploading"), 5f, "the upload to end");
            Assert.That(Panel.UploadStatus, Does.Contain("cannot read"));
            Assert.That(MeshAssets.Get("broken"), Is.Null);
            Assert.That(Panel.Root.Q<Button>("uploadImage").enabledSelf, "the controls come back");
        }

        [UnityTest]
        public IEnumerator AGlbTheServerRefusesShowsTheServersReason()
        {
            h.Session.UploadImage(Write("bad.glb", MeshSessionTests.Glb()), "bad", Panel);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            h.Server.Send(new P.ServerMessage
            {
                ReplyTo = put.Seq,
                Error = new P.Error { Code = P.ErrorCode.Internal, Message = "the mesh has no triangles" },
            });
            yield return Wait.For(() => !Panel.UploadStatus.StartsWith("Uploading"), 5f, "the refusal to be shown");
            Assert.That(Panel.UploadStatus, Does.Contain("no triangles"));
            yield return null;
            Assert.That(h.Session.Notices, Has.None.Contains("no triangles"), "shown in the panel only, not also as a toast");
            Assert.That(MeshAssets.Get("bad"), Is.Null);
            Assert.That(Panel.Root.Q<Button>("uploadImage").enabledSelf);
        }

        [UnityTest]
        public IEnumerator ABadNameForAMeshIsRefusedBeforeSending_AndAPictureStillUsesItsLimit()
        {
            h.Session.UploadImage(Write("x.glb", MeshSessionTests.Glb()), "Bad Name", Panel);
            yield return FakeSessionHarness.Frames(2);
            Assert.That(Panel.UploadStatus, Does.StartWith("A mesh name is 1 to 32"));

            var big = new byte[ImageUploadRules.MaxBytes + 1];
            h.Session.UploadImage(Write("big.png", big), "big", Panel);
            yield return FakeSessionHarness.Frames(2);
            Assert.That(Panel.UploadStatus, Is.EqualTo(ImageUploadRules.CheckSize(big.Length)));
            Assert.That(h.Server.Of(Kind.AssetPut), Is.Empty);
        }

        [UnityTest]
        public IEnumerator APictureStillGoesToThePictureCache()
        {
            var t = new Texture2D(8, 8, TextureFormat.RGB24, false);
            t.Apply();
            byte[] png = t.EncodeToPNG();
            UnityEngine.Object.Destroy(t);
            h.Session.UploadImage(Write("pic.png", png), "", Panel);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => Panel.UploadStatus.StartsWith("Uploaded"), 5f, "the upload to be acknowledged");
            Assert.That(TextureAssets.Get("pic"), Is.Not.Null);
            Assert.That(MeshAssets.Get("pic"), Is.Null);
            Assert.That(Panel.UploadStatus, Does.Contain("Picture"));
        }
    }

    /// <summary>The same upload from Android's Choose... button, through the fake picker.</summary>
    public sealed class MeshUploadAndroidTests
    {
        FakeSessionHarness h;
        FakePicker picker;
        string folder;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            ClientPlatform.Override = RuntimePlatform.Android;
            picker = new FakePicker();
            h = new FakeSessionHarness { FilePicker = picker };
            yield return h.Join();
            folder = Path.Combine(Path.GetTempPath(), "mesh-picked-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            ClientPlatform.Override = null;
            h?.Dispose();
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            MeshAssets.Clear();
        }

        static void Click(Button b)
        {
            using (var e = NavigationSubmitEvent.GetPooled())
            {
                e.target = b;
                b.SendEvent(e);
            }
        }

        [UnityTest]
        public IEnumerator AGlbChosenOnAndroidIsUploadedAsAMesh_AndTheCopyIsDeleted()
        {
            var panel = h.UI.Build;
            Assert.That(panel.FilePickerMode);
            byte[] glb = MeshUploadSessionTests.PaddedGlb(ImageUploadRules.MaxBytes + 1024);
            string dir = Path.Combine(folder, "abc123");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "Rock Pile.glb");
            File.WriteAllBytes(path, glb);

            Click(panel.Root.Q<Button>("uploadChoose"));
            picker.Complete(PickResult.Picked(new PickedFile(path, "Rock Pile.glb")));
            Click(panel.Root.Q<Button>("uploadImage"));
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            Assert.That(put.AssetPut.Name, Is.EqualTo("rock-pile"));
            Assert.That(put.AssetPut.Data.ToByteArray(), Is.EqualTo(glb));
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => panel.UploadStatus.StartsWith("Uploaded"), 5f, "the upload to be acknowledged");
            yield return Wait.For(() => !File.Exists(path), 5f, "the copy to be deleted");
            Assert.That(MeshAssets.Get("rock-pile"), Is.Not.Null);
        }
    }

    /// <summary>A GLB from the panel to the real server, which checks it strictly (SPEC 22.4).</summary>
    public sealed class MeshUploadRealServerTests
    {
        ServerFixture server;
        SessionHarness builder;
        Observer reader;
        string folder;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            server = new ServerFixture("MeshUpload", template: "empty");
            yield return server.Start();
            builder = new SessionHarness();
            reader = new Observer();
            folder = Path.Combine(Path.GetTempPath(), "mesh-real-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            reader?.Dispose();
            builder?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            MeshAssets.Clear();
        }

        [UnityTest]
        public IEnumerator AValidGlbIsAcceptedStoredAndReadBack_AndABrokenOneIsRefused()
        {
            yield return builder.Join(server.Url, "Builder", server.OwnerToken);
            var panel = builder.UI.Build;
            byte[] glb = MeshUploadSessionTests.PaddedGlb(ImageUploadRules.MaxBytes + 4096);
            string path = Path.Combine(folder, "tri.glb");
            File.WriteAllBytes(path, glb);

            builder.Session.UploadImage(path, "tri", panel);
            for (float waited = 0f; waited < 15f && !panel.UploadStatus.StartsWith("Uploaded"); waited += Time.unscaledDeltaTime)
                yield return null;
            Assert.That(panel.UploadStatus, Does.StartWith("Uploaded"), "the server to accept the mesh");
            Assert.That(MeshAssets.Get("tri"), Is.Not.Null);

            yield return reader.Join(server.Url, "Reader", "");
            var read = reader.Conn.RequestAsync(new P.ClientMessage { AssetGet = new P.AssetGet { Name = "tri" } });
            yield return Wait.For(() => read.IsCompleted, 15f, "the server to return the mesh");
            CollectionAssert.AreEqual(glb, read.Result.AssetData.Data.ToByteArray());

            var broken = new byte[128];
            Encoding.ASCII.GetBytes("glTF").CopyTo(broken, 0);
            string brokenPath = Path.Combine(folder, "broken.glb");
            File.WriteAllBytes(brokenPath, broken);
            builder.Session.UploadImage(brokenPath, "broken", panel);
            for (float waited = 0f; waited < 15f && (panel.UploadStatus.StartsWith("Uploaded") || panel.UploadStatus.StartsWith("Uploading")); waited += Time.unscaledDeltaTime)
                yield return null;
            Assert.That(panel.UploadStatus, Does.Not.StartWith("Uploaded"));
            Assert.That(panel.UploadStatus, Is.Not.Empty);
            Assert.That(MeshAssets.Get("broken"), Is.Null);
        }
    }
}
