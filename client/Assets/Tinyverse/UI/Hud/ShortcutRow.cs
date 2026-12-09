using System;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>The keyboard shortcuts a phone user needs, as buttons (SPEC_ANDROID 4.3).</summary>
    public enum Shortcut
    {
        Chat,
        People,
        Build,
        Inventory,
        Menu,
    }

    /// <summary>
    /// A row of buttons for chat (Enter), people (P), build (B), inventory (I) and the menu (Esc). It is
    /// shown in touchscreen mode in place of the status bar's own buttons, and raises <see cref="Pressed"/>
    /// where the keys would act. <see cref="UIRoot"/> routes each press to the same call a key makes.
    /// </summary>
    public sealed class ShortcutRow : UIPanel
    {
        public const string Name = "shortcutRow";
        static readonly Shortcut[] All = { Shortcut.Chat, Shortcut.People, Shortcut.Build, Shortcut.Inventory, Shortcut.Menu };
        readonly Button[] _buttons = new Button[All.Length];

        public event Action<Shortcut> Pressed;

        internal ShortcutRow(VisualElement root) : base(root)
        {
            root.AddToClassList("tv-shortcuts");
            for (int i = 0; i < All.Length; i++)
            {
                var kind = All[i];
                var b = new Button(() => Pressed?.Invoke(kind)) { name = "shortcut" + kind, tooltip = kind.ToString() };
                b.AddToClassList("tv-hud-button");
                b.AddToClassList("tv-hud-button--icon");
                b.AddToClassList("tv-shortcut");
                if (kind == Shortcut.Inventory)
                {
                    b.Add(UIUtil.Label("Items", "tv-hud-button__label"));
                    b.AddToClassList("tv-shortcut--text");
                }
                else b.Add(new Icon(IconFor(kind)));
                _buttons[i] = b;
                root.Add(b);
            }
        }

        static IconKind IconFor(Shortcut s) => s switch
        {
            Shortcut.Chat => IconKind.Chat,
            Shortcut.People => IconKind.People,
            Shortcut.Build => IconKind.Build,
            _ => IconKind.Menu,
        };

        public Button ButtonFor(Shortcut s) => _buttons[Array.IndexOf(All, s)];

        /// <summary>Highlights the button of a panel that is open.</summary>
        public void SetActive(Shortcut s, bool on) => UIUtil.SetClass(ButtonFor(s), "tv-toggle-button--on", on);
    }
}
