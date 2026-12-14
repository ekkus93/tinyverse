using System.Collections;
using System.IO;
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
    /// The state kept for requests that ended without their reply is bounded where requests are admitted (A5): a
    /// request that would exceed the bound is not sent, so no admitted request ever loses its claim on a late reply.
    /// </summary>
    public sealed class UploadCapacitySessionTests
    {
        FakeSessionHarness h;
        string path;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            TextureAssets.Clear();
            h = new FakeSessionHarness { RequestTimeout = System.TimeSpan.FromSeconds(3) };
            yield return h.Join();
            var texture = new Texture2D(16, 16, TextureFormat.RGB24, false);
            texture.Apply();
            path = Path.Combine(Path.GetTempPath(), "upload-capacity-" + System.Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.Destroy(texture);
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            if (path != null && File.Exists(path)) File.Delete(path);
            TextureAssets.Clear();
        }

        static bool ControlsEnabled(BuildPanel panel) => panel.Root.Q<Button>("uploadImage").enabledSelf;

        const int Max = 1024; // SessionRequests.MaxUnresolved (internal)

        // One timed-out upload, then enough unanswered ones that every admitted request has timed out: the
        // link holds exactly Max unresolved requests.
        IEnumerator FillToCapacity()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "first", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            yield return Wait.For(() => ControlsEnabled(panel) && h.Session.AbandonedRequestCount == 1, 10f, "the first upload to time out");
            for (int i = 0; i < Max; i++) h.Session.UploadImage(path, "more" + i, panel);
            yield return Wait.For(() => h.Server.Of(Kind.AssetPut).Count >= Max, 30f, "the admitted uploads to be sent");
            yield return Wait.For(() => h.Session.AbandonedRequestCount == Max, 30f, "every admitted upload to time out");
        }

        [UnityTest]
        public IEnumerator AtCapacity_AnAttemptIsBlockedBeforeItIsSent_AndTheControlsStayResponsive()
        {
            var panel = h.UI.Build;
            yield return FillToCapacity();
            yield return Wait.For(() => ControlsEnabled(panel), 10f, "the controls");
            Assert.AreEqual(Max, h.Server.Of(Kind.AssetPut).Count, "the first upload and Max - 1 more were sent; the last attempt was held back");
            int notices = h.Session.Notices.Count;
            for (int i = 0; i < 3; i++) h.Session.UploadImage(path, "blocked" + i, panel);
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(Max, h.Server.Of(Kind.AssetPut).Count, "nothing more is sent");
            Assert.That(panel.UploadStatus, Does.Contain("Too many requests"));
            Assert.IsTrue(ControlsEnabled(panel), "the controls are not left busy");
            Assert.AreEqual(Max, h.Session.AbandonedRequestCount, "no claim was evicted");
            Assert.AreEqual(notices, h.Session.Notices.Count, "in the panel only");
        }

        [UnityTest]
        public IEnumerator AtCapacity_SettlingADifferentRequestMakesRoomForARetry_WhileTheOldestReplyIsOutstanding()
        {
            var panel = h.UI.Build;
            yield return FillToCapacity();
            uint oldest = h.Server.Of(Kind.AssetPut)[0].Seq;
            uint other = h.Server.Of(Kind.AssetPut)[1].Seq;
            int notices = h.Session.Notices.Count;

            // A different request's late reply frees one slot.
            h.Server.Send(new P.ServerMessage { ReplyTo = other, Ack = new P.Ack() });
            yield return Wait.For(() => h.Session.AbandonedRequestCount == Max - 1, 5f, "the other reply to free a slot");

            int puts = h.Server.Of(Kind.AssetPut).Count;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, puts + 1, _ => { });
            uint retry = h.Server.Of(Kind.AssetPut)[puts].Seq;
            Assert.IsFalse(ControlsEnabled(panel));

            // The oldest request's late Error arrives while the retry is pending.
            h.Server.Send(new P.ServerMessage { ReplyTo = oldest, Error = new P.Error { Code = P.ErrorCode.InvalidArgument, Message = "too slow" } });
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(notices, h.Session.Notices.Count, "no toast: " + string.Join(" | ", h.Session.Notices));
            Assert.That(panel.UploadStatus, Does.StartWith("Uploading brick"));
            Assert.IsFalse(ControlsEnabled(panel), "the retry still owns the controls");
            Assert.That(TextureAssets.Get("brick"), Is.Null);
            Assert.That(TextureAssets.Get("first"), Is.Null);

            h.Server.Send(new P.ServerMessage { ReplyTo = retry, Ack = new P.Ack() });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the retry to finish");
            Assert.That(panel.UploadStatus, Does.StartWith("Uploaded brick"));
            Assert.That(TextureAssets.Get("brick"), Is.Not.Null);
            Assert.That(TextureAssets.Get("first"), Is.Null, "only the retry's Ack changed the cache");
            Assert.AreEqual(notices, h.Session.Notices.Count);
            Assert.AreEqual(Max - 2, h.Session.AbandonedRequestCount, "the late Error and the other Ack each ended their claim");
        }

        [UnityTest]
        public IEnumerator AtCapacity_TheLinkEndingReleasesEveryClaim_AndAFreshSessionStartsEmpty()
        {
            var panel = h.UI.Build;
            yield return FillToCapacity();
            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.AbandonedRequestCount == 0, 10f, "the lost link to clear the claims");
            yield return Wait.For(() => h.Conn.State == Net.ConnectionState.Connected, 15f, "the reconnect");
            int puts = h.Server.Of(Kind.AssetPut).Count;
            h.Session.UploadImage(path, "again", panel);
            yield return h.WaitFor(Kind.AssetPut, puts + 1, _ => { });
            h.Server.Send(new P.ServerMessage { ReplyTo = h.Server.Of(Kind.AssetPut)[puts].Seq, Ack = new P.Ack() });
            yield return Wait.For(() => panel.UploadStatus.StartsWith("Uploaded again"), 5f, "an upload on the fresh link");

            yield return h.Rejoin();
            Assert.AreEqual(0, h.Session.AbandonedRequestCount, "a new session has its own request state");
        }
    }
}
