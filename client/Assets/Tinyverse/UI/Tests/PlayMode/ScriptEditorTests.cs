using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tinyverse.UI.Tests
{
    /// <summary>The build panel's Script section and floating-text field, driven with a fake glue.</summary>
    public class ScriptEditorTests : UITestBase
    {
        /// <summary>Stands in for the Bootstrap glue: records what the panel asks for and answers on demand.</summary>
        sealed class FakeGlue
        {
            readonly ScriptEditor _editor;
            public readonly List<ulong> Requests = new List<ulong>();
            public readonly List<(ulong id, string source)> Saves = new List<(ulong, string)>();
            public readonly List<ulong> Removes = new List<ulong>();
            public readonly Dictionary<ulong, string> Server = new Dictionary<ulong, string>();

            public FakeGlue(ScriptEditor editor)
            {
                _editor = editor;
                editor.ScriptRequested += Requests.Add;
                editor.SaveRequested += (id, s) => Saves.Add((id, s));
                editor.RemoveRequested += Removes.Add;
            }

            /// <summary>Answers the last request with what the fake server holds.</summary>
            public bool AnswerRunning(ulong id) =>
                _editor.ShowScript(id, Server.TryGetValue(id, out var s) ? s : "", Server.ContainsKey(id) ? ScriptState.Running : ScriptState.None);
        }

        const string Door = "-- door\nlocal open = false\n\nfunction on_touch(who)\n  open = not open\nend\n";

        BuildPanel B => UI.Build;
        ScriptEditor S => UI.Build.Script;
        FakeGlue Glue;

        [SetUp]
        public void ShowBuild()
        {
            UI.ShowScreen(UIScreen.Hud);
            UI.SetBuildMode(true);
            Glue = new FakeGlue(S);
        }

        static SelectedObjectInfo Obj(ulong id, string text = null) => new SelectedObjectInfo
        {
            Id = id, Name = "Object " + id, Shape = ShapeKind.Box, Scale = Vector3.one, Color = Color.white, Solid = true,
            OwnerName = "you", Text = text,
        };

        /// <summary>Selects an object and opens the Script tab, where the editor lives.</summary>
        void Select(ulong id, bool editable = true)
        {
            B.SetSelection(Obj(id), editable);
            B.ShowTab(BuildTab.Script);
        }

        void Type(string text) => Change(S.Code.Field, text);

        [Test]
        public void HiddenWithoutSelectionAndFontLoads()
        {
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.NothingSelected));
            Assert.That(Shown(B.Root.Q("scriptSection")), Is.False);
            Assert.That(Resources.Load<Font>(ScriptEditor.FontPath), Is.Not.Null, "monospace font in Resources");
            Assert.That(S.Code.Field.style.unityFontDefinition.value.font, Is.Not.Null, "editor uses it");
            Assert.That(Glue.Requests, Is.Empty);
        }

        [Test]
        public void LoadingShowsSourceAndState()
        {
            Select(7);
            Assert.That(Glue.Requests, Is.EqualTo(new ulong[] { 7 }), "asks once on selection");
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Loading));
            Assert.That(S.StatusText, Does.StartWith("Loading"));
            Assert.That(S.CanSave, Is.False, "nothing to save before the answer");
            Assert.That(Shown(B.Root.Q("scriptSection")), Is.True);

            B.SetSelection(Obj(7)); // the glue refreshes the selection often
            Assert.That(Glue.Requests.Count, Is.EqualTo(1), "same object: no new request");

            Assert.That(S.ShowScript(7, Door, ScriptState.Running), Is.True);
            Assert.That(S.Source, Is.EqualTo(Door));
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Running));
            Assert.That(S.StatusText, Is.EqualTo("Running."));
            Assert.That(S.HasUnsavedChanges, Is.False);
            Assert.That(S.CanSave, Is.True, "saving again restarts it");
            Assert.That(S.CanRemove, Is.True);
            Assert.That(S.StartersShown, Is.False);
            Assert.That(S.Code.Gutter.text, Does.StartWith("1\n2\n3\n4"));
            Assert.That(S.Code.Gutter.text.Split('\n').Length, Is.EqualTo(ScriptText.LineCount(Door)));

            Click(S.ReloadButton);
            Assert.That(Glue.Requests, Is.EqualTo(new ulong[] { 7, 7 }), "Reload asks again");
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Loading));
        }

        [Test]
        public void EachStateHasItsStatusLine()
        {
            Select(1);
            S.ShowScript(1, "", ScriptState.None);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.NoScript));
            Assert.That(S.StatusText, Is.EqualTo("No script yet."));
            Assert.That(S.StartersShown, Is.True, "starters offered for an object without a script");
            Assert.That(S.CanRemove, Is.False);
            Assert.That(S.CanSave, Is.False, "empty text");

            S.ShowScript(1, Door, ScriptState.Running);
            Assert.That(S.StatusText, Is.EqualTo("Running."));
            Assert.That(Shown(S.ErrorButton), Is.False);

            S.ShowScript(1, Door, ScriptState.Failed, "attempt to call a nil value (global 'sey')", 5);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Failed));
            Assert.That(S.StatusText, Is.EqualTo("Stopped with an error on line 5."));
            Assert.That(S.ErrorMessage, Is.EqualTo("attempt to call a nil value (global 'sey')"));
            Assert.That(S.ErrorLine, Is.EqualTo(5));
            Assert.That(Shown(S.ErrorButton), Is.True);
            Assert.That(S.ErrorButton.Q<Label>().text, Is.EqualTo("Line 5: attempt to call a nil value (global 'sey')"));

            S.ShowScript(1, Door, ScriptState.Failed, "too many aborted events", 0);
            Assert.That(S.StatusText, Is.EqualTo("Stopped with an error."));
            Assert.That(S.ErrorButton.enabledSelf, Is.False, "no line to go to");

            S.ShowScript(1, Door, ScriptState.Disabled);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Disabled));
            Assert.That(S.StatusText, Is.EqualTo(ScriptEditor.DisabledText));
            Assert.That(S.Source, Is.EqualTo(Door), "the script can still be read");
            Assert.That(S.CanSave || S.CanRemove, Is.False);

            S.ShowScript(1, Door, ScriptState.Running);
            S.Save();
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Saving));
            Assert.That(S.StatusText, Is.EqualTo("Saving..."));
            Assert.That(S.CanSave, Is.False, "no double save");

            Select(2, editable: false);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.NotAllowed));
            Assert.That(S.StatusText, Is.EqualTo(ScriptEditor.NotAllowedText));
            Assert.That(Glue.Requests, Is.EqualTo(new ulong[] { 1 }), "nothing asked for an object the user may not edit");
            Assert.That(Shown(B.Root.Q("scriptBody")), Is.False, "no editor");
            Assert.That(S.Source, Is.Empty);

            Select(3);
            Assert.That(S.ShowRefusal(3, "you may not edit this object"), Is.True);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.NotAllowed), "a refused request means no access");
            Assert.That(S.Notice, Is.EqualTo("you may not edit this object"));
        }

        [UnityTest]
        public IEnumerator ClickingTheErrorGoesToItsLine()
        {
            Select(1);
            S.ShowScript(1, Door, ScriptState.Failed, "'end' expected near <eof>", 4);
            Assert.That(S.Code.MarkedLine, Is.EqualTo(4), "the line is marked");
            Assert.That(S.Code.Gutter.text, Does.Contain("<b>4</b>"), "its number is highlighted");
            yield return null;
            Assert.That(Shown(S.Code.Marker), Is.True);

            Click(S.ErrorButton);
            yield return null;
            yield return null;
            Assert.That(S.Code.HasFocus, Is.True, "the editor takes focus");
            Assert.That(S.Code.CaretIndex, Is.EqualTo(ScriptText.IndexOfLine(Door, 4)));
            Assert.That(S.Code.CaretLine, Is.EqualTo(4));

            S.ShowScript(1, Door, ScriptState.Running);
            Assert.That(S.Code.MarkedLine, Is.EqualTo(0), "fixed: no mark");
            yield return null;
            Assert.That(Shown(S.Code.Marker), Is.False);
        }

        [Test]
        public void UnsavedMarkerAndDraftsKeptPerObject()
        {
            Glue.Server[1] = Door;
            Select(1);
            Glue.AnswerRunning(1);
            Assert.That(Shown(S.DirtyMarker), Is.False);

            Type(Door + "-- more\n");
            Assert.That(S.HasUnsavedChanges, Is.True);
            Assert.That(Shown(S.DirtyMarker), Is.True, "marked unsaved");
            Type(Door);
            Assert.That(S.HasUnsavedChanges, Is.False, "back to the saved text");
            Type(Door + "-- more\n");

            Select(2);
            Assert.That(S.HasDraft(1), Is.True, "the draft is kept, not lost");
            Assert.That(S.DraftCount, Is.EqualTo(1));
            Assert.That(S.Source, Is.Empty, "the other object's script is loading");
            Assert.That(Shown(S.DirtyMarker), Is.False);
            Glue.AnswerRunning(2);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.NoScript));

            Select(1);
            Assert.That(S.Source, Is.EqualTo(Door + "-- more\n"), "draft restored at once");
            Assert.That(S.Notice, Is.EqualTo(ScriptEditor.DraftRestoredText), "and the user is told");
            Assert.That(S.HasDraft(1), Is.False);
            Glue.AnswerRunning(1);
            Assert.That(S.Source, Is.EqualTo(Door + "-- more\n"), "the answer does not replace the draft");
            Assert.That(S.HasUnsavedChanges, Is.True);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Running));

            // Deselecting keeps it too.
            B.ClearSelection();
            Assert.That(S.HasDraft(1), Is.True);
            Assert.That(Shown(B.Root.Q("scriptSection")), Is.False);

            // Reload discards it, after asking.
            Select(1);
            Glue.AnswerRunning(1);
            Click(S.ReloadButton);
            Assert.That(UI.Confirm.IsVisible, Is.True, "asks before discarding");
            Assert.That(Glue.Requests.Count, Is.EqualTo(4));
            UI.Confirm.Confirm();
            Assert.That(Glue.Requests.Count, Is.EqualTo(5));
            Assert.That(S.Source, Is.EqualTo(Door));
            Assert.That(S.HasUnsavedChanges, Is.False);
        }

        [Test]
        public void SaveAndRemoveRaiseTheirEvents()
        {
            Select(9);
            S.ShowScript(9, "", ScriptState.None);
            Type("function on_touch(who) say('hi') end");
            Click(S.SaveButton);
            Assert.That(Glue.Saves, Is.EqualTo(new[] { (9UL, "function on_touch(who) say('hi') end") }));
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Saving));
            Assert.That(S.Code.IsReadOnly, Is.True, "no edits while saving");

            S.ShowScript(9, "function on_touch(who) say('hi') end", ScriptState.Running);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Running));
            Assert.That(S.HasUnsavedChanges, Is.False, "saved");
            Assert.That(Shown(S.DirtyMarker), Is.False);

            // Ctrl+S in the editor saves too.
            Type("function on_touch(who) say('hello') end");
            PressKey(S.Code.Field, KeyCode.S, '\0', EventModifiers.Control);
            Assert.That(Glue.Saves.Count, Is.EqualTo(2));
            Assert.That(Glue.Saves[1].source, Is.EqualTo("function on_touch(who) say('hello') end"));
            S.ShowScript(9, Glue.Saves[1].source, ScriptState.Running);

            // A refused save keeps the text and says why.
            Type("x = 1");
            S.Save();
            Assert.That(S.ShowRefusal(9, "Scripting is switched off in this world."), Is.True);
            Assert.That(S.Source, Is.EqualTo("x = 1"));
            Assert.That(S.Notice, Is.EqualTo("Scripting is switched off in this world."));
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Running), "back to the script's state");
            Type(Glue.Saves[1].source);

            // Remove asks first; cancelling does nothing.
            Click(S.RemoveButton);
            Assert.That(UI.Confirm.IsVisible, Is.True);
            UI.Confirm.Cancel();
            Assert.That(Glue.Removes, Is.Empty);
            Click(S.RemoveButton);
            UI.Confirm.Confirm();
            Assert.That(Glue.Removes, Is.EqualTo(new ulong[] { 9 }));
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Removing));
            S.ShowScript(9, "", ScriptState.None);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.NoScript));
            Assert.That(S.Source, Is.Empty);
            Assert.That(S.HasUnsavedChanges, Is.False);
            Assert.That(S.CanRemove, Is.False);
            Assert.That(Glue.Saves.Count, Is.EqualTo(3), "remove is not a save");
        }

        [Test]
        public void RefusedRemoveGivesTheTextBack()
        {
            Select(9);
            S.ShowScript(9, Door, ScriptState.Running);
            S.RequestRemove();
            UI.Confirm.Confirm();
            Assert.That(S.Source, Is.Empty);
            S.ShowRefusal(9, "Rate limited.");
            Assert.That(S.Source, Is.EqualTo(Door));
            Assert.That(S.HasUnsavedChanges, Is.False);
            Assert.That(S.Notice, Is.EqualTo("Rate limited."));
        }

        [Test]
        public void LateAnswersForAnotherObjectAreIgnored()
        {
            Select(1);
            Select(2);
            Assert.That(S.ShowScript(1, Door, ScriptState.Failed, "boom", 1), Is.False);
            Assert.That(S.ObjectId, Is.EqualTo((ulong?)2));
            Assert.That(S.Source, Is.Empty);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Loading));
            Assert.That(S.ShowRefusal(1, "no"), Is.False);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Loading));

            B.ClearSelection();
            Assert.That(S.ShowScript(2, Door, ScriptState.Running), Is.False, "nothing selected");
            Select(3, editable: false);
            Assert.That(S.ShowScript(3, Door, ScriptState.Running), Is.False, "never shown to someone who may not edit");
            Assert.That(S.Source, Is.Empty);
        }

        [Test]
        public void AnAnswerDoesNotClobberUnsavedEdits()
        {
            Select(4);
            S.ShowScript(4, Door, ScriptState.Running);
            Type("-- my edit\n" + Door);
            // The running script fails while the user is typing: the server pushes ScriptInfo.
            Assert.That(S.ShowScript(4, Door, ScriptState.Failed, "runtime error", 3), Is.True);
            Assert.That(S.Source, Is.EqualTo("-- my edit\n" + Door), "text kept");
            Assert.That(S.HasUnsavedChanges, Is.True);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Failed), "status still updated");
            Assert.That(S.ErrorLine, Is.EqualTo(3));
            Assert.That(S.SavedSource, Is.EqualTo(Door));

            // An answer while typing before the first load is kept too.
            Select(5);
            Type("print(1)");
            S.ShowScript(5, "", ScriptState.None);
            Assert.That(S.Source, Is.EqualTo("print(1)"));
        }

        [Test]
        public void ByteCounterAndLimit()
        {
            Select(1);
            S.ShowScript(1, "", ScriptState.None);
            Assert.That(S.MaxScriptBytes, Is.EqualTo(16 * 1024), "default 16 KB");
            Assert.That(S.SizeLabel.text, Is.EqualTo("0 B of 16 KB"));

            Type("say('héllo €')"); // é is 2 bytes, € is 3
            Assert.That(S.ByteCount, Is.EqualTo(17));
            Assert.That(S.SizeLabel.text, Is.EqualTo("17 B of 16 KB"));
            Type("-- \U0001F600"); // an emoji is 4 bytes (2 UTF-16 units)
            Assert.That(S.ByteCount, Is.EqualTo(7));

            S.MaxScriptBytes = 10;
            Type("0123456789");
            Assert.That(S.IsOverLimit, Is.False, "exactly at the limit");
            Assert.That(S.CanSave, Is.True);
            Type("012345678é");
            Assert.That(S.ByteCount, Is.EqualTo(11));
            Assert.That(S.IsOverLimit, Is.True, "counted in bytes, not characters");
            Assert.That(S.CanSave, Is.False);
            Assert.That(S.SizeLabel.ClassListContains("tv-script__size--over"), Is.True);
            S.Save();
            Assert.That(Glue.Saves, Is.Empty);

            S.MaxScriptBytes = 2048;
            Assert.That(S.CanSave, Is.True);
            Assert.That(S.SizeLabel.text, Is.EqualTo("11 B of 2 KB"));
        }

        [Test]
        public void ScriptingSwitchedOff()
        {
            S.ScriptingEnabled = false;
            Select(1);
            Assert.That(Glue.Requests, Is.EqualTo(new ulong[] { 1 }), "scripts can still be read");
            S.ShowScript(1, Door, ScriptState.Running);
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Disabled));
            Assert.That(S.StatusText, Is.EqualTo(ScriptEditor.DisabledText));
            Assert.That(S.Source, Is.EqualTo(Door));
            Assert.That(S.CanSave, Is.False);
            Assert.That(S.CanRemove, Is.False);
            Assert.That(S.Code.IsReadOnly, Is.True);
            S.Save();
            S.RequestRemove();
            Assert.That(Glue.Saves, Is.Empty);
            Assert.That(UI.Confirm.IsVisible, Is.False);

            S.ScriptingEnabled = true;
            Assert.That(S.Status, Is.EqualTo(ScriptEditorStatus.Running));
            Assert.That(S.CanSave, Is.True);
            Assert.That(S.Code.IsReadOnly, Is.False);
        }

        [Test]
        public void StartersInsertCodeAndHelpOpens()
        {
            Select(1);
            S.ShowScript(1, "", ScriptState.None);
            var buttons = S.StartersRow.Query<Button>().ToList();
            Assert.That(buttons.Count, Is.EqualTo(ScriptSnippets.All.Count));
            Assert.That(buttons.Count, Is.InRange(2, 3));
            Click(buttons[0]);
            Assert.That(S.Source, Is.EqualTo(ScriptSnippets.All[0].Source));
            Assert.That(S.HasUnsavedChanges, Is.True);
            Assert.That(S.StartersShown, Is.False, "gone once there is text");
            Assert.That(S.CanSave, Is.True);

            Assert.That(S.IsHelpOpen, Is.False);
            Click(S.HelpButton);
            Assert.That(S.IsHelpOpen, Is.True);
            var lines = B.Root.Q("scriptHelp").Query<Label>().ToList().ConvertAll(l => l.text);
            Assert.That(lines, Does.Contain("on_touch(who)").And.Contain("self:set_text(text)").And.Contain("say(text)"));
            Click(S.HelpButton);
            Assert.That(S.IsHelpOpen, Is.False);

            Assert.That(B.Root.parent.ClassListContains("tv-build-slot--wide"), Is.False);
            Click(S.WideButton);
            Assert.That(S.IsWide, Is.True);
            Assert.That(B.Root.parent.ClassListContains("tv-build-slot--wide"), Is.True, "the panel widens");
            Click(S.WideButton);
            Assert.That(B.Root.parent.ClassListContains("tv-build-slot--wide"), Is.False);
        }

        [UnityTest]
        public IEnumerator TabIndentsAndKeepsFocus()
        {
            Select(1);
            S.ShowScript(1, "", ScriptState.None);
            S.Code.Focus();
            yield return null;
            Assert.That(S.Code.HasFocus, Is.True);
            PressKey(S.Code.Field, KeyCode.Tab);
            PressKey(S.Code.Field, KeyCode.None, '\t'); // the character event of the same press
            Assert.That(S.Source, Is.EqualTo(ScriptText.Indent), "spaces, once");
            using (var e = NavigationMoveEvent.GetPooled(NavigationMoveEvent.Direction.Next))
            {
                e.target = S.Code.Field;
                S.Code.Field.SendEvent(e);
            }
            yield return null;
            Assert.That(S.Code.HasFocus, Is.True, "Tab does not move focus");
            Type("    x = 1");
            S.Code.Field.SelectRange(6, 6);
            PressKey(S.Code.Field, KeyCode.Tab, '\0', EventModifiers.Shift);
            Assert.That(S.Source, Is.EqualTo("  x = 1"), "Shift+Tab outdents");
        }

        [UnityTest]
        public IEnumerator FocusInTheEditorSuppressesShortcuts()
        {
            Select(1);
            S.ShowScript(1, Door, ScriptState.Running);
            int toggles = 0;
            UI.BuildModeToggled += () => toggles++;
            var tools = new List<BuildTool>();
            B.ToolSelected += tools.Add;

            S.Code.Focus();
            yield return null;
            Assert.That(UI.IsTextInputFocused, Is.True, "the code editor counts as text input");
            Assert.That(UI.HandleKey(Key.B), Is.False);
            Assert.That(UI.HandleKey(Key.Digit3), Is.False);
            Assert.That(UI.HandleKey(Key.Enter), Is.False);
            Assert.That(UI.HandleKey(Key.P), Is.False);
            Assert.That(toggles, Is.EqualTo(0));
            Assert.That(tools, Is.Empty);
            Assert.That(UI.Chat.IsInputOpen, Is.False, "Enter does not open chat");
            Assert.That(UI.People.IsVisible, Is.False);

            Assert.That(UI.HandleEscape(), Is.EqualTo("blur"), "Escape leaves the editor");
            yield return null;
            Assert.That(UI.IsTextInputFocused, Is.False);
            Assert.That(UI.HandleKey(Key.Digit3), Is.True, "shortcuts back");

            B.ShowTab(BuildTab.Object); // the floating-text field is on the Object page
            B.FloatingTextField.Focus();
            yield return null;
            Assert.That(UI.IsTextInputFocused, Is.True, "the floating-text field too");
            Assert.That(UI.HandleKey(Key.B), Is.False);
        }

        [Test]
        public void FloatingTextFieldAndItsLimit()
        {
            B.SetSelection(Obj(3, "Open"));
            Assert.That(B.FloatingTextField.value, Is.EqualTo("Open"));
            Assert.That(B.MaxFloatingTextLength, Is.EqualTo(100));
            Assert.That(B.FloatingTextField.maxLength, Is.EqualTo(100));
            var got = new List<string>();
            B.FloatingTextChanged += got.Add;

            Change(B.FloatingTextField, " Open daily ");
            PressKey(B.FloatingTextField, KeyCode.Return);
            Assert.That(got, Is.EqualTo(new[] { "Open daily" }));
            Assert.That(B.Selection.Text, Is.EqualTo("Open daily"));
            B.CommitFloatingText("Open daily");
            Assert.That(got.Count, Is.EqualTo(1), "unchanged raises nothing");

            B.CommitFloatingText(new string('a', 150));
            Assert.That(got[1].Length, Is.EqualTo(100), "cut to the limit");

            B.MaxFloatingTextLength = 5;
            Assert.That(B.FloatingTextField.maxLength, Is.EqualTo(5));
            B.CommitFloatingText("Closed");
            Assert.That(got[2], Is.EqualTo("Close"));
            B.CommitFloatingText("");
            Assert.That(got[3], Is.EqualTo(""), "empty removes it");

            B.SetSelection(Obj(4, "Theirs"), editable: false);
            Assert.That(B.FloatingTextField.isReadOnly, Is.True);
            B.CommitFloatingText("Mine");
            Assert.That(got.Count, Is.EqualTo(4), "read-only raises nothing");
        }
    }
}
