using System;
using NUnit.Framework;

namespace Tinyverse.Host.Tests
{
    public class InviteCommandsTests
    {
        [Test]
        public void ParseCreated_ReadsTheJsonTheServerPrints()
        {
            var c = InviteCommands.ParseCreated(
                "{\"expires\":\"2026-12-21T09:30:00Z\",\"expires_ms\":1797845400000,\"id\":\"7\",\"link\":\"wss://h:7878/ws#sha256=aa&invite=tvinv_x\"}");
            Assert.That(c.Id, Is.EqualTo("7"));
            Assert.That(c.Link, Is.EqualTo("wss://h:7878/ws#sha256=aa&invite=tvinv_x"));
            Assert.That(c.ExpiresMs, Is.EqualTo(1797845400000L));
            StringAssert.DoesNotContain("tvinv_", c.ToString());
        }

        [Test]
        public void ParseCreated_WithoutALink_IsAFormatError() =>
            Assert.Throws<FormatException>(() => InviteCommands.ParseCreated("{\"id\":\"1\"}"));

        [Test]
        public void ParseList_ReadsEveryState_IncludingNulls()
        {
            string json = "{\"invites\":["
                + "{\"id\":\"1\",\"note\":\"Ann\",\"role\":\"visitor\",\"created_ms\":10,\"expires_ms\":20,\"state\":\"open\",\"state_at_ms\":null,\"redeemed_by\":null},"
                + "{\"id\":\"2\",\"note\":\"\",\"role\":\"builder\",\"created_ms\":11,\"expires_ms\":21,\"state\":\"redeemed\",\"state_at_ms\":15,\"redeemed_by\":{\"id\":\"u_9\",\"name\":\"Sam\"}},"
                + "{\"id\":\"3\",\"note\":\"x\",\"role\":\"visitor\",\"created_ms\":12,\"expires_ms\":22,\"state\":\"redeemed\",\"state_at_ms\":16,\"redeemed_by\":{\"id\":\"u_10\",\"name\":null}},"
                + "{\"id\":\"4\",\"note\":\"y\",\"role\":\"visitor\",\"created_ms\":13,\"expires_ms\":23,\"state\":\"revoked\",\"state_at_ms\":17,\"redeemed_by\":null}]}";
            var list = InviteCommands.ParseList(json);
            Assert.That(list.Count, Is.EqualTo(4));
            Assert.That(list[0].IsOpen, Is.True);
            Assert.That(list[0].Note, Is.EqualTo("Ann"));
            Assert.That(list[0].RedeemedBy, Is.Empty);
            Assert.That(list[1].RedeemedBy, Is.EqualTo("Sam"));
            Assert.That(list[1].Role, Is.EqualTo("builder"));
            Assert.That(list[2].RedeemedBy, Is.EqualTo("u_10"), "the id when the user has no name");
            Assert.That(list[3].State, Is.EqualTo("revoked"));
            Assert.That(list[3].IsOpen, Is.False);
        }

        [Test]
        public void ParseList_Empty() => Assert.That(InviteCommands.ParseList("{\"invites\":[]}"), Is.Empty);

        [Test]
        public void Sentence_UsesTheServersLastErrorLine()
        {
            var lines = new[] { "", "Error: no address for the link: pass --address <host[:port]>" };
            Assert.That(InviteCommands.Sentence(lines, "fallback"), Is.EqualTo("No address for the link: pass --address <host[:port]>."));
            Assert.That(InviteCommands.Sentence(new string[0], "fallback"), Is.EqualTo("fallback"));
        }
    }
}
