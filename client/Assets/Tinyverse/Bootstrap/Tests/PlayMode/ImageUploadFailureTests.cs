using System.Collections;
using System.IO;
using System.Linq;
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
    /// The server acknowledges an upload only after its database commits (SPEC_REVIEW_FOLLOWUP 4). When it cannot
    /// store the picture it answers with an error: the Build panel shows the refusal, does not cache the picture, does
    /// not call it stored, and gives the upload controls back so the user can try again.
    /// </summary>
    public sealed class ImageUploadFailureTests
    {
        FakeSessionHarness h;
        string path;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            TextureAssets.Clear();
            h = new FakeSessionHarness();
            yield return h.Join();
            var texture = new Texture2D(16, 16, TextureFormat.RGB24, false);
            texture.Apply();
            path = Path.Combine(Path.GetTempPath(), "upload-failure-" + System.Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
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

        [UnityTest]
        public IEnumerator AFailedStoreIsShownNotCachedAndTheControlsComeBack()
        {
            var panel = h.UI.Build;
            Assert.IsTrue(ControlsEnabled(panel));
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            Assert.IsFalse(ControlsEnabled(panel), "busy while the server has not answered");
            Assert.That(TextureAssets.Get("brick"), Is.Null, "nothing is cached before the Ack");

            h.Server.Send(new P.ServerMessage
            {
                ReplyTo = h.Server.Of(Kind.AssetPut)[0].Seq,
                Error = new P.Error { Code = P.ErrorCode.Internal, Message = "the server could not store the asset brick; nothing was changed, try again" },
            });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the upload controls to come back");
            Assert.That(panel.UploadStatus, Does.Contain("could not store the asset brick"));
            Assert.That(panel.UploadStatus, Does.Not.StartWith("Uploaded"));
            Assert.That(TextureAssets.Get("brick"), Is.Null, "a refused picture is not cached");

            // Trying again is possible, and this time the Ack is believed.
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 2, _ => { });
            h.Server.Send(new P.ServerMessage { ReplyTo = h.Server.Of(Kind.AssetPut)[1].Seq, Ack = new P.Ack() });
            yield return Wait.For(() => panel.UploadStatus.StartsWith("Uploaded"), 5f, "the retry to be acknowledged");
            Assert.That(ControlsEnabled(panel));
            Assert.That(TextureAssets.Get("brick"), Is.Not.Null);
        }
    }
}

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// An upload the server never answers, or one whose connection drops, ends with one message in the panel (no
    /// toast), nothing cached and the controls back, so the user can try again (SPEC_ANDROID_REVIEW D6).
    /// </summary>
    public sealed class UploadTimeoutAndDropTests
    {
        FakeSessionHarness h;
        string path;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            TextureAssets.Clear();
            h = new FakeSessionHarness { RequestTimeout = System.TimeSpan.FromSeconds(1) };
            yield return h.Join();
            var texture = new Texture2D(16, 16, TextureFormat.RGB24, false);
            texture.Apply();
            path = Path.Combine(Path.GetTempPath(), "upload-timeout-" + System.Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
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

        [UnityTest]
        public IEnumerator AnUnansweredUploadTimesOut_AndTheControlsComeBack()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            Assert.IsFalse(ControlsEnabled(panel));
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the upload to time out");
            Assert.That(panel.UploadStatus, Does.Contain("did not answer in time"));
            Assert.That(TextureAssets.Get("brick"), Is.Null);
            yield return null;
            Assert.That(h.Session.Notices, Has.None.Contains("did not answer"), "in the panel only");

            // A late Ack for the timed-out request changes nothing.
            h.Server.Send(new P.ServerMessage { ReplyTo = h.Server.Of(Kind.AssetPut)[0].Seq, Ack = new P.Ack() });
            yield return FakeSessionHarness.Frames(3);
            Assert.That(panel.UploadStatus, Does.Contain("did not answer in time"));
            Assert.That(TextureAssets.Get("brick"), Is.Null);
        }

        [UnityTest]
        public IEnumerator ALateErrorForATimedOutUpload_ReachesNeitherTheRetryNorAToast()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            uint first = h.Server.Of(Kind.AssetPut)[0].Seq;
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the first upload to time out");
            int notices = h.Session.Notices.Count;

            // The retry is pending when the first request's refusal finally arrives.
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 2, _ => { });
            uint retry = h.Server.Of(Kind.AssetPut)[1].Seq;
            Assert.AreNotEqual(first, retry);
            h.Server.Send(new P.ServerMessage
            {
                ReplyTo = first,
                Error = new P.Error { Code = P.ErrorCode.InvalidArgument, Message = "the upload was too slow" },
            });
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(notices, h.Session.Notices.Count, "no toast for the settled request: " + string.Join(" | ", h.Session.Notices));
            Assert.That(panel.UploadStatus, Does.StartWith("Uploading brick"), "the retry is still in flight");
            Assert.IsFalse(ControlsEnabled(panel), "the retry still owns the controls");
            Assert.That(TextureAssets.Get("brick"), Is.Null);

            // Only the retry's own Ack ends it and fills the cache.
            h.Server.Send(new P.ServerMessage { ReplyTo = retry, Ack = new P.Ack() });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the retry to finish");
            Assert.That(panel.UploadStatus, Does.StartWith("Uploaded brick"));
            Assert.That(TextureAssets.Get("brick"), Is.Not.Null);
            Assert.AreEqual(notices, h.Session.Notices.Count);

            // Errors that are not replies to a settled request still reach the toast.
            h.Server.Send(new P.ServerMessage { Error = new P.Error { Code = P.ErrorCode.PermissionDenied, Message = "not allowed" } });
            h.Server.Send(new P.ServerMessage { ReplyTo = retry + 1000, Error = new P.Error { Code = P.ErrorCode.NotFound, Message = "no such thing" } });
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(notices + 2, h.Session.Notices.Count, string.Join(" | ", h.Session.Notices));
        }

        // Uploads that succeed one after another on the link: each is an ordinary successful settlement.
        IEnumerator SettleUnrelatedUploads(int count)
        {
            var panel = h.UI.Build;
            int puts = h.Server.Of(Kind.AssetPut).Count;
            for (int i = 0; i < count; i++)
            {
                h.Session.UploadImage(path, "other" + i, panel);
                puts++;
                yield return h.WaitFor(Kind.AssetPut, puts, _ => { });
                h.Server.Send(new P.ServerMessage { ReplyTo = h.Server.Of(Kind.AssetPut)[puts - 1].Seq, Ack = new P.Ack() });
                yield return Wait.For(() => ControlsEnabled(panel), 5f, "unrelated upload " + i + " to finish");
            }
        }

        [UnityTest]
        public IEnumerator ALateErrorForATimedOutUpload_StaysQuiet_AfterManyUnrelatedRequestsSettle()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            uint first = h.Server.Of(Kind.AssetPut)[0].Seq;
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the first upload to time out");
            int notices = h.Session.Notices.Count;

            // More than the old 256-entry memory's worth of ordinary requests complete on the same link.
            yield return SettleUnrelatedUploads(270);
            Assert.AreEqual(1, h.Session.AbandonedRequestCount, "only the timed-out upload is still owed a reply");

            int puts = h.Server.Of(Kind.AssetPut).Count + 1;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, puts, _ => { });
            uint retry = h.Server.Of(Kind.AssetPut)[puts - 1].Seq;
            Assert.AreNotEqual(first, retry);
            h.Server.Send(new P.ServerMessage
            {
                ReplyTo = first,
                Error = new P.Error { Code = P.ErrorCode.InvalidArgument, Message = "the upload was too slow" },
            });
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(notices, h.Session.Notices.Count, "no toast for the old request: " + string.Join(" | ", h.Session.Notices));
            Assert.That(panel.UploadStatus, Does.StartWith("Uploading brick"), "the retry is still in flight");
            Assert.IsFalse(ControlsEnabled(panel), "the retry still owns the controls");
            Assert.That(TextureAssets.Get("brick"), Is.Null, "the cache changes only after the retry's Ack");
            Assert.AreEqual(0, h.Session.AbandonedRequestCount, "its reply came, so it is no longer remembered");

            h.Server.Send(new P.ServerMessage { ReplyTo = retry, Ack = new P.Ack() });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the retry to finish");
            Assert.That(panel.UploadStatus, Does.StartWith("Uploaded brick"));
            Assert.That(TextureAssets.Get("brick"), Is.Not.Null);
            Assert.AreEqual(notices, h.Session.Notices.Count);

            // The old request's claim is spent: an unrelated error for a seq nobody owns is shown again.
            h.Server.Send(new P.ServerMessage { ReplyTo = first, Error = new P.Error { Code = P.ErrorCode.NotFound, Message = "no such thing" } });
            h.Server.Send(new P.ServerMessage { Error = new P.Error { Code = P.ErrorCode.PermissionDenied, Message = "not allowed" } });
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(notices + 2, h.Session.Notices.Count, string.Join(" | ", h.Session.Notices));
        }

        [UnityTest]
        public IEnumerator ALateAck_EndsTheClaimOnATimedOutUpload()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the upload to time out");
            Assert.AreEqual(1, h.Session.AbandonedRequestCount);
            h.Server.Send(new P.ServerMessage { ReplyTo = h.Server.Of(Kind.AssetPut)[0].Seq, Ack = new P.Ack() });
            yield return Wait.For(() => h.Session.AbandonedRequestCount == 0, 5f, "the late Ack to end the claim");
            Assert.That(TextureAssets.Get("brick"), Is.Null);
        }

        [UnityTest]
        public IEnumerator OrdinaryRefusalsAndSuccesses_LeaveNothingBehind()
        {
            var panel = h.UI.Build;
            int notices = h.Session.Notices.Count;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            h.Server.Send(new P.ServerMessage { ReplyTo = h.Server.Of(Kind.AssetPut)[0].Seq, Error = new P.Error { Code = P.ErrorCode.Internal, Message = "could not store" } });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the refusal");
            Assert.That(panel.UploadStatus, Does.Contain("could not store"));
            yield return SettleUnrelatedUploads(3);
            Assert.AreEqual(0, h.Session.AbandonedRequestCount);
            Assert.AreEqual(notices, h.Session.Notices.Count, string.Join(" | ", h.Session.Notices));
        }

        [UnityTest]
        public IEnumerator EndedRequestsAreForgotten_WhenTheLinkDrops()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the upload to time out");
            Assert.That(h.Session.AbandonedRequestCount, Is.GreaterThanOrEqualTo(1), "the timed-out upload is remembered");
            h.Server.Current.Drop();
            yield return Wait.For(() => h.Session.AbandonedRequestCount == 0, 5f, "the lost link to clear it");
        }

        [UnityTest]
        public IEnumerator AnUploadWhoseConnectionDropsEnds_AndTheControlsComeBack()
        {
            var panel = h.UI.Build;
            h.Session.UploadImage(path, "brick", panel);
            yield return h.WaitFor(Kind.AssetPut, 1, _ => { });
            Assert.IsFalse(ControlsEnabled(panel));
            h.Server.Current.Drop();
            yield return Wait.For(() => ControlsEnabled(panel), 5f, "the upload to end with the connection");
            Assert.That(panel.UploadStatus, Does.Not.StartWith("Uploaded"));
            Assert.That(panel.UploadStatus, Does.Not.StartWith("Uploading"));
            Assert.That(TextureAssets.Get("brick"), Is.Null);
        }
    }
}
