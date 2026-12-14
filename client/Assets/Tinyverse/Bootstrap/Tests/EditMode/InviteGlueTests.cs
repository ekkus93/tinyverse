using System.Linq;
using NUnit.Framework;
using Tinyverse.Host;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>Which credential is sent, how an invite refusal is worded, and the Host screen's invite rows.</summary>
    public class InviteGlueTests
    {
        const string Invite = "tvinv_AbC-dEf_0123456789abcdefghijklmnopqrstuv";

        [Test]
        public void NoStoredToken_NoInvite_PlainJoin() =>
            Assert.That(JoinCredentials.Plan(null, "", null), Is.EqualTo(new[] { "" }));

        [Test]
        public void NoStoredToken_Invite_SendsTheInvite_AndNothingAfter() =>
            Assert.That(JoinCredentials.Plan(null, "", Invite), Is.EqualTo(new[] { Invite }));

        [Test]
        public void StoredToken_WinsOverTheInvite_ThenTheInviteIfRefused() =>
            Assert.That(JoinCredentials.Plan(null, "tok", Invite), Is.EqualTo(new[] { "tok", Invite }));

        [Test]
        public void StoredToken_NoInvite_FallsBackToAPlainJoin() =>
            Assert.That(JoinCredentials.Plan(null, "tok", null), Is.EqualTo(new[] { "tok", "" }));

        [Test]
        public void ExplicitToken_IsTheOnlyOneTried() =>
            Assert.That(JoinCredentials.Plan("owner", "tok", Invite), Is.EqualTo(new[] { "owner" }));

        [Test]
        public void RefusedInvite_SaysItWasUsedOrExpired()
        {
            string text = ErrorText.DescribeConnect(P.ErrorCode.InvalidToken,
                "this invite has been used or has expired; ask the host for a new one", sentPassword: false, sentInvite: true);
            Assert.That(text, Is.EqualTo("This invite has been used or has expired. Ask the host for a new invite link."));
        }

        [Test]
        public void RefusedSavedLogin_StaysAsBefore() =>
            StringAssert.StartsWith("Your saved login", ErrorText.DescribeConnect(P.ErrorCode.InvalidToken, "unknown token", false));

        [Test]
        public void InternetModeRefusal_SaysInviteOnly_WhateverThePassword()
        {
            const string server = "this world lets people in from the internet only by invite; ask the host for an invite link";
            string expected = "This world lets people in from the internet only by invite. Ask the host for an invite link.";
            Assert.That(ErrorText.DescribeConnect(P.ErrorCode.AuthFailed, server, sentPassword: false), Is.EqualTo(expected));
            Assert.That(ErrorText.DescribeConnect(P.ErrorCode.AuthFailed, server, sentPassword: true), Is.EqualTo(expected));
        }

        [Test]
        public void PasswordRefusals_AreUnchanged()
        {
            Assert.That(ErrorText.DescribeConnect(P.ErrorCode.AuthFailed, "wrong password", true), Is.EqualTo("Wrong password for this world."));
            Assert.That(ErrorText.DescribeConnect(P.ErrorCode.AuthFailed, "needs a password", false), Is.EqualTo("This world needs a password. Enter it under Password."));
        }

        [Test]
        public void InviteRows_ShowStatePerInvite_AndOnlyOpenOnesCanBeRevoked()
        {
            const long now = 1_000_000_000_000;
            var rows = HostingController.ToRows(new[]
            {
                new InviteInfo("1", "Ann", "visitor", now - 3000, now + 6 * 86_400_000L, "open", 0, ""),
                new InviteInfo("2", "", "builder", now - 2000, now + 1000, "redeemed", now - 1000, "Sam"),
                new InviteInfo("3", "Bob", "visitor", now - 1000, now + 1000, "revoked", now - 500, ""),
                new InviteInfo("4", "Cy", "visitor", now - 4000, now - 100, "expired", 0, ""),
            }, now).ToList();
            Assert.That(rows.Select(r => r.Id), Is.EqualTo(new[] { "3", "2", "1", "4" }), "newest first");
            Assert.That(rows.Single(r => r.Id == "1").Status, Is.EqualTo("open, expires in 6d"));
            Assert.That(rows.Single(r => r.Id == "2").Status, Is.EqualTo("used by Sam"));
            Assert.That(rows.Single(r => r.Id == "3").Status, Is.EqualTo("revoked"));
            Assert.That(rows.Single(r => r.Id == "4").Status, Is.EqualTo("expired"));
            Assert.That(rows.Where(r => r.CanRevoke).Select(r => r.Id), Is.EqualTo(new[] { "1" }));
        }

        [Test]
        public void Hosting_PassesInternetOnlyWithTls()
        {
            var on = HostingController.ToHostSettings(new UI.HostSettings { WorldFolder = "/nonexistent-x", Internet = true });
            Assert.That(on.Internet, Is.True);
            var off = HostingController.ToHostSettings(new UI.HostSettings { WorldFolder = "/nonexistent-x", Internet = true, Unencrypted = true });
            Assert.That(off.Internet, Is.False);
        }
    }
}
