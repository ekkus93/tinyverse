using System.Collections.Generic;
using NUnit.Framework;

namespace Tinyverse.UI.Tests
{
    /// <summary>The Host screen's internet mode: the option, the public address, "Invite someone" and the invite list.</summary>
    public class HostInviteTests : UITestBase
    {
        HostScreen H => UI.Host;

        [SetUp]
        public void ShowHost()
        {
            UI.ShowScreen(UIScreen.Host);
            H.SetDefaults(new HostSettings { WorldName = "Home", WorldFolder = "/w", DisplayName = "Ada", Port = 7878 });
        }

        void Run(bool internet)
        {
            H.SetState(HostState.Running, null);
            H.SetInvitesAvailable(internet);
        }

        [Test]
        public void InternetOption_IsOffByDefault_AndFollowsTheForm()
        {
            Assert.That(H.Settings.Internet, Is.False);
            Change(H.InternetToggle, true);
            Assert.That(H.Settings.Internet, Is.True);
            var got = new List<HostSettings>();
            H.StartRequested += got.Add;
            H.Submit();
            Assert.That(got[0].Internet, Is.True);
        }

        [Test]
        public void InternetOption_NeedsTls_AndSaysSo()
        {
            Change(H.InternetToggle, true);
            Change(H.TlsToggle, false);
            Assert.That(H.InternetToggle.enabledSelf, Is.False);
            Assert.That(H.InternetToggle.value, Is.False, "switched off with TLS");
            Assert.That(H.Settings.Internet, Is.False);
            Assert.That(H.Settings.Unencrypted, Is.True);
            Change(H.TlsToggle, true);
            Assert.That(H.InternetToggle.enabledSelf, Is.True);
        }

        [Test]
        public void InvitePanel_ShowsOnlyForARunningWorldInInternetMode()
        {
            Assert.That(H.InvitesShown, Is.False);
            Run(internet: false);
            Assert.That(H.InvitesShown, Is.False, "running, but not in internet mode");
            Run(internet: true);
            Assert.That(H.InvitesShown, Is.True);
            H.SetState(HostState.Stopped, null);
            Assert.That(H.InvitesShown, Is.False);
            H.SetState(HostState.Running, null);
            Assert.That(H.InvitesShown, Is.False, "a new run starts without it until the glue says so");
        }

        [Test]
        public void InviteSomeone_NeedsAPublicAddress()
        {
            Run(true);
            int asked = 0;
            H.InviteRequested += _ => asked++;
            Click(H.InviteCreateButton);
            Assert.That(H.InviteErrorText, Is.EqualTo(HostScreen.NoPublicAddress));
            Assert.That(asked, Is.EqualTo(0));
        }

        [Test]
        public void InviteSomeone_RaisesNoteRoleAndAddress()
        {
            Run(true);
            var got = new List<InviteRequest>();
            H.InviteRequested += got.Add;
            var remembered = new List<string>();
            H.PublicAddressChanged += remembered.Add;
            Change(H.PublicAddressField, " home.example.org:9000 ");
            Change(H.InviteNoteField, "Grandma");
            Click(H.InviteCreateButton);
            Assert.That(got.Count, Is.EqualTo(1));
            Assert.That(got[0].Address, Is.EqualTo("home.example.org:9000"));
            Assert.That(got[0].Note, Is.EqualTo("Grandma"));
            Assert.That(got[0].Role, Is.EqualTo("visitor"));
            Assert.That(remembered, Is.EqualTo(new[] { "home.example.org:9000" }));
            Assert.That(H.InviteErrorText, Is.Null);

            Change(H.InviteRoleField, "Builder");
            Click(H.InviteCreateButton);
            Assert.That(got[1].Role, Is.EqualTo("builder"));
        }

        [Test]
        public void SetPublicAddress_FillsTheFieldWithoutRaisingAChange()
        {
            var remembered = new List<string>();
            H.PublicAddressChanged += remembered.Add;
            H.SetPublicAddress("saved.example.org");
            Assert.That(H.PublicAddress, Is.EqualTo("saved.example.org"));
            Assert.That(remembered, Is.Empty);
        }

        [Test]
        public void TheLink_IsShownWithCopy_AndCopiesWithoutPassingItOn()
        {
            Run(true);
            const string link = "wss://h:7878/ws#sha256=aa&invite=tvinv_abc";
            int copied = 0;
            H.InviteLinkCopied += () => copied++;
            H.SetInviteLink(link);
            Assert.That(H.InviteLink, Is.EqualTo(link));
            Click(H.InviteCopyButton);
            Assert.That(UnityEngine.GUIUtility.systemCopyBuffer, Is.EqualTo(link));
            Assert.That(copied, Is.EqualTo(1));
            Assert.That(HostScreen.InviteHint, Is.EqualTo("Send this link privately; it works once and expires in 7 days."));
            H.SetState(HostState.Stopped, null);
            Assert.That(H.InviteLink, Is.Empty, "gone when the world stops");
        }

        [Test]
        public void InviteList_HasRevokeOnlyForOpenInvites()
        {
            Run(true);
            H.SetInvites(new[]
            {
                new InviteRow { Id = "2", Note = "Ann", Role = "visitor", Status = "open, expires in 6d", CanRevoke = true },
                new InviteRow { Id = "1", Note = "Bob", Role = "builder", Status = "used by Sam", CanRevoke = false },
            });
            Assert.That(H.Invites.Count, Is.EqualTo(2));
            StringAssert.Contains("Ann (visitor): open, expires in 6d", H.InviteListText);
            StringAssert.Contains("Bob (builder): used by Sam", H.InviteListText);
            Assert.That(H.RevokeButton(0), Is.Not.Null);
            Assert.That(H.RevokeButton(1), Is.Null);
            var revoked = new List<string>();
            H.InviteRevokeRequested += revoked.Add;
            Click(H.RevokeButton(0));
            H.RequestRevoke("1");
            Assert.That(revoked, Is.EqualTo(new[] { "2" }));
        }

        [Test]
        public void RefreshButton_AsksForTheList()
        {
            Run(true);
            int asked = 0;
            H.InviteListRequested += () => asked++;
            Click(H.InviteRefreshButton);
            Assert.That(asked, Is.EqualTo(1));
        }
    }
}
