using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;
using Tinyverse.UI;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The glue between the people list and the server (WorldSession.Hud.cs): kick, ban and role change each send one
    /// Admin message with the right body, and a reply shows the success toast or the refusal. The events are raised
    /// the way the owner does, through the person's actions menu and the confirm dialog, on a fake server.
    /// </summary>
    public sealed class AdminGlueSessionTests
    {
        const ulong Sue = 30, Bo = 31;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            yield return h.Join();
            Join(Sue, "Sue", P.Role.Visitor);
            Join(Bo, "Bo", P.Role.Builder);
            yield return Wait.For(() => h.Session.People.ContainsKey(Sue) && h.Session.People.ContainsKey(Bo), 5f, "Sue and Bo present");
            Assert.IsTrue(h.UI.People.IsLocalOwner);
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        void Join(ulong id, string name, P.Role role) =>
            h.Server.Send(new P.ServerMessage { AvatarJoined = new P.AvatarJoined { Avatar = new P.AvatarInfo { Id = id, UserId = "u-" + id, Name = name, Role = role, Transform = new P.AvatarTransform() } } });

        string Toasts => string.Join("; ", h.UI.Toasts.Messages);
        bool Toasted(string text) => h.UI.Toasts.Messages.Any(m => m.Contains(text));

        void Kick(ulong id) { Assert.IsTrue(h.UI.People.OpenActions(id)); h.UI.People.Actions.Kick(); h.UI.Confirm.Confirm(); }
        void Ban(ulong id) { Assert.IsTrue(h.UI.People.OpenActions(id)); h.UI.People.Actions.Ban(); h.UI.Confirm.Confirm(); }
        void SetRole(ulong id, Role r) { Assert.IsTrue(h.UI.People.OpenActions(id)); h.UI.People.Actions.ChooseRole(r); }

        void Ack(P.ClientMessage m) => h.Server.Send(new P.ServerMessage { ReplyTo = m.Seq, Ack = new P.Ack() });

        void Refuse(P.ClientMessage m) =>
            h.Server.Send(new P.ServerMessage { ReplyTo = m.Seq, Error = new P.Error { Code = P.ErrorCode.PermissionDenied, Message = "only the owner may do that" } });

        IEnumerator AssertRefused(P.ClientMessage m, string successText)
        {
            Refuse(m);
            string denied = ErrorText.Describe(P.ErrorCode.PermissionDenied, "only the owner may do that");
            yield return Wait.For(() => Toasted(denied), 5f, "the refusal toast");
            Assert.IsFalse(Toasted(successText), "no success toast on an error: " + Toasts);
            Assert.AreEqual(1, h.Server.Of(Kind.Admin).Count, "still one Admin message");
        }

        [UnityTest]
        public IEnumerator KickSendsOneKickWithTheReasonAndToastsOnSuccess()
        {
            Kick(Sue);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(1, h.Server.Of(Kind.Admin).Count);
            Assert.AreEqual(P.Admin.ActionOneofCase.Kick, m.Admin.ActionCase);
            Assert.AreEqual("u-30", m.Admin.Kick.UserId);
            Assert.AreEqual("Kicked by the host.", m.Admin.Kick.Reason);
            Assert.IsFalse(Toasted("was kicked"), "not before the reply");
            Ack(m);
            yield return Wait.For(() => Toasted("Sue was kicked."), 5f, "the success toast");
        }

        [UnityTest]
        public IEnumerator KickRefusedShowsTheRefusalWithoutTheSuccessToast()
        {
            Kick(Sue);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            yield return AssertRefused(m, "was kicked");
        }

        [UnityTest]
        public IEnumerator BanSendsOneBanWithTheReasonAndToastsOnSuccess()
        {
            Ban(Bo);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(1, h.Server.Of(Kind.Admin).Count);
            Assert.AreEqual(P.Admin.ActionOneofCase.Ban, m.Admin.ActionCase);
            Assert.AreEqual("u-31", m.Admin.Ban.UserId);
            Assert.AreEqual("Banned by the host.", m.Admin.Ban.Reason);
            Ack(m);
            yield return Wait.For(() => Toasted("Bo was banned."), 5f, "the success toast");
        }

        [UnityTest]
        public IEnumerator BanRefusedShowsTheRefusalWithoutTheSuccessToast()
        {
            Ban(Bo);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            yield return AssertRefused(m, "was banned");
        }

        [UnityTest]
        public IEnumerator KickAndBanAreDistinctMessages()
        {
            Kick(Sue);
            Ban(Bo);
            yield return Wait.For(() => h.Server.Of(Kind.Admin).Count >= 2, 5f, "two Admin messages");
            yield return FakeSessionHarness.Frames(3);
            var sent = h.Server.Of(Kind.Admin);
            Assert.AreEqual(2, sent.Count);
            Assert.AreEqual(P.Admin.ActionOneofCase.Kick, sent[0].Admin.ActionCase);
            Assert.AreEqual("u-30", sent[0].Admin.Kick.UserId);
            Assert.AreEqual(P.Admin.ActionOneofCase.Ban, sent[1].Admin.ActionCase);
            Assert.AreEqual("u-31", sent[1].Admin.Ban.UserId);
        }

        static readonly object[] RoleCases =
        {
            new object[] { Sue, "u-30", Role.Builder, P.Role.Builder, "Sue is now builder." },
            new object[] { Sue, "u-30", Role.Owner, P.Role.Owner, "Sue is now owner." },
            new object[] { Bo, "u-31", Role.Visitor, P.Role.Visitor, "Bo is now visitor." },
        };

        [UnityTest]
        public IEnumerator RoleChangeSendsOneSetRoleWithTheConvertedRoleAndToasts([ValueSource(nameof(RoleCases))] object[] c)
        {
            SetRole((ulong)c[0], (Role)c[2]);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(1, h.Server.Of(Kind.Admin).Count);
            Assert.AreEqual(P.Admin.ActionOneofCase.SetRole, m.Admin.ActionCase);
            Assert.AreEqual((string)c[1], m.Admin.SetRole.UserId);
            Assert.AreEqual((P.Role)c[3], m.Admin.SetRole.Role);
            Assert.IsFalse(Toasted("is now"), "not before the reply");
            Ack(m);
            yield return Wait.For(() => Toasted((string)c[4]), 5f, "the success toast");
        }

        [UnityTest]
        public IEnumerator RoleChangeRefusedShowsTheRefusalWithoutTheSuccessToast()
        {
            SetRole(Sue, Role.Owner);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            yield return AssertRefused(m, "is now");
        }

        [UnityTest]
        public IEnumerator ChoosingThePersonsCurrentRoleSendsNothing()
        {
            // The menu ignores it (Sue is a visitor, Bo a builder), so the session never hears of it.
            SetRole(Sue, Role.Visitor);
            Assert.IsTrue(h.UI.People.Actions.IsOpen, "the menu stays open: nothing was chosen");
            SetRole(Bo, Role.Builder);
            Assert.IsTrue(h.UI.People.Actions.IsOpen);
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, h.Server.Of(Kind.Admin).Count);
            Assert.IsFalse(Toasted("is now"), Toasts);
        }

        [UnityTest]
        public IEnumerator NothingIsSentAfterTheSessionEnds()
        {
            // A kick waiting for its confirmation, then a ban and a role pick, all raised after Dispose.
            Assert.IsTrue(h.UI.People.OpenActions(Sue));
            h.UI.People.Actions.Kick();
            h.Session.Dispose();
            Assert.DoesNotThrow(() => h.UI.Confirm.Confirm(), "confirming the kick after the session ended");
            Assert.DoesNotThrow(() => { h.UI.People.OpenActions(Bo); h.UI.People.Actions.Ban(); h.UI.Confirm.Confirm(); });
            Assert.DoesNotThrow(() => { h.UI.People.OpenActions(Bo); h.UI.People.Actions.ChooseRole(Role.Owner); });
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, h.Server.Of(Kind.Admin).Count);
        }

        [UnityTest]
        public IEnumerator AReplyAfterTheSessionEndsShowsNothing()
        {
            Kick(Sue);
            P.ClientMessage m = null;
            yield return h.WaitFor(Kind.Admin, 1, x => m = x);
            int before = h.UI.Toasts.Messages.Count;
            h.Session.Dispose();
            Assert.DoesNotThrow(() => Ack(m));
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(before, h.UI.Toasts.Messages.Count, "a late reply is dropped: " + Toasts);
        }
    }
}
