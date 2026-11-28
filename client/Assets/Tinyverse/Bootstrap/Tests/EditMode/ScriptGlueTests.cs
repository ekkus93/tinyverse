using System;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;
using UI = Tinyverse.UI;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The scripting part of the glue that needs no session: conversions, wording, input gating.</summary>
    public sealed class ScriptGlueTests
    {
        static PrimData Door() => new PrimData
        {
            Id = 5, OwnerId = "u1", Name = "front door", Shape = PrimShape.Box, Material = PrimMaterial.Matte,
            Position = new Vector3(0, 1.16f, 3.85f), Rotation = Quaternion.identity, Scale = new Vector3(1.3f, 2.2f, 0.06f),
            Color = Color.blue, Solid = true, Text = "Knock", Scripted = true, Touchable = true,
        };

        [Test]
        public void ObjectInfo_CarriesText_AndTheServerFlags()
        {
            var info = new P.ObjectInfo
            {
                Id = 5, OwnerId = "u1", Scripted = true, Touchable = true,
                Spec = new P.ObjectSpec { Name = "door", Text = "Open me" },
            };
            var d = ProtoConvert.ToPrim(info);
            Assert.AreEqual("Open me", d.Text);
            Assert.IsTrue(d.Scripted);
            Assert.IsTrue(d.Touchable);

            var plain = ProtoConvert.ToPrim(new P.ObjectInfo { Id = 6, Spec = new P.ObjectSpec { Name = "box" } });
            Assert.AreEqual("", plain.Text);
            Assert.IsFalse(plain.Scripted);
            Assert.IsFalse(plain.Touchable);

            var failed = ProtoConvert.ToPrim(new P.ObjectInfo { Id = 7, Scripted = true, Spec = new P.ObjectSpec() });
            Assert.IsTrue(failed.Scripted);
            Assert.IsFalse(failed.Touchable, "a failed or touch-less script is scripted but not touchable");
        }

        [Test]
        public void Spec_CarriesText_RoundTrip()
        {
            var d = Door();
            var spec = ProtoConvert.ToSpec(d);
            Assert.AreEqual("Knock", spec.Text);
            var back = ProtoConvert.ToPrim(new P.ObjectInfo { Id = 5, OwnerId = "u1", Spec = spec });
            Assert.AreEqual("Knock", back.Text);
            // The flags are the server's: a spec (create, duplicate) never claims a script.
            Assert.IsFalse(back.Scripted);
            Assert.IsFalse(back.Touchable);
            d.Text = null;
            Assert.AreEqual("", ProtoConvert.ToSpec(d).Text);
        }

        [Test]
        public void Update_CarriesTheText_OnlyWhenItChanged()
        {
            var a = Door();
            var same = ProtoConvert.ToUpdate(a, a);
            Assert.IsFalse(same.HasText);

            var b = a;
            b.Text = "Ring";
            var u = ProtoConvert.ToUpdate(a, b);
            Assert.IsTrue(u.HasText);
            Assert.AreEqual("Ring", u.Text);
            Assert.IsNull(u.Position);
            Assert.IsFalse(u.HasName);

            // Removing the text sends an empty string (the proto field is optional, so it is still present).
            var c = a;
            c.Text = "";
            var removed = ProtoConvert.ToUpdate(a, c);
            Assert.IsTrue(removed.HasText);
            Assert.AreEqual("", removed.Text);

            // Null and empty are the same text.
            var n = a;
            n.Text = null;
            c.Text = "";
            Assert.IsFalse(ProtoConvert.ToUpdate(n, c).HasText);

            // Flags differing (a server update) are never sent back.
            var flags = a;
            flags.Scripted = false;
            flags.Touchable = false;
            var none = ProtoConvert.ToUpdate(a, flags);
            Assert.IsFalse(none.HasText);
            Assert.IsNull(none.Position);

            var full = ProtoConvert.ToFullUpdate(a);
            Assert.IsTrue(full.HasText);
            Assert.AreEqual("Knock", full.Text);
        }

        [Test]
        public void ScriptStates_EveryValue()
        {
            Assert.AreEqual(UI.ScriptState.None, ProtoConvert.ToUI(P.ScriptState.Unspecified));
            Assert.AreEqual(UI.ScriptState.None, ProtoConvert.ToUI(P.ScriptState.None));
            Assert.AreEqual(UI.ScriptState.Running, ProtoConvert.ToUI(P.ScriptState.Running));
            Assert.AreEqual(UI.ScriptState.Failed, ProtoConvert.ToUI(P.ScriptState.Failed));
            Assert.AreEqual(UI.ScriptState.Disabled, ProtoConvert.ToUI(P.ScriptState.Disabled));
            foreach (P.ScriptState s in Enum.GetValues(typeof(P.ScriptState)))
                if (s != P.ScriptState.Unspecified)
                    Assert.AreEqual(s.ToString(), ProtoConvert.ToUI(s).ToString());
        }

        [Test]
        public void ChatFromAnObject_IsMarkedAsAnObject_NotAsAPersonOrAgent()
        {
            var line = ProtoConvert.ToChatLine(new P.ChatEntry
            {
                SenderObjectId = 5, SenderAvatarId = 0, SenderKind = P.ClientKind.Script, SenderName = "campfire",
                Channel = P.ChatChannel.Local, Text = "Welcome, Ann!",
            });
            Assert.IsTrue(line.SenderIsObject);
            Assert.IsFalse(line.SenderIsAgent);
            Assert.AreEqual("campfire", line.SenderName);
            Assert.AreEqual(UI.ChatChannel.Local, line.Channel);

            var human = ProtoConvert.ToChatLine(new P.ChatEntry { SenderAvatarId = 3, SenderKind = P.ClientKind.Human, SenderName = "Ann", Text = "hi" });
            Assert.IsFalse(human.SenderIsObject);
            Assert.IsFalse(human.SenderIsAgent);
            var agent = ProtoConvert.ToChatLine(new P.ChatEntry { SenderAvatarId = 4, SenderKind = P.ClientKind.Agent, SenderName = "Scout", Text = "hi" });
            Assert.IsFalse(agent.SenderIsObject);
            Assert.IsTrue(agent.SenderIsAgent);
            // Either sign is enough.
            Assert.IsTrue(ProtoConvert.IsObject(new P.ChatEntry { SenderKind = P.ClientKind.Script }));
            Assert.IsTrue(ProtoConvert.IsObject(new P.ChatEntry { SenderObjectId = 9 }));
        }

        [Test]
        public void TouchRefusals_AreShortSentences()
        {
            Assert.AreEqual("front door is too far away. Walk closer to touch it.",
                WorldSession.TouchRefusal(P.ErrorCode.InvalidArgument, "object 5 is too far away to touch (more than 10 m)", "front door"));
            Assert.AreEqual("box does not react to touches.",
                WorldSession.TouchRefusal(P.ErrorCode.InvalidArgument, "object 6 does not react to touch", "box"));
            Assert.AreEqual("That object is gone.", WorldSession.TouchRefusal(P.ErrorCode.NotFound, "", "x"));
            StringAssert.Contains("too many", WorldSession.TouchRefusal(P.ErrorCode.RateLimited, "", "x"));
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.Script), WorldSession.TouchRefusal(P.ErrorCode.Script, "", "x"));
        }

        [Test]
        public void PushedScriptNotices_NameTheObjectAndTheError()
        {
            Assert.AreEqual("The script of lamp stopped: attempt to index a nil value (line 4). Select it in build mode to fix it.",
                WorldSession.ScriptNotice("lamp", UI.ScriptState.Failed, "attempt to index a nil value", 4));
            Assert.AreEqual("The script of lamp stopped: it failed. Select it in build mode to fix it.",
                WorldSession.ScriptNotice("lamp", UI.ScriptState.Failed, "", 0));
            Assert.AreEqual("The script of lamp: position out of bounds",
                WorldSession.ScriptNotice("lamp", UI.ScriptState.Running, "position out of bounds", 0));
            Assert.IsNull(WorldSession.ScriptNotice("lamp", UI.ScriptState.Running, "", 0));
        }

        [Test]
        public void TouchInput_IsGatedOverUI_AtTheFramesOwnPointer()
        {
            var inner = new ScriptedTouchInput { HasPointer = true, Pointer = new Vector2(10, 10) };
            var gate = new GatedTouchInput(inner, false, p => p.y < 50f);
            inner.Click();
            var f = gate.Poll();
            Assert.IsFalse(f.HasPointer, "over the UI: no pointer");
            Assert.IsFalse(f.PrimaryPressed, "and no click");

            inner.Pointer = new Vector2(300, 300);
            inner.Click();
            f = gate.Poll();
            Assert.IsTrue(f.HasPointer);
            Assert.IsTrue(f.PrimaryPressed);
            Assert.AreEqual(new Vector2(300, 300), f.Pointer);
        }

        [Test]
        public void CommandLine_DemoScriptAndTokenFile()
        {
            var c = CommandLine.Parse(new[] { "--connect", "ws://127.0.0.1:7999/ws", "--demo-script", "--token-file", "/w/owner.token" });
            CollectionAssert.IsEmpty(c.Errors);
            Assert.IsTrue(c.DemoScript);
            Assert.AreEqual("/w/owner.token", c.TokenFile);
            Assert.IsFalse(CommandLine.Parse(new string[0]).DemoScript);
        }

        [Test]
        public void TheHint_MentionsClickingObjects()
        {
            StringAssert.Contains("Click objects", UI.HintLine.DefaultText);
        }
    }
}
