using NUnit.Framework;

namespace Tinyverse.Net.Tests
{
    /// <summary>Invite links: <c>wss://host:port/ws#sha256=&lt;hex&gt;&amp;invite=tvinv_…</c> (SPEC_INTERNET 3).</summary>
    public class WorldAddressInviteTests
    {
        const string Hex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string Code = "tvinv_AbC-dEf_0123456789abcdefghijklmnopqrstuv";

        [Test]
        public void PinOnly_HasNoInvite_AndKeepsThePin()
        {
            Assert.That(WorldAddress.TryNormalize("myhost:9000#sha256=" + Hex, out var url, out var invite, out var error), Is.True, error);
            Assert.That(url, Is.EqualTo("wss://myhost:9000/ws#sha256=" + Hex));
            Assert.That(invite, Is.Null);
        }

        [Test]
        public void PinAndInvite_GivesTheInviteSeparately_AndTheUrlHasNone()
        {
            string link = "wss://203.0.113.7:7878/ws#sha256=" + Hex + "&invite=" + Code;
            Assert.That(WorldAddress.TryNormalize(link, out var url, out var invite, out var error), Is.True, error);
            Assert.That(invite, Is.EqualTo(Code));
            Assert.That(url, Is.EqualTo("wss://203.0.113.7:7878/ws#sha256=" + Hex));
            StringAssert.DoesNotContain("invite", url);
            StringAssert.DoesNotContain("tvinv_", url);
            Assert.That(CertificatePin.Strip(url), Is.EqualTo("wss://203.0.113.7:7878/ws"));
        }

        [Test]
        public void ThreeArgumentForm_AcceptsAnInvite_ButNeverReturnsIt()
        {
            Assert.That(WorldAddress.TryNormalize("host#sha256=" + Hex + "&invite=" + Code, out var url, out var error), Is.True, error);
            Assert.That(url, Is.EqualTo("wss://host:7878/ws#sha256=" + Hex));
            Assert.That(WorldAddress.Normalize("host#sha256=" + Hex + "&invite=" + Code), Is.EqualTo(url));
        }

        [Test]
        public void TheTokenStoreKey_IgnoresTheInvite()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tv-wa-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FileTokenStore(dir);
                store.Remember("host#sha256=" + Hex, "tok", "Ann", System.DateTimeOffset.Now);
                Assert.That(store.Get("host#sha256=" + Hex + "&invite=" + Code)?.SessionToken, Is.EqualTo("tok"));
                Assert.That(System.IO.File.ReadAllText(store.FilePath), Does.Not.Contain("tvinv_"));
            }
            finally { try { System.IO.Directory.Delete(dir, true); } catch (System.Exception) { } }
        }

        [Test]
        public void InviteWithoutAPin_IsRefused()
        {
            Assert.That(WorldAddress.TryNormalize("wss://host:7878/ws#invite=" + Code, out _, out var invite, out var error), Is.False);
            Assert.That(error, Is.EqualTo("An invite link must include the #sha256= certificate fingerprint."));
            Assert.That(invite, Is.Null);
        }

        [TestCase("host#sha256=HEX&other=1")]
        [TestCase("host#sha256=HEX&invite=CODE&x=y")]
        [TestCase("host#foo=bar")]
        [TestCase("host#invite=CODE&foo=bar")]
        [TestCase("host#sha256=HEX&")]
        [TestCase("host#sha256=HEX&invite=CODE&invite=CODE")]
        [TestCase("host#sha256=HEX&sha256=HEX")]
        [TestCase("host#")]
        public void UnknownOrRepeatedKeys_AreRefused(string template)
        {
            string text = template.Replace("HEX", Hex).Replace("CODE", Code);
            Assert.That(WorldAddress.TryNormalize(text, out _, out _, out var error), Is.False, text);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void KeyOrder_InviteBeforePin_IsAcceptedWithThePin()
        {
            Assert.That(WorldAddress.TryNormalize("host#invite=" + Code + "&sha256=" + Hex, out var url, out var invite, out var error), Is.True, error);
            Assert.That(invite, Is.EqualTo(Code));
            Assert.That(url, Is.EqualTo("wss://host:7878/ws#sha256=" + Hex));
        }

        [Test]
        public void UppercaseHexAndKeys_AreLowercasedInTheUrl()
        {
            string link = "HOST:9000#SHA256=" + Hex.ToUpperInvariant() + "&INVITE=" + Code;
            Assert.That(WorldAddress.TryNormalize(link, out var url, out var invite, out var error), Is.True, error);
            Assert.That(url, Is.EqualTo("wss://host:9000/ws#sha256=" + Hex));
            Assert.That(invite, Is.EqualTo(Code), "the code is case-sensitive and kept as given");
        }

        [TestCase("")]
        [TestCase("tvinv_")]
        [TestCase("tvinv_short")]
        [TestCase("nope_AbC-dEf_0123456789abcdef")]
        [TestCase("tvinv_bad+char0123456789")]
        [TestCase("tvinv_bad/char0123456789")]
        public void BadInviteCode_IsRefused(string code)
        {
            Assert.That(WorldAddress.IsInviteCode(code), Is.False);
            Assert.That(WorldAddress.TryNormalize("host#sha256=" + Hex + "&invite=" + code, out _, out _, out var error), Is.False);
            StringAssert.Contains("invite", error);
        }

        [Test]
        public void InviteCodeLength_IsBounded()
        {
            Assert.That(WorldAddress.IsInviteCode("tvinv_" + new string('a', 43)), Is.True);
            Assert.That(WorldAddress.IsInviteCode("tvinv_" + new string('a', 300)), Is.False);
            Assert.That(WorldAddress.IsInviteCode(null), Is.False);
            Assert.That(WorldAddress.IsInviteCode("tvinv_has space0123456789"), Is.False);
        }

        [Test]
        public void InviteLink_WithPlainWs_IsStillRefusedLikeAPin()
        {
            Assert.That(WorldAddress.TryNormalize("ws://host/ws#sha256=" + Hex + "&invite=" + Code, out _, out _, out var error), Is.False);
            StringAssert.Contains("wss://", error);
        }
    }
}
