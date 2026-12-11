using System.Collections;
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
    /// <summary>The scripting glue on a fake server: touch, the script editor's requests and replies, pushed failures, chat.</summary>
    public sealed class ScriptSessionTests
    {
        const ulong Door = 5, Box = 6, Far = 8;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            h = new FakeSessionHarness();
            h.Server.Objects.Add(FakeServer.Object(Door, "front door", new Vector3(0f, 1f, 3f), touchable: true, text: "Knock"));
            h.Server.Objects.Add(FakeServer.Object(Box, "box", new Vector3(3f, 1f, 3f)));
            h.Server.Objects.Add(FakeServer.Object(Far, "far bell", new Vector3(0f, 1f, 60f), touchable: true));
            yield return h.Join();
        }

        [TearDown]
        public void TearDown() => h?.Dispose();

        WorldSession S => h.Session;

        IEnumerator Select(ulong id)
        {
            if (!S.BuildMode) S.SetBuildMode(true);
            S.Build.Select(id);
            yield return FakeSessionHarness.Frames(2);
        }

        static P.ServerMessage Info(uint replyTo, ulong id, string source, P.ScriptState state, string error = "", uint line = 0) =>
            new P.ServerMessage { ReplyTo = replyTo, ScriptInfo = new P.ScriptInfo { ObjectId = id, Source = source, State = state, Error = error, ErrorLine = line } };

        static P.ServerMessage Refusal(uint replyTo, P.ErrorCode code, string message) =>
            new P.ServerMessage { ReplyTo = replyTo, Error = new P.Error { Code = code, Message = message } };

        // ---------------------------------------------------------------- welcome and objects

        [UnityTest]
        public IEnumerator Welcome_SetsLimits_TextCamera_AndFlags()
        {
            Assert.AreEqual(h.Camera, S.Objects.TextSettings.Camera, "floating text faces the view camera");
            Assert.AreEqual(10f, S.Touch.TouchDistance);
            Assert.AreEqual(80, S.Build.MaxTextLength);
            Assert.AreEqual(80, h.UI.Build.MaxFloatingTextLength);
            Assert.AreEqual(4096, h.Editor.MaxScriptBytes);
            Assert.IsTrue(h.Editor.ScriptingEnabled);
            Assert.IsTrue(S.ScriptsEnabled);
            Assert.IsTrue(S.Objects.TryGet(Door, out var d));
            Assert.AreEqual("Knock", d.Text);
            Assert.IsTrue(d.Scripted && d.Touchable);
            Assert.IsTrue(S.Objects.TryGetFloatingText(Door, out _), "the door's text is drawn");
            yield return null;
        }

        [UnityTest]
        public IEnumerator FloatingText_GoesThroughTheBuildController_AndDuplicateCopiesIt()
        {
            yield return Select(Door);
            Assert.AreEqual("Knock", h.UI.Build.Selection.Text, "the inspector shows the text");
            h.UI.Build.CommitFloatingText("Ring twice");
            P.ClientMessage update = null;
            yield return h.WaitFor(Kind.ObjectUpdate, 1, m => update = m);
            Assert.AreEqual(Door, update.ObjectUpdate.Id);
            Assert.IsTrue(update.ObjectUpdate.HasText);
            Assert.AreEqual("Ring twice", update.ObjectUpdate.Text);
            Assert.IsNull(update.ObjectUpdate.Position, "only the text changed");

            // The server applies it and tells everyone.
            var changed = FakeServer.Object(Door, "front door", new Vector3(0f, 1f, 3f), touchable: true, text: "Ring twice");
            h.Server.Send(new P.ServerMessage { ReplyTo = update.Seq, ObjectUpdated = new P.ObjectUpdated { Object = changed, ByAvatarId = 7 } });
            yield return Wait.For(() => S.Objects.TryGet(Door, out var d) && d.Text == "Ring twice", 5f, "the new text");
            Assert.IsTrue(S.Objects.TryGetFloatingText(Door, out _));

            S.Build.DuplicateSelection();
            P.ClientMessage duplicate = null;
            yield return h.WaitFor(Kind.ObjectDuplicate, 1, m => duplicate = m);
            Assert.AreEqual(Door, duplicate.ObjectDuplicate.ObjectId);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectCreate).Count, "no create-based duplication fallback");
            var copy = changed.Clone();
            copy.Id = 90;
            copy.Spec.Position.X += duplicate.ObjectDuplicate.Offset.X;
            copy.Scripted = copy.Touchable = false;
            copy.Origin = new P.ObjectOrigin { CreatorId = changed.OwnerId, Copy = true, Transfer = true, Modify = true };
            h.Server.Send(new P.ServerMessage { ReplyTo = duplicate.Seq, ObjectCreated = new P.ObjectCreated { Object = copy, ByAvatarId = 7 } });
            yield return Wait.For(() => S.Objects.Contains(90), 5f, "the server's copy");
            Assert.IsTrue(S.Objects.TryGet(90, out var copied));
            Assert.AreEqual("Ring twice", copied.Text, "a copy keeps the text");
            Assert.AreEqual(changed.OwnerId, copied.EffectiveOrigin.CreatorId);
            Assert.IsFalse(copied.Scripted);
            Assert.AreEqual(0, h.Server.Of(Kind.ScriptSet).Count, "but not the script, which stays on the server");
        }

        // ---------------------------------------------------------------- touch

        [UnityTest]
        public IEnumerator Touch_IsOnOutsideBuildMode_AndOffInBuildModeOrWhileReconnecting()
        {
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(S.Touch.enabled, "connected, outside build mode");
            S.SetBuildMode(true);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsFalse(S.Touch.enabled, "build mode: a click selects");
            S.SetBuildMode(false);
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(S.Touch.enabled);

            h.UI.OpenMenu();
            Assert.IsTrue(S.Touch.IsPointerBlocked(), "the menu is open");
            h.UI.CloseMenu();
            Assert.IsFalse(S.Touch.IsPointerBlocked());

            h.Server.Current.Drop();
            yield return Wait.For(() => !S.Touch.enabled, 5f, "touch off while reconnecting");
            yield return Wait.For(() => S.WelcomeCount == 2 && S.SnapshotComplete, 10f, "the reconnect");
            yield return FakeSessionHarness.Frames(2);
            Assert.IsTrue(S.Touch.enabled, "on again once back");
        }

        IEnumerator ClickOn(ulong id)
        {
            Assert.IsTrue(S.Objects.TryGet(id, out var d));
            S.Touch.PointerRay = _ => new Ray(d.Position + new Vector3(0f, 0f, -2f), Vector3.forward);
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            yield return FakeSessionHarness.Frames(2);
            h.TouchInput.Click();
            yield return FakeSessionHarness.Frames(2);
        }

        [UnityTest]
        public IEnumerator Click_TouchesTheObject_AndARefusalIsABriefWarning()
        {
            yield return ClickOn(Door);
            Assert.AreEqual(Door, S.Touch.Hovered, "the door is highlighted");
            Assert.IsTrue(S.Objects.IsHovered(Door));
            P.ClientMessage touch = null;
            yield return h.WaitFor(Kind.ObjectTouch, 1, m => touch = m);
            Assert.AreEqual(Door, touch.ObjectTouch.ObjectId);
            Assert.AreEqual(1, S.TouchesSent);

            int notices = S.Notices.Count;
            h.Server.Send(Refusal(touch.Seq, P.ErrorCode.InvalidArgument, "object 5 is too far away to touch (more than 10 m)"));
            yield return Wait.For(() => S.Notices.Count > notices, 5f, "the refusal");
            Assert.AreEqual("front door is too far away. Walk closer to touch it.", S.Notices.Last());

            // A far object is not even highlighted: the client checks the distance first.
            yield return ClickOn(Far);
            Assert.IsNull(S.Touch.Hovered);
            yield return FakeSessionHarness.Frames(3);
            Assert.AreEqual(1, h.Server.Of(Kind.ObjectTouch).Count);
        }

        [UnityTest]
        public IEnumerator Click_OverUI_DoesNotTouch()
        {
            Assert.IsTrue(S.Objects.TryGet(Door, out var d));
            S.Touch.PointerRay = _ => new Ray(d.Position + new Vector3(0f, 0f, -2f), Vector3.forward);
            yield return FakeSessionHarness.Frames(3);
            // Any point over interactive HUD (a button of the status bar or the chat).
            Vector2? found = null;
            for (int y = 4; y < Screen.height && !found.HasValue; y += 8)
                for (int x = 4; x < Screen.width && !found.HasValue; x += 8)
                    if (h.UI.IsPointerOverUIAt(new Vector2(x, y))) found = new Vector2(x, y);
            if (!found.HasValue) Assert.Inconclusive("no point over the HUD");
            var pointer = found.Value;
            h.TouchInput.HasPointer = true;
            h.TouchInput.Pointer = pointer;
            yield return FakeSessionHarness.Frames(2);
            h.TouchInput.Click();
            yield return FakeSessionHarness.Frames(3);
            Assert.IsNull(S.Touch.Hovered);
            Assert.AreEqual(0, h.Server.Of(Kind.ObjectTouch).Count);
        }

        // ---------------------------------------------------------------- script editor

        [UnityTest]
        public IEnumerator Editor_GetsTheScript_ByItsSeq_IgnoringOtherReplies()
        {
            yield return Select(Door);
            Assert.AreEqual(ScriptEditorStatus.Loading, h.Editor.Status);
            P.ClientMessage get = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => get = m);
            Assert.AreEqual(Door, get.ScriptGet.ObjectId);
            Assert.AreEqual(1, S.PendingScriptRequests);

            // Not the answer to our request: ignored.
            h.Server.Send(Info(get.Seq + 1000, Door, "wrong", P.ScriptState.Running));
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(ScriptEditorStatus.Loading, h.Editor.Status);

            h.Server.Send(Info(get.Seq, Door, "function on_touch(who) end", P.ScriptState.Running));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Running, 5f, "the script");
            Assert.AreEqual("function on_touch(who) end", h.Editor.Source);
            Assert.AreEqual(0, S.PendingScriptRequests);
        }

        /// <summary>Deletes the selected object as the server would: answers the delete and tells everyone.</summary>
        IEnumerator DeleteSelected(ulong id, int deletes)
        {
            S.Build.DeleteSelection();
            P.ClientMessage del = null;
            yield return h.WaitFor(Kind.ObjectDelete, deletes, m => del = m);
            Assert.AreEqual(id, del.ObjectDelete.Id);
            h.Server.Send(new P.ServerMessage { ReplyTo = del.Seq, ObjectDeleted = new P.ObjectDeleted { Id = id, ByAvatarId = 7 } });
            yield return Wait.For(() => !S.Objects.Contains(id), 5f, "deleted");
        }

        /// <summary>Answers the n-th ObjectCreate with a new object of that spec under <paramref name="newId"/>.</summary>
        IEnumerator CreateFromRequest(int n, ulong newId)
        {
            P.ClientMessage create = null;
            yield return h.WaitFor(Kind.ObjectCreate, n, m => create = m);
            var info = new P.ObjectInfo { Id = newId, OwnerId = "owner-1", Spec = create.ObjectCreate.Spec.Clone() };
            h.Server.Send(new P.ServerMessage { ReplyTo = create.Seq, ObjectCreated = new P.ObjectCreated { Object = info, ByAvatarId = 7 } });
            yield return Wait.For(() => S.Objects.Contains(newId), 5f, "recreated");
        }

        [UnityTest]
        public IEnumerator UndoingTheDeletionOfAScriptedObject_GivesItsScriptBack()
        {
            yield return Select(Door);
            P.ClientMessage get = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => get = m);
            h.Server.Send(Info(get.Seq, Door, "-- old", P.ScriptState.Running));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Running, 5f, "the script");

            // Deleting a scripted object fetches its script first (the server answers in order), then deletes.
            S.Build.DeleteSelection();
            P.ClientMessage fetch = null, del = null;
            yield return h.WaitFor(Kind.ScriptGet, 2, m => fetch = m);
            yield return h.WaitFor(Kind.ObjectDelete, 1, m => del = m);
            Assert.AreEqual(Door, fetch.ScriptGet.ObjectId);
            Assert.Less(fetch.Seq, del.Seq, "the fetch goes out before the delete");
            h.Server.Send(Info(fetch.Seq, Door, "-- the door's script, saved since", P.ScriptState.Running));
            h.Server.Send(new P.ServerMessage { ReplyTo = del.Seq, ObjectDeleted = new P.ObjectDeleted { Id = Door, ByAvatarId = 7 } });
            yield return Wait.For(() => !S.Objects.Contains(Door), 5f, "deleted");
            Assert.AreEqual("-- the door's script, saved since", S.KnownScriptSource(Door));

            // Undo: the object comes back with a new id, and then its script is set on it.
            S.Build.Undo();
            yield return CreateFromRequest(1, 50);
            P.ClientMessage set = null;
            yield return h.WaitFor(Kind.ScriptSet, 1, m => set = m);
            Assert.AreEqual(50UL, set.ScriptSet.ObjectId);
            Assert.AreEqual("-- the door's script, saved since", set.ScriptSet.Source);
            int notices = S.Notices.Count;
            h.Server.Send(Info(set.Seq, 50, set.ScriptSet.Source, P.ScriptState.Running));
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(0, S.PendingScriptRequests);
            Assert.AreEqual(notices, S.Notices.Count, "no notice when it works");

            // Redo deletes it again (fetching first), undo brings it back once more with the script.
            S.Build.Redo();
            P.ClientMessage fetch2 = null, del2 = null;
            yield return h.WaitFor(Kind.ScriptGet, 3, m => fetch2 = m);
            // Redo of a deletion is a guarded delete of the restored object (U2), not an ordinary one.
            yield return h.WaitFor(Kind.ObjectDeleteGuarded, 1, m => del2 = m);
            Assert.AreEqual(50UL, del2.ObjectDeleteGuarded.Id);
            Assert.AreEqual(1, h.Server.Of(Kind.ObjectDelete).Count, "only the user's own delete was ordinary");
            // This time the fetch is refused (say, the rights changed): undo still uses what it knew.
            h.Server.Send(Refusal(fetch2.Seq, P.ErrorCode.PermissionDenied, "not yours"));
            h.Server.Send(new P.ServerMessage { ReplyTo = del2.Seq, ObjectDeleted = new P.ObjectDeleted { Id = 50, ByAvatarId = 7 } });
            yield return Wait.For(() => !S.Objects.Contains(50), 5f, "deleted again");
            yield return Wait.For(() => S.Build.CanUndo, 5f, "the guarded delete settled");
            Assert.AreEqual(notices, S.Notices.Count, "a refused fetch is silent");
            S.Build.Undo();
            yield return CreateFromRequest(2, 51);
            yield return h.WaitFor(Kind.ScriptSet, 2, m => set = m);
            Assert.AreEqual(51UL, set.ScriptSet.ObjectId);
            Assert.AreEqual("-- the door's script, saved since", set.ScriptSet.Source);

            // If setting it is refused, a warning says the script did not come back.
            h.Server.Send(Refusal(set.Seq, P.ErrorCode.Script, "scripting is off"));
            yield return Wait.For(() => S.Notices.Count > notices, 5f, "a notice");
            StringAssert.Contains("could not be restored", S.Notices.Last());
        }

        [UnityTest]
        public IEnumerator UndoingTheDeletionOfAPlainObject_SetsNoScript()
        {
            yield return Select(Box);
            yield return h.WaitFor(Kind.ScriptGet, 1, _ => { }); // the editor's own
            yield return DeleteSelected(Box, 1);
            Assert.AreEqual(1, h.Server.Of(Kind.ScriptGet).Count(m => m.ScriptGet.ObjectId == Box),
                "no fetch before deleting an object without a script");
            S.Build.Undo();
            yield return CreateFromRequest(1, 60);
            yield return FakeSessionHarness.Frames(10);
            Assert.AreEqual(0, h.Server.Of(Kind.ScriptSet).Count, "nothing to restore");
        }

        [UnityTest]
        public IEnumerator Editor_FailedState_MapsErrorAndLine()
        {
            yield return Select(Door);
            P.ClientMessage get = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => get = m);
            h.Server.Send(Info(get.Seq, Door, "x =\n= 1", P.ScriptState.Failed, "unexpected symbol near '='", 2));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Failed, 5f, "the failed state");
            Assert.AreEqual("unexpected symbol near '='", h.Editor.ErrorMessage);
            Assert.AreEqual(2, h.Editor.ErrorLine);
        }

        [UnityTest]
        public IEnumerator Editor_SaveAndRemove_SendScriptSet_AndARefusalShowsInTheEditor()
        {
            yield return Select(Door);
            P.ClientMessage get = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => get = m);
            h.Server.Send(Info(get.Seq, Door, "-- old", P.ScriptState.Running));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Running, 5f, "the script");

            h.Editor.Code.ReplaceAll("-- new");
            h.Editor.Save();
            P.ClientMessage save = null;
            yield return h.WaitFor(Kind.ScriptSet, 1, m => save = m);
            Assert.AreEqual(Door, save.ScriptSet.ObjectId);
            Assert.AreEqual("-- new", save.ScriptSet.Source);
            Assert.AreEqual(ScriptEditorStatus.Saving, h.Editor.Status);

            int notices = S.Notices.Count;
            h.Server.Send(Refusal(save.Seq, P.ErrorCode.Script, ""));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Running, 5f, "the refusal");
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.Script), h.Editor.Notice);
            Assert.AreEqual(notices, S.Notices.Count, "no generic error toast as well");
            Assert.IsTrue(h.Editor.HasUnsavedChanges, "the text is kept");

            h.Editor.Code.ReplaceAll("-- old");
            h.Editor.RequestRemove();
            // The confirmation dialog.
            yield return FakeSessionHarness.Frames(2);
            if (h.UI.Confirm.IsVisible) h.UI.Confirm.Confirm();
            P.ClientMessage remove = null;
            yield return h.WaitFor(Kind.ScriptSet, 2, m => remove = m);
            Assert.AreEqual(Door, remove.ScriptSet.ObjectId);
            Assert.AreEqual("", remove.ScriptSet.Source, "an empty source removes the script");
            h.Server.Send(Info(remove.Seq, Door, "", P.ScriptState.None));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.NoScript, 5f, "no script");
        }

        [UnityTest]
        public IEnumerator Editor_LateReplyForAnotherObject_IsIgnored_AndAGetRefusalSaysNotAllowed()
        {
            yield return Select(Door);
            P.ClientMessage first = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => first = m);
            yield return Select(Box);
            P.ClientMessage second = null;
            yield return h.WaitFor(Kind.ScriptGet, 2, m => second = m);
            Assert.AreEqual(Box, second.ScriptGet.ObjectId);

            h.Server.Send(Info(first.Seq, Door, "-- the door's", P.ScriptState.Running));
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(Box, h.Editor.ObjectId);
            Assert.AreEqual(ScriptEditorStatus.Loading, h.Editor.Status, "the door's late answer does not land on the box");
            Assert.AreEqual("", h.Editor.Source);

            h.Server.Send(Refusal(second.Seq, P.ErrorCode.PermissionDenied, "not yours"));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.NotAllowed, 5f, "not allowed");
            Assert.AreEqual(0, S.PendingScriptRequests);
        }

        [UnityTest]
        public IEnumerator PushedFailure_UpdatesTheEditorIfSelected_OtherwiseANotice()
        {
            yield return Select(Door);
            P.ClientMessage get = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => get = m);
            h.Server.Send(Info(get.Seq, Door, "-- door", P.ScriptState.Running));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Running, 5f, "the script");

            int notices = S.Notices.Count;
            h.Server.Send(Info(0, Door, "-- door", P.ScriptState.Failed, "attempt to call a nil value", 3));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Failed, 5f, "the pushed failure");
            Assert.AreEqual(3, h.Editor.ErrorLine);
            Assert.AreEqual(notices, S.Notices.Count, "the editor shows it; no notice needed");

            h.Server.Send(Info(0, Box, "-- box", P.ScriptState.Failed, "out of instructions", 7));
            yield return Wait.For(() => S.Notices.Count > notices, 5f, "a notice");
            StringAssert.Contains("box", S.Notices.Last());
            StringAssert.Contains("out of instructions", S.Notices.Last());
            StringAssert.Contains("line 7", S.Notices.Last());
            Assert.AreEqual(Door, h.Editor.ObjectId);
            Assert.AreEqual(2, S.ScriptFailuresPushed);
        }

        [UnityTest]
        public IEnumerator Reconnect_ForgetsPendingRequests_AndTakesTheNewWelcomesFlags()
        {
            yield return Select(Door);
            P.ClientMessage get = null;
            yield return h.WaitFor(Kind.ScriptGet, 1, m => get = m);
            Assert.AreEqual(1, S.PendingScriptRequests);

            h.Server.Welcome = () =>
            {
                var w = FakeServer.DefaultWelcome();
                w.World.ScriptsEnabled = false;
                w.Limits.MaxScriptBytes = 2048;
                return w;
            };
            h.Server.Current.Drop();
            yield return Wait.For(() => S.WelcomeCount == 2 && S.SnapshotComplete, 10f, "the reconnect");
            // The selection survives the reconnect (BuildReconnectSessionTests), so the editor asks for the door's
            // script again on the new connection; the old request is forgotten, not still pending beside it.
            P.ClientMessage again = null;
            yield return h.WaitFor(Kind.ScriptGet, 2, m => again = m);
            Assert.AreEqual(1, S.PendingScriptRequests, "only the new connection's request");
            Assert.AreEqual(Door, h.Editor.ObjectId);
            Assert.AreEqual(ScriptEditorStatus.Loading, h.Editor.Status, "nothing stale is shown while it loads");
            Assert.IsFalse(h.Editor.ScriptingEnabled);
            Assert.AreEqual(2048, h.Editor.MaxScriptBytes);

            // An answer carrying the old seq on the new connection is not ours.
            if (get.Seq != again.Seq) h.Server.Send(Info(get.Seq, Door, "-- stale", P.ScriptState.Running));
            yield return FakeSessionHarness.Frames(5);
            Assert.AreEqual(ScriptEditorStatus.Loading, h.Editor.Status);
            h.Server.Send(Info(again.Seq, Door, "-- door", P.ScriptState.Disabled));
            yield return Wait.For(() => h.Editor.Status == ScriptEditorStatus.Disabled, 5f, "disabled");
            Assert.IsFalse(h.Editor.CanSave);
        }

        // ---------------------------------------------------------------- chat

        [UnityTest]
        public IEnumerator ObjectChat_ShowsTheObjectsName_MarkedAsAnObject_AndIsNoPerson()
        {
            int people = S.People.Count;
            h.Server.Send(new P.ServerMessage
            {
                ChatMessage = new P.ChatMessage
                {
                    Entry = new P.ChatEntry
                    {
                        SenderObjectId = Door, SenderAvatarId = 0, SenderKind = P.ClientKind.Script,
                        SenderName = "front door", Channel = P.ChatChannel.Local, Text = "Welcome home", TimestampMs = 1,
                    },
                },
            });
            yield return Wait.For(() => h.UI.Chat.Lines.Any(l => l.Text == "Welcome home"), 5f, "the line");
            var line = h.UI.Chat.Lines.Last();
            Assert.IsTrue(line.SenderIsObject);
            Assert.IsFalse(line.SenderIsAgent);
            Assert.AreEqual("front door", line.SenderName);
            yield return FakeSessionHarness.Frames(2);
            var badge = h.UI.RootElement.Query<Label>(className: "tv-badge--object").ToList();
            Assert.AreEqual(1, badge.Count, "one object badge");
            Assert.AreEqual(1, h.UI.RootElement.Query<Label>(className: "tv-chat-line__name--object").ToList().Count);
            Assert.AreEqual(people, S.People.Count, "an object is not a person");
            Assert.AreEqual(0, S.RemoteAvatars.Count, "nor an avatar");
        }
    }
}
