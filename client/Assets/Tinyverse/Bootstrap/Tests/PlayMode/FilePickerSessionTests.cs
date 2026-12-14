using System;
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
using Object = UnityEngine.Object;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>A picker that waits for the test to say what the person did.</summary>
    sealed class FakePicker : IFilePicker
    {
        public int Calls;
        Action<PickResult> pending;
        public bool IsOpen => pending != null;

        public void Pick(Action<PickResult> done)
        {
            Calls++;
            pending = done;
        }

        public void Complete(PickResult result)
        {
            var done = pending;
            pending = null;
            done(result);
        }
    }

    /// <summary>
    /// The phone's upload field (SPEC_ANDROID 8), acting as Android on a fake server: Choose... takes the picker's copy
    /// through the usual upload, and the copy is deleted afterwards whatever the outcome. Cancelling does nothing; the
    /// usual refusals (size, unreadable file, name, server) are shown as they are for a typed path.
    /// </summary>
    public sealed class FilePickerSessionTests
    {
        FakeSessionHarness h;
        FakePicker picker;
        string folder;
        byte[] png;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            TextureAssets.Clear();
            ClientPlatform.Override = RuntimePlatform.Android;
            picker = new FakePicker();
            h = new FakeSessionHarness { FilePicker = picker };
            yield return h.Join();
            folder = Path.Combine(Path.GetTempPath(), "picked-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            var texture = new Texture2D(16, 16, TextureFormat.RGB24, false);
            texture.Apply();
            png = texture.EncodeToPNG();
            Object.Destroy(texture);
        }

        [TearDown]
        public void TearDown()
        {
            ClientPlatform.Override = null;
            h?.Dispose();
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            TextureAssets.Clear();
        }

        BuildPanel Panel => h.UI.Build;
        Button Choose => Panel.Root.Q<Button>("uploadChoose");
        Button Upload => Panel.Root.Q<Button>("uploadImage");

        static void Click(Button b)
        {
            Assert.That(b.panel, Is.Not.Null, b.name);
            using (var e = NavigationSubmitEvent.GetPooled())
            {
                e.target = b;
                b.SendEvent(e);
            }
        }

        string Copy(string fileName, byte[] bytes)
        {
            string dir = Path.Combine(folder, Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, fileName);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        void ChooseCopy(string path, string displayName)
        {
            Click(Choose);
            Assert.That(picker.IsOpen, "the picker is shown");
            Assert.That(h.Session.FilePickerOpen, "the session knows the picker covers the app");
            picker.Complete(PickResult.Picked(new PickedFile(path, displayName)));
            Assert.That(h.Session.FilePickerOpen, Is.False, "the picker has answered");
        }

        [Test]
        public void OnAndroidChooseReplacesThePathField_AndElsewhereNothingChanges()
        {
            Assert.That(Panel.FilePickerMode);
            Assert.That(Choose.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Panel.Root.Q<TextField>("uploadPath").style.display.value, Is.EqualTo(DisplayStyle.None));

            ClientPlatform.Override = null;
            Panel.SetFilePickerMode(false);
            Assert.That(Panel.FilePickerMode, Is.False);
            Assert.That(Panel.Root.Q<TextField>("uploadPath").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Choose.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator AChosenFileIsUploadedThroughTheUsualPath_NamedFromItsDisplayName_ThenDeleted()
        {
            string path = Copy("Starry Sky.png", png);
            ChooseCopy(path, "Starry Sky.png");
            Assert.That(Panel.ChosenPath, Is.EqualTo(path));
            Assert.That(Panel.Root.Q<Label>("uploadChosen").text, Is.EqualTo("Starry Sky.png"));
            Assert.That(File.Exists(path), "kept until Upload");
            Assert.That(h.Server.Of(Kind.AssetPut), Is.Empty, "choosing does not upload");

            Click(Upload);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            Assert.That(put.AssetPut.Name, Is.EqualTo("starry-sky"));
            Assert.That(put.AssetPut.Data.ToByteArray(), Is.EqualTo(png));
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => Panel.UploadStatus.StartsWith("Uploaded"), 5f, "the upload to be acknowledged");
            yield return Wait.For(() => !File.Exists(path), 5f, "the copy to be deleted");
            Assert.That(Directory.Exists(Path.GetDirectoryName(path)), Is.False, "its folder goes too");
            Assert.That(Panel.ChosenPath, Is.Empty);
            Assert.That(TextureAssets.Get("starry-sky"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator ANameTypedInThePanelWinsOverTheFileName()
        {
            string path = Copy("photo.png", png);
            ChooseCopy(path, "photo.png");
            Panel.Root.Q<TextField>("uploadName").value = "mine";
            Click(Upload);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            Assert.That(put.AssetPut.Name, Is.EqualTo("mine"));
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Ack = new P.Ack() });
            yield return Wait.For(() => !File.Exists(path), 5f, "the copy to be deleted");
        }

        [UnityTest]
        public IEnumerator TheCopyIsDeletedWhenTheServerRefusesTheUpload()
        {
            string path = Copy("brick.png", png);
            ChooseCopy(path, "brick.png");
            Click(Upload);
            P.ClientMessage put = null;
            yield return h.WaitFor(Kind.AssetPut, 1, m => put = m);
            h.Server.Send(new P.ServerMessage { ReplyTo = put.Seq, Error = new P.Error { Code = P.ErrorCode.PermissionDenied, Message = "visitors cannot upload images" } });
            yield return Wait.For(() => !File.Exists(path), 5f, "the copy to be deleted");
            Assert.That(Panel.UploadStatus, Does.Contain("visitors cannot upload images"));
            Assert.That(Panel.Root.Q<Button>("uploadImage").enabledSelf, "the controls come back");
        }

        [UnityTest]
        public IEnumerator TheCopyIsDeletedWhenTheUploadIsRefusedBeforeAnythingIsSent()
        {
            string path = Copy("brick.png", png);
            ChooseCopy(path, "brick.png");
            Panel.Root.Q<TextField>("uploadName").value = "Not Valid!";
            Click(Upload);
            yield return Wait.For(() => !File.Exists(path), 5f, "the copy to be deleted");
            Assert.That(Panel.UploadStatus, Is.EqualTo(ImageUploadRules.CheckName("Not Valid!")));
            Assert.That(h.Server.Of(Kind.AssetPut), Is.Empty);
        }

        [UnityTest]
        public IEnumerator AnOversizeFileShowsTheUsualError_IsNotSent_AndIsDeleted()
        {
            string path = Copy("big.png", new byte[ImageUploadRules.MaxBytes + 1]);
            ChooseCopy(path, "big.png");
            Click(Upload);
            yield return Wait.For(() => !File.Exists(path), 5f, "the copy to be deleted");
            Assert.That(Panel.UploadStatus, Is.EqualTo(ImageUploadRules.CheckSize(ImageUploadRules.MaxBytes + 1)));
            yield return FakeSessionHarness.Frames(3);
            Assert.That(h.Server.Of(Kind.AssetPut), Is.Empty);
        }

        [UnityTest]
        public IEnumerator ALaterPickClearsTheOversizeError()
        {
            string big = Copy("big.png", new byte[ImageUploadRules.MaxBytes + 1]);
            ChooseCopy(big, "big.png");
            Click(Upload);
            yield return Wait.For(() => !File.Exists(big), 5f, "the copy to be deleted");
            Assert.That(Panel.UploadStatus, Is.Not.Empty);

            ChooseCopy(Copy("small.png", png), "small.png");
            yield return FakeSessionHarness.Frames(3);
            Assert.That(Panel.UploadStatus, Is.Empty, "the error was about the earlier file");
        }

        [UnityTest]
        public IEnumerator OpeningThePickerClearsTheError_EvenIfThePickIsCancelled()
        {
            string big = Copy("big.png", new byte[ImageUploadRules.MaxBytes + 1]);
            ChooseCopy(big, "big.png");
            Click(Upload);
            yield return Wait.For(() => !File.Exists(big), 5f, "the copy to be deleted");
            Assert.That(Panel.UploadStatus, Is.Not.Empty);

            Click(Choose);
            Assert.That(Panel.UploadStatus, Is.Empty, "cleared when the picker opens");
            picker.Complete(PickResult.Cancelled());
            Assert.That(Panel.UploadStatus, Is.Empty);
        }

        [UnityTest]
        public IEnumerator ARejoinStartsTheUploadFieldAfresh()
        {
            string chosen = Copy("a.png", png);
            ChooseCopy(chosen, "a.png");
            Panel.SetUploadStatus("The picture is larger than the 512 KiB limit.", error: true);
            Panel.SetUploadBusy(true);

            yield return h.Rejoin();
            Assert.That(Panel.UploadStatus, Is.Empty, "the earlier session's message is gone");
            Assert.That(Panel.ChosenPath, Is.Empty, "the earlier session's copy was deleted with it");
            Assert.That(File.Exists(chosen), Is.False);
            Assert.That(Upload.enabledSelf, "the upload controls work again");
            Assert.That(Choose.enabledSelf);
        }

        [UnityTest]
        public IEnumerator AnUnreadableFileShowsTheUsualError_AndNothingIsSent()
        {
            string path = Path.Combine(folder, "gone", "vanished.png"); // the copy is not there any more
            ChooseCopy(path, "vanished.png");
            Click(Upload);
            yield return FakeSessionHarness.Frames(3);
            Assert.That(Panel.UploadStatus, Does.StartWith("The file cannot be read"));
            Assert.That(h.Server.Of(Kind.AssetPut), Is.Empty);
            Assert.That(Panel.ChosenPath, Is.Empty);
        }

        [UnityTest]
        public IEnumerator CancellingThePickerDoesNothing()
        {
            Click(Choose);
            picker.Complete(PickResult.Cancelled());
            yield return FakeSessionHarness.Frames(3);
            Assert.That(Panel.UploadStatus, Is.Empty);
            Assert.That(Panel.ChosenPath, Is.Empty);
            Assert.That(h.Server.Of(Kind.AssetPut), Is.Empty);
            Assert.That(h.UI.Toasts.Messages, Is.Empty);

            // And the picker can be opened again.
            Click(Choose);
            Assert.That(picker.Calls, Is.EqualTo(2));
        }

        [Test]
        public void CancellingKeepsAnEarlierChoice()
        {
            string path = Copy("a.png", png);
            ChooseCopy(path, "a.png");
            Click(Choose);
            picker.Complete(PickResult.Cancelled());
            Assert.That(Panel.ChosenPath, Is.EqualTo(path));
            Assert.That(File.Exists(path));
        }

        [Test]
        public void APickerFailureIsShownAsAnError_AndChooseWorksAgain()
        {
            Click(Choose);
            picker.Complete(PickResult.Failed("The file cannot be read: no such document"));
            Assert.That(Panel.UploadStatus, Is.EqualTo("The file cannot be read: no such document"));
            Assert.That(Panel.ChosenPath, Is.Empty);

            string b = Copy("b.png", png);
            Click(Choose);
            Assert.That(picker.Calls, Is.EqualTo(2), "the picker opens again after a failure");
            picker.Complete(PickResult.Picked(new PickedFile(b, "b.png")));
            Assert.That(Panel.ChosenPath, Is.EqualTo(b));
        }

        [Test]
        public void ChoosingAgainReplacesTheFirstCopy_AndAPickerThatIsOpenIsNotOpenedTwice()
        {
            string a = Copy("a.png", png), b = Copy("b.png", png);
            ChooseCopy(a, "a.png");
            Click(Choose);
            Click(Choose);
            Assert.That(picker.Calls, Is.EqualTo(2), "the second press while open is ignored");
            picker.Complete(PickResult.Picked(new PickedFile(b, "b.png")));
            Assert.That(File.Exists(a), Is.False);
            Assert.That(File.Exists(b));
            Assert.That(Panel.ChosenPath, Is.EqualTo(b));
        }

        [Test]
        public void EndingTheSessionDeletesAChosenCopyThatWasNeverUploaded()
        {
            string path = Copy("late.png", png);
            ChooseCopy(path, "late.png");
            h.Session.Dispose();
            Assert.That(File.Exists(path), Is.False);
        }

        [Test]
        public void AFileChosenAfterTheSessionEndedIsDeleted()
        {
            string path = Copy("late.png", png);
            Click(Choose);
            h.Session.Dispose();
            picker.Complete(PickResult.Picked(new PickedFile(path, "late.png")));
            Assert.That(File.Exists(path), Is.False);
        }
    }

    /// <summary>On a desktop the upload field is the path field it always was (SPEC_ANDROID 8).</summary>
    public sealed class DesktopUploadFieldTests
    {
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness { FilePicker = new FakePicker() };
            yield return h.Join();
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        [Test]
        public void ThePathFieldStaysAndChooseIsHidden()
        {
            var panel = h.UI.Build;
            Assert.That(panel.FilePickerMode, Is.False);
            Assert.That(panel.Root.Q<TextField>("uploadPath").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(panel.Root.Q<Button>("uploadChoose").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(panel.Root.Q<Label>("uploadChosen").style.display.value, Is.EqualTo(DisplayStyle.None));
        }
    }
}
