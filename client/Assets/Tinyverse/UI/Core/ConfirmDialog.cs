using System;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// A modal question with Cancel and a confirm button, and optionally a third, middle choice.
    /// Escape, a click outside and Cancel all answer "cancel".
    /// </summary>
    public sealed class ConfirmDialog : UIPanel
    {
        readonly Label _title;
        readonly Label _message;
        readonly Button _confirm;
        readonly Button _cancel;
        readonly Button _alternate;
        Action _onConfirm;
        Action _onCancel;
        Action _onAlternate;

        public string Title => _title.text;
        public string Message => _message.text;
        public string ConfirmText => _confirm.text;
        public string CancelText => _cancel.text;
        public string AlternateText => _alternate.text;

        /// <summary>Whether the middle button is shown.</summary>
        public bool HasAlternate => UIUtil.IsShown(_alternate);

        internal Button ConfirmButton => _confirm;
        internal Button CancelButton => _cancel;
        internal Button AlternateButton => _alternate;

        internal ConfirmDialog(VisualElement root) : base(root)
        {
            _title = Q<Label>("confirmTitle");
            _message = Q<Label>("confirmMessage");
            _message.enableRichText = false;
            _confirm = Q<Button>("confirmOk");
            _cancel = Q<Button>("confirmCancel");
            _alternate = Q<Button>("confirmAlternate");
            _confirm.clicked += Confirm;
            _cancel.clicked += Cancel;
            _alternate.clicked += Alternate;
            Hide();
        }

        /// <summary>
        /// Asks a question; exactly one of the callbacks runs when the user answers. <paramref name="cancelText"/>
        /// relabels Cancel (default "Cancel"). With <paramref name="alternateText"/> a third button sits between
        /// Cancel and the confirm button and runs <paramref name="onAlternate"/>.
        /// </summary>
        public void Ask(string title, string message, string confirmText, Action onConfirm, Action onCancel = null,
            string cancelText = null, string alternateText = null, Action onAlternate = null)
        {
            _title.text = title;
            _message.text = message;
            _confirm.text = string.IsNullOrEmpty(confirmText) ? "OK" : confirmText;
            _onConfirm = onConfirm;
            _onCancel = onCancel;
            _cancel.text = string.IsNullOrEmpty(cancelText) ? "Cancel" : cancelText;
            bool alt = !string.IsNullOrEmpty(alternateText);
            _alternate.text = alt ? alternateText : "";
            _onAlternate = alt ? onAlternate : null;
            UIUtil.SetShown(_alternate, alt);
            Show();
            _cancel.schedule.Execute(() => { if (IsVisible) _cancel.Focus(); });
        }

        public void Confirm()
        {
            if (!IsVisible) return;
            var cb = _onConfirm;
            Close();
            cb?.Invoke();
        }

        public void Alternate()
        {
            if (!IsVisible || !HasAlternate) return;
            var cb = _onAlternate;
            Close();
            cb?.Invoke();
        }

        public void Cancel()
        {
            if (!IsVisible) return;
            var cb = _onCancel;
            Close();
            cb?.Invoke();
        }

        void Close()
        {
            _onConfirm = null;
            _onCancel = null;
            _onAlternate = null;
            Hide();
        }
    }
}
