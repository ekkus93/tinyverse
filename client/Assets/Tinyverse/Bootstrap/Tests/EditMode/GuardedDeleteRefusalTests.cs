using NUnit.Framework;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The text of a refused history deletion (follow-up K5, task L3) is decided by the request kind and the error
    /// code, never by the server's wording, which follows as detail.
    /// </summary>
    public sealed class GuardedDeleteRefusalTests
    {
        const string GroupChanged = "link group changed";
        const string OldServer = "too old";

        [Test]
        public void InvalidArgumentAnsweringAGuardedDeleteIsAGroupChangeWhateverTheWording()
        {
            // The server's real wording, and wordings without "changed": the code and kind decide.
            foreach (var message in new[]
            {
                "object 90 is now in a group of 2 (expected 1); it was changed since, so nothing was deleted",
                "object 90 is now in a group of 2 (expected 1)",
                "membership differs",
            })
            {
                string text = WorldSession.GuardedDeleteRefusal(Kind.ObjectDeleteGuarded, P.ErrorCode.InvalidArgument, message);
                StringAssert.Contains(GroupChanged, text, message);
                StringAssert.Contains("Nothing was deleted", text);
                StringAssert.EndsWith("(" + message + ")", text, "the server's message is the detail");
            }
            string bare = WorldSession.GuardedDeleteRefusal(Kind.ObjectDeleteGuarded, P.ErrorCode.InvalidArgument, "");
            StringAssert.Contains(GroupChanged, bare);
            StringAssert.DoesNotContain("()", bare);
        }

        [Test]
        public void BadRequestAnsweringAGuardedDeleteIsAnOldServer()
        {
            string text = WorldSession.GuardedDeleteRefusal(Kind.ObjectDeleteGuarded, P.ErrorCode.BadRequest, "message has no body");
            StringAssert.Contains(OldServer, text);
            StringAssert.Contains("(message has no body)", text);
            StringAssert.DoesNotContain(GroupChanged, text);
        }

        [Test]
        public void OtherCodesAndOtherKindsGetTheGenericText()
        {
            foreach (var code in new[] { P.ErrorCode.NotFound, P.ErrorCode.PermissionDenied, P.ErrorCode.RateLimited, P.ErrorCode.Internal })
            {
                // Even a message that says "changed" is not read as a group change under another code.
                string text = WorldSession.GuardedDeleteRefusal(Kind.ObjectDeleteGuarded, code, "object 90 changed");
                Assert.AreEqual("Nothing was deleted: " + ErrorText.Describe(code, "object 90 changed"), text);
            }
            // The same code answering another kind of request is not about a guarded delete's group.
            foreach (var code in new[] { P.ErrorCode.InvalidArgument, P.ErrorCode.BadRequest })
            {
                string text = WorldSession.GuardedDeleteRefusal(Kind.ObjectDelete, code, "the group changed");
                Assert.AreEqual("Nothing was deleted: " + ErrorText.Describe(code, "the group changed"), text);
            }
        }
    }
}
