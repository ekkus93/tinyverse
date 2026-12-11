using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// A multi-line code field: monospace, line numbers in a gutter, Tab indents instead of moving focus,
    /// scrolls in both directions and keeps the caret in view, and can mark one line (an error).
    /// Built from code inside an empty container element.
    /// </summary>
    public sealed class CodeEditor
    {
        /// <summary>Line height and glyph width of the monospace font at the editor's size, used until measured.</summary>
        const float FallbackLineHeight = 14f, FallbackCharWidth = 7.2f;

        readonly VisualElement _container;
        readonly ScrollView _scroll;
        readonly VisualElement _body;
        readonly Label _gutter;
        readonly VisualElement _marker;
        readonly TextField _field;
        int _lines = -1;
        int _markedLine;
        bool _swallowTabChar;
        float _lineHeight = FallbackLineHeight, _charWidth = FallbackCharWidth;

        /// <summary>The text changed by the user (typing, paste, Tab, an inserted snippet). Not raised by <see cref="SetText"/>.</summary>
        public event Action<string> Changed;

        /// <summary>Ctrl+S (or Cmd+S) while the editor has focus.</summary>
        public event Action SaveShortcut;

        public string Text => _field.value ?? "";
        public bool IsReadOnly => _field.isReadOnly;
        /// <summary>The 1-based line drawn as marked, or 0.</summary>
        public int MarkedLine => _markedLine;
        public int CaretIndex => Mathf.Clamp(_field.cursorIndex, 0, Text.Length);
        public int SelectIndex => Mathf.Clamp(_field.selectIndex, 0, Text.Length);
        /// <summary>The 1-based line the caret is on.</summary>
        public int CaretLine => ScriptText.LineOfIndex(Text, CaretIndex);
        public bool HasFocus => _field.focusController?.focusedElement == _field;
        public float LineHeight => _lineHeight;

        internal TextField Field => _field;
        internal ScrollView Scroll => _scroll;
        internal Label Gutter => _gutter;
        internal VisualElement Marker => _marker;

        public CodeEditor(VisualElement container, Font font = null)
        {
            _container = container ?? throw new ArgumentNullException(nameof(container));
            _container.AddToClassList("tv-code");
            // With the on-screen keyboard up in a sheet, UIRoot shrinks the editor to the room above the keyboard.
            _container.AddToClassList(UIRoot.KeyboardFitClass);

            _scroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal) { name = "scriptScroll" };
            _scroll.AddToClassList("tv-code__scroll");
            _scroll.horizontalScrollerVisibility = ScrollerVisibility.Auto;
            _scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _scroll.mouseWheelScrollSize = 42f;
            _container.Add(_scroll);

            var content = new VisualElement();
            content.AddToClassList("tv-code__content");
            _scroll.Add(content);

            _gutter = new Label("1") { name = "scriptGutter", pickingMode = PickingMode.Ignore, enableRichText = true };
            _gutter.AddToClassList("tv-code__gutter");
            content.Add(_gutter);

            _body = new VisualElement();
            _body.AddToClassList("tv-code__body");
            content.Add(_body);

            _marker = new VisualElement { name = "scriptMarker", pickingMode = PickingMode.Ignore };
            _marker.AddToClassList("tv-code__marker");
            _body.Add(_marker);

            _field = new TextField { name = "scriptEditor", multiline = true };
            _field.AddToClassList("tv-code__field");
            _field.maxLength = -1;
            _field.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            _field.textSelection.selectAllOnFocus = false;
            _field.textSelection.selectAllOnMouseUp = false;
            _field.textEdition.placeholder = "Type Lua here, or start from an example.";
            _field.textEdition.hidePlaceholderOnFocus = true;
            _body.Add(_field);

            if (font != null)
            {
                var def = FontDefinition.FromFont(font);
                _field.style.unityFontDefinition = def;
                _gutter.style.unityFontDefinition = def;
            }
            // Keep every space and never wrap: columns and line numbers must line up.
            var text = _field.Q<TextElement>();
            if (text != null) text.style.whiteSpace = WhiteSpace.Pre;
            _gutter.style.whiteSpace = WhiteSpace.Pre;

            _field.RegisterValueChangedCallback(e =>
            {
                e.StopPropagation();
                RefreshGutter();
                Changed?.Invoke(Text);
                ScheduleCaretVisible();
            });
            _field.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            _field.RegisterCallback<NavigationMoveEvent>(OnNavigationMove, TrickleDown.TrickleDown);
            _field.RegisterCallback<PointerUpEvent>(_ => ScheduleCaretVisible());
            _field.RegisterCallback<GeometryChangedEvent>(_ => Relayout());
            _field.RegisterCallback<FocusInEvent>(_ => _container.AddToClassList("tv-code--focused"));
            _field.RegisterCallback<FocusOutEvent>(_ => _container.RemoveFromClassList("tv-code--focused"));
            // When the view changes size (shrunk above a keyboard, or back), the line being typed stays in view.
            _scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (_container.ClassListContains("tv-code--focused")) ScheduleCaretVisible();
            });
            // A click below the last line still puts the caret in the text.
            _scroll.contentViewport.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.target == _scroll.contentViewport || e.target == _scroll.contentContainer || e.target == content)
                {
                    _field.Focus();
                    _field.SelectRange(Text.Length, Text.Length);
                }
            });
            RefreshGutter();
        }

        /// <summary>Replaces the text without raising <see cref="Changed"/>. The caret moves to the start.</summary>
        public void SetText(string text)
        {
            text = ScriptText.Normalise(text);
            _field.SetValueWithoutNotify(text);
            _field.SelectRange(0, 0);
            RefreshGutter();
            _scroll.scrollOffset = Vector2.zero;
        }

        public void SetReadOnly(bool readOnly)
        {
            _field.isReadOnly = readOnly;
            UIUtil.SetClass(_container, "tv-code--readonly", readOnly);
        }

        /// <summary>Marks a 1-based line (an error), or clears the mark with 0.</summary>
        public void MarkLine(int line)
        {
            _markedLine = Math.Max(0, line);
            _lines = -1; // redraw the gutter's highlighted number
            RefreshGutter();
            Relayout();
        }

        /// <summary>Focuses the editor with the caret at the start of a 1-based line and scrolls it into view.</summary>
        public void GoToLine(int line)
        {
            int index = ScriptText.IndexOfLine(Text, line);
            _field.Focus();
            _field.SelectRange(index, index);
            EnsureCaretVisible();
            // Focusing may move the caret (click focus); put it back once the focus has settled.
            _field.schedule.Execute(() =>
            {
                _field.SelectRange(index, index);
                EnsureCaretVisible();
            });
        }

        /// <summary>Replaces the selection with <paramref name="insert"/> as typing would (raises <see cref="Changed"/>).</summary>
        public void InsertAtCaret(string insert)
        {
            if (_field.isReadOnly) return;
            string next = ScriptText.Replace(Text, CaretIndex, SelectIndex, insert, out int caret);
            _field.value = next;
            _field.SelectRange(caret, caret);
            EnsureCaretVisible();
        }

        /// <summary>Replaces the whole text as the user would (raises <see cref="Changed"/>), caret at the end.</summary>
        public void ReplaceAll(string text)
        {
            if (_field.isReadOnly) return;
            text = ScriptText.Normalise(text);
            _field.value = text;
            _field.SelectRange(text.Length, text.Length);
        }

        public void Focus() => _field.Focus();

        void OnKeyDown(KeyDownEvent e)
        {
            bool tabKey = e.keyCode == KeyCode.Tab;
            if (tabKey || e.character == '\t')
            {
                // Tab indents (Shift+Tab outdents) instead of moving focus. A press can arrive as a key
                // event and a separate character event; act once.
                bool act = tabKey || !_swallowTabChar;
                _swallowTabChar = tabKey && e.character != '\t';
                if (act && !_field.isReadOnly)
                {
                    if (e.shiftKey) Outdent();
                    else InsertAtCaret(ScriptText.Indent);
                }
                Swallow(e);
                return;
            }
            _swallowTabChar = false;
            if ((e.ctrlKey || e.commandKey) && (e.keyCode == KeyCode.S))
            {
                Swallow(e);
                SaveShortcut?.Invoke();
                return;
            }
            ScheduleCaretVisible();
        }

        void OnNavigationMove(NavigationMoveEvent e)
        {
            if (e.direction != NavigationMoveEvent.Direction.Next && e.direction != NavigationMoveEvent.Direction.Previous) return;
            Swallow(e);
        }

        void Swallow(EventBase e)
        {
            e.StopImmediatePropagation();
            _field.focusController?.IgnoreEvent(e);
        }

        void Outdent()
        {
            string t = Text;
            int line = CaretLine;
            int start = ScriptText.IndexOfLine(t, line);
            int n = 0;
            while (n < ScriptText.Indent.Length && start + n < t.Length && t[start + n] == ' ') n++;
            if (n == 0) return;
            int caret = Math.Max(start, CaretIndex - n);
            _field.value = t.Remove(start, n);
            _field.SelectRange(caret, caret);
        }

        void RefreshGutter()
        {
            int lines = ScriptText.LineCount(Text);
            if (lines == _lines) return;
            _lines = lines;
            string numbers = ScriptText.LineNumbers(lines);
            if (_markedLine > 0 && _markedLine <= lines)
            {
                // Rich text only ever sees digits, newlines and this tag.
                var parts = numbers.Split('\n');
                parts[_markedLine - 1] = "<color=#F46E6E><b>" + parts[_markedLine - 1] + "</b></color>";
                numbers = string.Join("\n", parts);
            }
            _gutter.text = numbers;
        }

        void Measure()
        {
            if (_gutter.panel == null) return;
            var one = _gutter.MeasureTextSize("0", 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            var two = _gutter.MeasureTextSize("0\n0", 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            var ten = _gutter.MeasureTextSize("0000000000", 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            float lh = two.y - one.y;
            if (lh > 1f && !float.IsNaN(lh)) _lineHeight = lh;
            if (ten.x > 1f && !float.IsNaN(ten.x)) _charWidth = ten.x / 10f;
        }

        /// <summary>Where the text starts inside the body, so the gutter and the marker line up with it.</summary>
        float TextTop()
        {
            var text = _field.Q<TextElement>();
            if (text == null || float.IsNaN(text.worldBound.y) || float.IsNaN(_body.worldBound.y)) return 0f;
            return text.worldBound.y + text.resolvedStyle.paddingTop - _body.worldBound.y;
        }

        float TextLeft()
        {
            var text = _field.Q<TextElement>();
            if (text == null || float.IsNaN(text.worldBound.x) || float.IsNaN(_body.worldBound.x)) return 0f;
            return text.worldBound.x + text.resolvedStyle.paddingLeft - _body.worldBound.x;
        }

        /// <summary>
        /// How far below the first line a 1-based line starts, from where the text engine puts the caret
        /// (exact, even if the measured line height is off by a fraction).
        /// </summary>
        float LineOffset(int line)
        {
            if (line <= 1) return 0f;
            string t = Text;
            if (ScriptText.LineCount(t) >= line)
            {
                try
                {
                    var sel = _field.textSelection;
                    var first = sel.GetCursorPositionFromStringIndex(0);
                    var at = sel.GetCursorPositionFromStringIndex(ScriptText.IndexOfLine(t, line));
                    float dy = at.y - first.y;
                    if (!float.IsNaN(dy) && dy > 0f) return dy;
                }
                catch (Exception)
                {
                    // Not laid out yet: fall back to the measured line height.
                }
            }
            return (line - 1) * _lineHeight;
        }

        void Relayout()
        {
            Measure();
            float top = TextTop();
            _gutter.style.paddingTop = Mathf.Max(0f, top);
            bool show = _markedLine > 0 && _markedLine <= ScriptText.LineCount(Text);
            UIUtil.SetShown(_marker, show);
            if (show)
            {
                _marker.style.top = top + LineOffset(_markedLine);
                _marker.style.height = _lineHeight;
            }
        }

        void ScheduleCaretVisible() => _field.schedule.Execute(EnsureCaretVisible);

        /// <summary>Scrolls so the caret's line and column are inside the visible area.</summary>
        public void EnsureCaretVisible()
        {
            var viewport = _scroll.contentViewport.layout;
            if (float.IsNaN(viewport.height) || viewport.height <= 0f) return;
            Measure();
            string t = Text;
            int index = CaretIndex;
            float y = TextTop() + LineOffset(ScriptText.LineOfIndex(t, index));
            float x = _body.layout.x + TextLeft() + ScriptText.ColumnOfIndex(t, index) * _charWidth;
            var offset = _scroll.scrollOffset;
            const float margin = 4f;
            if (y - margin < offset.y) offset.y = Mathf.Max(0f, y - margin);
            else if (y + _lineHeight + margin > offset.y + viewport.height) offset.y = y + _lineHeight + margin - viewport.height;
            if (x - _body.layout.x < offset.x + margin) offset.x = Mathf.Max(0f, x - _body.layout.x - margin);
            else if (x + _charWidth * 2f > offset.x + viewport.width) offset.x = x + _charWidth * 2f - viewport.width;
            _scroll.scrollOffset = offset;
        }
    }
}
