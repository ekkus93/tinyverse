using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// The Script section of the build panel for the selected object: a code editor, Save and Remove,
    /// the script's state with any error and its line, a size counter, starter snippets and a short
    /// reference. It never talks to the network: it raises <see cref="ScriptRequested"/>,
    /// <see cref="SaveRequested"/> and <see cref="RemoveRequested"/>, and the glue answers with
    /// <see cref="ShowScript"/> or <see cref="ShowRefusal"/>.
    /// <para>
    /// Answers for an object that is no longer selected are ignored. An answer never overwrites text the
    /// user has changed and not saved; it only updates the status. Unsaved text is kept per object when
    /// the selection changes, and restored (with a note) when that object is selected again.
    /// </para>
    /// </summary>
    public sealed class ScriptEditor
    {
        public const string FontPath = UIResources.Folder + "Fonts/DejaVuSansMono";
        public const string NotAllowedText = "You may not edit this object's script.";
        public const string DisabledText = "Scripting is switched off in this world. You can read the script but not save it.";
        public const string DraftRestoredText = "Your unsaved changes from before are kept here. Save them, or Reload to discard them.";

        readonly VisualElement _root;
        readonly ConfirmDialog _confirm;
        readonly CodeEditor _code;
        readonly VisualElement _body;
        readonly Label _dirty;
        readonly VisualElement _statusDot;
        readonly Label _statusText;
        readonly Button _error;
        readonly Label _errorText;
        readonly Label _note;
        readonly VisualElement _starters;
        readonly Label _size;
        readonly Button _save, _remove, _reload, _helpButton, _wideButton;
        readonly VisualElement _help;
        readonly Dictionary<ulong, string> _drafts = new Dictionary<ulong, string>();

        ulong? _objectId;
        bool _editable;
        bool _hasResult;
        string _baseline = "";
        ScriptState _state;
        string _errorMessage;
        int _errorLine;
        string _notice;
        bool _noticeIsWarning;
        string _beforeRemove;
        int _maxBytes = ScriptText.DefaultMaxBytes;
        bool _scriptingEnabled = true;
        bool _initialised;

        /// <summary>The panel wants the script of this object (on selection, and on Reload). Answer with <see cref="ShowScript"/> or <see cref="ShowRefusal"/>.</summary>
        public event Action<ulong> ScriptRequested;
        /// <summary>Save: (object id, source). The source is never empty; removing raises <see cref="RemoveRequested"/>.</summary>
        public event Action<ulong, string> SaveRequested;
        /// <summary>Remove the object's script (the user confirmed). The glue sends an empty source.</summary>
        public event Action<ulong> RemoveRequested;
        /// <summary>The wide layout was switched on or off (the panel widens to give the code room).</summary>
        public event Action<bool> WideChanged;
        /// <summary><see cref="Status"/> may have changed (the build panel's selection bar follows it).</summary>
        public event Action<ScriptEditorStatus> StatusChanged;

        /// <summary>The object whose script is shown, or null.</summary>
        public ulong? ObjectId => _objectId;
        public ScriptEditorStatus Status { get; private set; } = ScriptEditorStatus.NothingSelected;
        public string StatusText => _statusText.text;
        /// <summary>The error of a failed script, or null.</summary>
        public string ErrorMessage => Status == ScriptEditorStatus.Failed ? _errorMessage : null;
        /// <summary>The 1-based line of the error, or 0.</summary>
        public int ErrorLine => Status == ScriptEditorStatus.Failed ? _errorLine : 0;
        /// <summary>A note under the status: a refusal, or that an earlier draft was restored. Null when none.</summary>
        public string Notice => _notice;
        /// <summary>The source in the editor.</summary>
        public string Source => _code.Text;
        /// <summary>The source as the server last reported it.</summary>
        public string SavedSource => _baseline;
        public bool HasUnsavedChanges => _objectId.HasValue && _editable && Source != _baseline;
        public int ByteCount => ScriptText.ByteCount(Source);
        public bool IsOverLimit => ByteCount > _maxBytes;
        public bool CanSave => _save.enabledSelf;
        public bool CanRemove => _remove.enabledSelf;
        public bool IsHelpOpen => UIUtil.IsShown(_help);
        public bool IsWide { get; private set; }
        public bool StartersShown => UIUtil.IsShown(_starters);
        public CodeEditor Code => _code;

        /// <summary>Largest script in UTF-8 bytes; the glue sets it from the server's limits. Default 16 KB.</summary>
        public int MaxScriptBytes
        {
            get => _maxBytes;
            set
            {
                _maxBytes = value > 0 ? value : ScriptText.DefaultMaxBytes;
                Refresh();
            }
        }

        /// <summary>False when the host switched scripting off: scripts can be read but not saved or removed.</summary>
        public bool ScriptingEnabled
        {
            get => _scriptingEnabled;
            set
            {
                _scriptingEnabled = value;
                if (_hasResult && Status != ScriptEditorStatus.Saving && Status != ScriptEditorStatus.Removing) Status = StatusFromState();
                Refresh();
                StatusChanged?.Invoke(Status);
            }
        }

        internal ScriptEditor(VisualElement root, ConfirmDialog confirm)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _confirm = confirm;
            _body = UIUtil.Require<VisualElement>(root, "scriptBody");
            _dirty = UIUtil.Require<Label>(root, "scriptDirty");
            _statusDot = UIUtil.Require<VisualElement>(root, "scriptStatusDot");
            _statusText = UIUtil.Require<Label>(root, "scriptStatusText");
            _statusText.enableRichText = false;
            _error = UIUtil.Require<Button>(root, "scriptError");
            _errorText = UIUtil.Require<Label>(root, "scriptErrorText");
            _errorText.enableRichText = false;
            _error.clicked += GoToErrorLine;
            _error.tooltip = "Show this line in the editor";
            _note = UIUtil.Require<Label>(root, "scriptNote");
            _note.enableRichText = false;
            _starters = UIUtil.Require<VisualElement>(root, "scriptStarters");
            _size = UIUtil.Require<Label>(root, "scriptSize");
            _save = UIUtil.Require<Button>(root, "scriptSave");
            _remove = UIUtil.Require<Button>(root, "scriptRemove");
            _reload = UIUtil.Require<Button>(root, "scriptReload");
            _helpButton = UIUtil.Require<Button>(root, "scriptHelpButton");
            _wideButton = UIUtil.Require<Button>(root, "scriptWide");
            _help = UIUtil.Require<VisualElement>(root, "scriptHelp");
            var helpText = UIUtil.Require<Label>(root, "scriptHelpText");
            helpText.enableRichText = false;
            helpText.text = ScriptSnippets.ReferenceIntro;
            var font = LoadFont();
            foreach (var entry in ScriptSnippets.ReferenceEntries)
            {
                if (entry.Code == null)
                {
                    bool heading = entry.Text == entry.Text.ToUpperInvariant();
                    _help.Add(UIUtil.PlainLabel(entry.Text, heading ? "tv-script__help-heading" : "tv-script__help-desc"));
                    continue;
                }
                var code = UIUtil.PlainLabel(entry.Code, "tv-script__help-code");
                if (font != null) code.style.unityFontDefinition = FontDefinition.FromFont(font);
                code.selection.isSelectable = true;
                _help.Add(code);
                _help.Add(UIUtil.PlainLabel(entry.Text, "tv-script__help-desc"));
            }

            _save.clicked += Save;
            _save.tooltip = "Save and restart the script (Ctrl+S)";
            _remove.clicked += RequestRemove;
            _remove.tooltip = "Remove the script from this object";
            _reload.clicked += Reload;
            _reload.tooltip = "Load the script from the server again";
            _helpButton.clicked += () => SetHelpOpen(!IsHelpOpen);
            _helpButton.tooltip = "Events and functions";
            _wideButton.clicked += () => SetWide(!IsWide);
            _wideButton.tooltip = "Make the panel wider for the code";

            foreach (var snippet in ScriptSnippets.All)
            {
                var s = snippet;
                var b = UIUtil.Button(s.Title, "tv-script__starter", () => InsertSnippet(s));
                b.tooltip = "Put this example in the editor; Save to run it";
                _starters.Add(b);
            }

            _code = new CodeEditor(UIUtil.Require<VisualElement>(root, "scriptCode"), font);
            _code.Changed += _ => OnTextChanged();
            _code.SaveShortcut += Save;

            SetHelpOpen(false);
            SetObject(null, false);
        }

        static Font LoadFont()
        {
            var font = Resources.Load<Font>(FontPath);
            if (font == null) Debug.LogWarning("[UI] missing monospace font at Resources/" + FontPath);
            return font;
        }

        // ------------------------------------------------------------------ selection

        /// <summary>
        /// Shows the script of an object (null: none selected). Called by the build panel with the selection;
        /// does nothing if the object and permission are unchanged. An editable object raises
        /// <see cref="ScriptRequested"/>; for one the user may not edit nothing is requested.
        /// </summary>
        public void SetObject(ulong? objectId, bool editable)
        {
            if (_initialised && objectId == _objectId && editable == _editable) return;
            _initialised = true;

            // Keep what the user typed for the object being left (or no longer editable).
            if (_objectId.HasValue && Status != ScriptEditorStatus.Removing)
            {
                if (HasUnsavedChanges) _drafts[_objectId.Value] = Source;
                else _drafts.Remove(_objectId.Value);
            }
            _objectId = objectId;
            _editable = editable;
            ResetResult();
            SetNotice(null, false);

            if (!objectId.HasValue)
            {
                _code.SetText("");
                Show(ScriptEditorStatus.NothingSelected);
                return;
            }
            if (!editable)
            {
                _code.SetText("");
                Show(ScriptEditorStatus.NotAllowed);
                return;
            }
            if (_drafts.TryGetValue(objectId.Value, out var draft))
            {
                _drafts.Remove(objectId.Value);
                _code.SetText(draft);
                SetNotice(DraftRestoredText, false);
            }
            else
            {
                _code.SetText("");
            }
            Request();
        }

        /// <summary>True if unsaved text is kept for an object that is not shown now.</summary>
        public bool HasDraft(ulong objectId) => _drafts.ContainsKey(objectId);

        /// <summary>Objects with kept unsaved text, other than the shown one.</summary>
        public int DraftCount => _drafts.Count;

        void ResetResult()
        {
            _hasResult = false;
            _baseline = "";
            _state = ScriptState.None;
            _errorMessage = null;
            _errorLine = 0;
            _beforeRemove = null;
            _code.MarkLine(0);
        }

        void Request()
        {
            Show(ScriptEditorStatus.Loading);
            ScriptRequested?.Invoke(_objectId.Value);
        }

        // ------------------------------------------------------------------ answers from the glue

        /// <summary>
        /// The server's answer for an object's script (to a request, a save or a remove, or pushed when a
        /// running script fails). Returns false, changing nothing, if the object is not the one shown.
        /// The text is replaced only if the user has no unsaved changes.
        /// </summary>
        public bool ShowScript(ulong objectId, string source, ScriptState state, string error = null, int errorLine = 0)
        {
            if (_objectId != objectId || !_editable) return false;
            source = ScriptText.Normalise(source ?? "");
            bool wasDirty = HasUnsavedChanges;
            _hasResult = true;
            _baseline = source;
            _state = state;
            _errorMessage = state == ScriptState.Failed ? (string.IsNullOrEmpty(error) ? "The script stopped with an error." : error) : null;
            _errorLine = state == ScriptState.Failed ? Math.Max(0, errorLine) : 0;
            _beforeRemove = null;
            if (!wasDirty) _code.SetText(source);
            if (!HasUnsavedChanges && _notice == DraftRestoredText) SetNotice(null, false);
            else if (_noticeIsWarning) SetNotice(null, false);
            _code.MarkLine(_errorLine);
            Show(StatusFromState());
            return true;
        }

        /// <summary>
        /// The server refused a request for this object's script. Before anything was loaded it means the
        /// user may not edit it; after, it is a refused save or remove and the message is shown as a warning.
        /// Returns false if the object is not the one shown.
        /// </summary>
        public bool ShowRefusal(ulong objectId, string message)
        {
            if (_objectId != objectId) return false;
            if (!_hasResult)
            {
                SetNotice(string.IsNullOrEmpty(message) || message == NotAllowedText ? null : message, true);
                Show(ScriptEditorStatus.NotAllowed);
                return true;
            }
            if (_beforeRemove != null)
            {
                // The remove did not happen: give the text back.
                _code.SetText(_beforeRemove);
                _beforeRemove = null;
            }
            SetNotice(string.IsNullOrEmpty(message) ? "The server refused the change." : message, true);
            Show(StatusFromState());
            return true;
        }

        ScriptEditorStatus StatusFromState()
        {
            if (!_scriptingEnabled || _state == ScriptState.Disabled) return ScriptEditorStatus.Disabled;
            switch (_state)
            {
                case ScriptState.Running: return ScriptEditorStatus.Running;
                case ScriptState.Failed: return ScriptEditorStatus.Failed;
                default: return ScriptEditorStatus.NoScript;
            }
        }

        // ------------------------------------------------------------------ user actions

        /// <summary>Saves the editor's text, as the Save button and Ctrl+S do.</summary>
        public void Save()
        {
            if (!CanSave) return;
            ulong id = _objectId.Value;
            string source = Source;
            SetNotice(null, false);
            Show(ScriptEditorStatus.Saving);
            SaveRequested?.Invoke(id, source);
        }

        /// <summary>The Remove button: asks first, then raises <see cref="RemoveRequested"/>.</summary>
        public void RequestRemove()
        {
            if (!CanRemove) return;
            ulong id = _objectId.Value;
            if (_confirm == null) { Remove(id); return; }
            _confirm.Ask("Remove the script?",
                "The object stops running its script and the code is deleted from the server.",
                "Remove", () => Remove(id));
        }

        void Remove(ulong id)
        {
            if (_objectId != id || !CanRemove) return;
            _beforeRemove = Source;
            _code.SetText("");
            SetNotice(null, false);
            Show(ScriptEditorStatus.Removing);
            RemoveRequested?.Invoke(id);
        }

        /// <summary>The Reload button: asks first if there are unsaved changes, which it discards.</summary>
        public void Reload()
        {
            if (!_objectId.HasValue || !_editable) return;
            ulong id = _objectId.Value;
            if (HasUnsavedChanges && _confirm != null)
            {
                _confirm.Ask("Discard your changes?",
                    "Reloading replaces the text in the editor with the script saved on the server.",
                    "Discard", () => DoReload(id));
                return;
            }
            DoReload(id);
        }

        void DoReload(ulong id)
        {
            if (_objectId != id) return;
            _code.SetText(_baseline);
            SetNotice(null, false);
            Request();
        }

        /// <summary>Moves the caret to the error's line (clicking the error does this).</summary>
        public void GoToErrorLine()
        {
            if (ErrorLine > 0) _code.GoToLine(ErrorLine);
        }

        /// <summary>Puts a starter script in the empty editor, as clicking its button does.</summary>
        public void InsertSnippet(ScriptSnippet snippet)
        {
            if (!_objectId.HasValue || !_editable || _code.IsReadOnly) return;
            _code.ReplaceAll(snippet.Source);
            _code.Focus();
            _code.Field.schedule.Execute(() => _code.Field.SelectRange(0, 0));
        }

        /// <summary>Puts the caret in the code, if there is code to edit.</summary>
        public void FocusCode()
        {
            if (_objectId.HasValue && _editable && !_code.IsReadOnly) _code.Focus();
        }

        public void SetHelpOpen(bool open)
        {
            UIUtil.SetShown(_help, open);
            UIUtil.SetClass(_helpButton, "tv-toggle-button--on", open);
        }

        public void SetWide(bool wide)
        {
            if (wide == IsWide) return;
            IsWide = wide;
            UIUtil.SetClass(_wideButton, "tv-toggle-button--on", wide);
            _wideButton.text = wide ? "Narrow" : "Wide";
            WideChanged?.Invoke(wide);
        }

        // ------------------------------------------------------------------ view

        void OnTextChanged()
        {
            if (_notice == DraftRestoredText && !HasUnsavedChanges) SetNotice(null, false);
            Refresh();
        }

        void SetNotice(string text, bool warning)
        {
            _notice = text;
            _noticeIsWarning = warning && text != null;
        }

        void Show(ScriptEditorStatus status)
        {
            Status = status;
            Refresh();
            StatusChanged?.Invoke(status);
        }

        void Refresh()
        {
            var status = Status;
            UIUtil.SetShown(_root, status != ScriptEditorStatus.NothingSelected);
            bool loaded = status != ScriptEditorStatus.NotAllowed && status != ScriptEditorStatus.NothingSelected;
            UIUtil.SetShown(_body, loaded);
            _reload.SetEnabled(loaded && status != ScriptEditorStatus.Saving && status != ScriptEditorStatus.Removing);

            string text;
            string dot;
            switch (status)
            {
                case ScriptEditorStatus.Loading: text = "Loading the script..."; dot = "connecting"; break;
                case ScriptEditorStatus.NoScript: text = "No script yet."; dot = "stopped"; break;
                case ScriptEditorStatus.Running: text = "Running."; dot = "running"; break;
                case ScriptEditorStatus.Failed: text = _errorLine > 0 ? "Stopped with an error on line " + _errorLine.ToString(CultureInfo.InvariantCulture) + "." : "Stopped with an error."; dot = "failed"; break;
                case ScriptEditorStatus.Disabled: text = DisabledText; dot = "stopped"; break;
                case ScriptEditorStatus.Saving: text = "Saving..."; dot = "connecting"; break;
                case ScriptEditorStatus.Removing: text = "Removing..."; dot = "connecting"; break;
                case ScriptEditorStatus.NotAllowed: text = NotAllowedText; dot = "stopped"; break;
                default: text = ""; dot = "stopped"; break;
            }
            _statusText.text = text;
            foreach (var d in new[] { "running", "failed", "connecting", "stopped" })
                UIUtil.SetClass(_statusDot, "tv-dot--" + d, d == dot);
            UIUtil.SetClass(_statusText, "tv-script__status-text--warn", status == ScriptEditorStatus.Disabled || status == ScriptEditorStatus.NotAllowed);

            bool failed = status == ScriptEditorStatus.Failed;
            UIUtil.SetShown(_error, failed);
            if (failed)
            {
                _errorText.text = _errorLine > 0 ? "Line " + _errorLine.ToString(CultureInfo.InvariantCulture) + ": " + _errorMessage : _errorMessage;
                _error.SetEnabled(_errorLine > 0);
            }

            UIUtil.SetShown(_note, !string.IsNullOrEmpty(_notice));
            _note.text = _notice ?? "";
            UIUtil.SetClass(_note, "tv-script__note--warn", _noticeIsWarning);

            bool dirty = HasUnsavedChanges;
            UIUtil.SetShown(_dirty, dirty && loaded);

            int bytes = ByteCount;
            bool over = bytes > _maxBytes;
            _size.text = ScriptText.FormatSize(bytes, _maxBytes);
            _size.tooltip = bytes.ToString("N0", CultureInfo.InvariantCulture) + " of " + _maxBytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes (UTF-8)";
            UIUtil.SetClass(_size, "tv-script__size--over", over);

            bool disabled = status == ScriptEditorStatus.Disabled;
            bool busy = status == ScriptEditorStatus.Loading || status == ScriptEditorStatus.Saving || status == ScriptEditorStatus.Removing;
            _code.SetReadOnly(!loaded || disabled || status == ScriptEditorStatus.Saving || status == ScriptEditorStatus.Removing);
            _save.SetEnabled(loaded && !busy && !disabled && !over && _hasResult && Source.Trim().Length > 0);
            _remove.SetEnabled(loaded && !busy && !disabled && _hasResult && _baseline.Length > 0);
            UIUtil.SetShown(_starters, loaded && status == ScriptEditorStatus.NoScript && Source.Length == 0);
        }

        internal Button SaveButton => _save;
        internal Button RemoveButton => _remove;
        internal Button ReloadButton => _reload;
        internal Button ErrorButton => _error;
        internal Button HelpButton => _helpButton;
        internal Button WideButton => _wideButton;
        internal Label SizeLabel => _size;
        internal Label DirtyMarker => _dirty;
        internal VisualElement StartersRow => _starters;
        internal VisualElement Root => _root;
    }
}
