using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// Invite links (SPEC_INTERNET 3) against the real server in internet mode: joining, the stored token taking
    /// over, a spent invite, and the Host screen making, listing and revoking invites.
    /// </summary>
    public sealed class InviteTests
    {
        ServerFixture server;
        App app;
        Driver driver;
        string profile;
        string hostDir;

        [SetUp]
        public void SetUp()
        {
            Binaries.Require();
            profile = Path.Combine(Path.GetTempPath(), "tv-profile-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        void CreateApp()
        {
            app = new App(new CommandLine { ProfileDirectory = profile });
            driver = new GameObject("App driver").AddComponent<Driver>();
            driver.OnUpdate = dt => app?.Tick(dt);
            driver.OnLateUpdate = () => app?.LateTick();
        }

        void DisposeApp()
        {
            app?.Dispose();
            app = null;
            if (driver != null) UnityEngine.Object.Destroy(driver.gameObject);
            driver = null;
        }

        [TearDown]
        public void TearDown()
        {
            DisposeApp();
            server?.Dispose();
            server?.AssertNothingLeft();
            server = null;
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch (Exception) { }
            try { if (hostDir != null && Directory.Exists(hostDir)) Directory.Delete(hostDir, true); } catch (Exception) { }
        }

        IEnumerator InWorld() =>
            Wait.For(() => app.State == AppState.InWorld && app.Session != null && app.Session.SnapshotComplete, 15f, "the world");

        string MakeInvite(string note = "Ann", string role = "visitor")
        {
            string json = server.Tool("invite", "create", server.WorldDir, "--address", "127.0.0.1:" + server.Port,
                "--note", note, "--role", role, "--json");
            var m = Regex.Match(json, "\"link\":\"([^\"]+)\"");
            Assert.IsTrue(m.Success, "no link in: " + json);
            return m.Groups[1].Value;
        }

        string Read(string file)
        {
            string p = Path.Combine(profile, file);
            return File.Exists(p) ? File.ReadAllText(p) : "";
        }

        [UnityTest]
        public IEnumerator App_JoinsByInviteLink_StoresTheToken_AndTheSecondJoinUsesIt()
        {
            server = new ServerFixture("Invite World", tls: true);
            yield return server.Start(internet: true);
            string link = MakeInvite();
            StringAssert.Contains("&invite=tvinv_", link);
            string code = link.Substring(link.IndexOf("tvinv_", StringComparison.Ordinal));
            CreateApp();

            app.Connect(link, "Guest", "");
            yield return InWorld();

            var record = new FileTokenStore(profile).Get(server.Url);
            Assert.IsNotNull(record, "the world is remembered under its address without the invite");
            Assert.IsNotEmpty(record.SessionToken, "the session token from Welcome is stored");
            StringAssert.DoesNotContain("tvinv_", record.Url);
            Assert.That(Read("worlds.json"), Does.Not.Contain(code), "worlds.json never holds the invite");
            Assert.That(Read(SettingsStore.FileName), Does.Not.Contain(code), "settings.json never holds the invite");
            Assert.That(Read(SettingsStore.FileName), Does.Not.Contain("tvinv_"));
            Assert.That(app.UI.Connect.Address, Does.Not.Contain("tvinv_"), "the address box is cleaned");

            // The invite is spent now: the second join works only through the stored token.
            app.Leave();
            Assert.AreEqual(1, app.UI.Connect.RecentWorlds.Count);
            Assert.That(app.UI.Connect.RecentWorlds.All(w => !w.Address.Contains("invite") && !w.Address.Contains("tvinv_")));
            app.Connect(link, "Guest", "");
            yield return InWorld();
            Assert.AreEqual(record.SessionToken, new FileTokenStore(profile).Get(server.Url).SessionToken);
            Assert.That(Read("worlds.json"), Does.Not.Contain(code));
        }

        [UnityTest]
        public IEnumerator App_SpentInvite_OnAFreshProfile_ShowsTheRefusal()
        {
            server = new ServerFixture("Invite World", tls: true);
            yield return server.Start(internet: true);
            string link = MakeInvite();
            CreateApp();
            app.Connect(link, "Guest", "");
            yield return InWorld();
            DisposeApp();

            // Someone else (or the same person without their saved login) tries the same link.
            Directory.Delete(profile, true);
            CreateApp();
            app.Connect(link, "Other", "");
            yield return Wait.For(() => app.State == AppState.FrontEnd && app.UI.Connect.ErrorText != null, 15f, "the refusal");
            Assert.That(app.UI.Connect.ErrorText, Does.Contain("used or has expired"));
            Assert.That(app.UI.Connect.ErrorText, Does.Not.Contain("tvinv_"));
            Assert.IsNull(new FileTokenStore(profile).Get(server.Url));
            Assert.That(Read(SettingsStore.FileName), Does.Not.Contain("tvinv_"));
        }

        [UnityTest]
        public IEnumerator App_StaleStoredToken_FallsBackToTheInvite()
        {
            server = new ServerFixture("Invite World", tls: true);
            yield return server.Start(internet: true);
            string link = MakeInvite();
            // A saved token the server does not know, as after the world was rebuilt.
            string url = server.Url;
            Directory.CreateDirectory(profile);
            new FileTokenStore(profile).Remember(url, "stale-token", "Guest", DateTimeOffset.Now);
            CreateApp();
            app.Connect(link, "Guest", "");
            yield return InWorld();
            var record = new FileTokenStore(profile).Get(url);
            Assert.AreNotEqual("stale-token", record.SessionToken, "the invite gave a fresh token");
        }

        [UnityTest]
        public IEnumerator HostScreen_InInternetMode_MakesListsAndRevokesInvites()
        {
            hostDir = Path.Combine(Path.GetTempPath(), "tv-host-" + Guid.NewGuid().ToString("N").Substring(0, 8), "world");
            int port = Binaries.FreePort();
            CreateApp();
            app.Hosting.ServerBinaryOverride = Binaries.Server;
            var host = app.UI.Host;

            app.StartHosting(new HostSettings
            {
                WorldName = "Internet Home", WorldFolder = hostDir, Port = port, DisplayName = "Host", Internet = true,
            });
            yield return Wait.For(() => host.State == HostState.Running && host.InvitesShown, 60f, "the world running in internet mode");
            Assert.IsTrue(app.Hosting.IsInternetMode);

            host.SetPublicAddress("127.0.0.1:" + port);
            host.RequestInvite();
            yield return Wait.For(() => host.InviteLink.Length > 0 || host.InviteErrorText != null, 20f, "the invite");
            Assert.IsNull(host.InviteErrorText, host.InviteErrorText);
            StringAssert.StartsWith("wss://127.0.0.1:" + port + "/ws#sha256=", host.InviteLink);
            StringAssert.Contains("&invite=tvinv_", host.InviteLink);
            Assert.That(host.LogLines.Any(l => l.Contains("tvinv_")), Is.False, "the link is not in the server log");

            yield return Wait.For(() => host.Invites.Count == 1, 20f, "the invite list");
            Assert.IsTrue(host.Invites[0].CanRevoke);
            StringAssert.Contains("open", host.Invites[0].Status);
            string id = host.Invites[0].Id;

            host.RequestRevoke(id);
            yield return Wait.For(() => host.Invites.Count == 1 && !host.Invites[0].CanRevoke, 20f, "the revoked invite");
            Assert.AreEqual("revoked", host.Invites[0].Status);

            // Without internet mode there is nothing to invite to.
            Assert.That(Read(SettingsStore.FileName), Does.Not.Contain("tvinv_"));
        }

        [UnityTest]
        public IEnumerator HostScreen_WithoutTheOption_HasNoInvitePanel()
        {
            hostDir = Path.Combine(Path.GetTempPath(), "tv-host-" + Guid.NewGuid().ToString("N").Substring(0, 8), "world");
            int port = Binaries.FreePort();
            CreateApp();
            app.Hosting.ServerBinaryOverride = Binaries.Server;
            app.StartHosting(new HostSettings { WorldName = "Plain Home", WorldFolder = hostDir, Port = port, DisplayName = "Host" });
            yield return Wait.For(() => app.UI.Host.State == HostState.Running, 60f, "the world");
            Assert.IsFalse(app.Hosting.IsInternetMode);
            Assert.IsFalse(app.UI.Host.InvitesShown);
        }
    }
}
