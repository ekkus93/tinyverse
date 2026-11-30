using System;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>A small line of controls help for first-time users; the glue remembers dismissal.</summary>
    public sealed class HintLine : UIPanel
    {
        public const string DefaultText = "WASD move  ·  Shift or Caps Lock run  ·  Right-drag look  ·  Home reset view  ·  Click objects and seats  ·  F fly  ·  Enter chat  ·  B build  ·  P people  ·  Esc menu";

        /// <summary>The hint while the own avatar sits.</summary>
        public const string SeatedText = "Seated  ·  WASD, Space or F stands up  ·  Right-drag look  ·  Home reset view  ·  Enter chat  ·  Esc menu";

        readonly Label _text;

        /// <summary>The user closed the hint; store it and call <c>Hide()</c> on later sessions.</summary>
        public event Action Dismissed;

        public string Text => _text.text;

        internal HintLine(VisualElement root) : base(root)
        {
            _text = Q<Label>("hintText");
            _text.text = DefaultText;
            var close = Q<Button>("hintClose");
            close.Add(new Icon(IconKind.Close));
            close.clicked += Dismiss;
        }

        public void SetText(string text) => _text.text = string.IsNullOrEmpty(text) ? DefaultText : text;

        public void Dismiss()
        {
            if (!IsVisible) return;
            Hide();
            Dismissed?.Invoke();
        }
    }
}
