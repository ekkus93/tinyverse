using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// The side panels (people, build, inventory, appearance) that become full-height sheets on a small
    /// screen. Each registered panel gets the <see cref="SheetClass"/>; the root's <c>tv-sheets</c> class
    /// (set by <see cref="UIRoot"/>) turns the sheet layout on in USS. In sheet mode only one sheet is
    /// open at a time: opening one closes the others.
    /// </summary>
    public sealed class SheetManager
    {
        public const string SheetClass = "tv-sheet";

        sealed class Entry
        {
            public UIPanel Panel;
            public VisualElement Element;
            public Action<bool> Handler;
        }

        readonly List<Entry> _entries = new List<Entry>();
        readonly Action<UIPanel> _close;

        /// <summary>True when the screen is small enough that panels are sheets.</summary>
        public bool SheetMode { get; private set; }

        /// <summary>Raised after a sheet opens or closes (the view cube hides under a sheet).</summary>
        public event Action Changed;

        /// <param name="close">How to close a sheet that another one replaces; Hide() is not always enough (build mode).</param>
        public SheetManager(Action<UIPanel> close) { _close = close; }

        /// <summary>Registers <paramref name="panel"/>; <paramref name="element"/> is what gets laid out (its root by default).</summary>
        public void Register(UIPanel panel, VisualElement element = null)
        {
            if (panel == null) throw new ArgumentNullException(nameof(panel));
            foreach (var e in _entries) if (e.Panel == panel) return;
            var entry = new Entry { Panel = panel, Element = element ?? panel.Root };
            entry.Element.AddToClassList(SheetClass);
            _entries.Add(entry);
            entry.Handler = visible => OnVisibility(entry, visible);
            panel.VisibilityChanged += entry.Handler;
        }

        /// <summary>Forgets <paramref name="panel"/> (the UI outlives a session's panels).</summary>
        public void Unregister(UIPanel panel)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Panel != panel) continue;
                panel.VisibilityChanged -= _entries[i].Handler;
                _entries[i].Element.RemoveFromClassList(SheetClass);
                _entries.RemoveAt(i);
                Changed?.Invoke();
                return;
            }
        }

        public void SetSheetMode(bool on)
        {
            if (SheetMode == on) return;
            SheetMode = on;
            if (on) EnforceOne(null);
            Changed?.Invoke();
        }

        /// <summary>True while any registered panel is open.</summary>
        public bool AnyOpen
        {
            get
            {
                foreach (var e in _entries) if (e.Panel.IsVisible) return true;
                return false;
            }
        }

        /// <summary>The element of the open sheet, or null (in sheet mode at most one is open).</summary>
        public VisualElement OpenElement
        {
            get
            {
                foreach (var e in _entries) if (e.Panel.IsVisible) return e.Element;
                return null;
            }
        }

        /// <summary>The registered panel containing <paramref name="element"/>, or null.</summary>
        public UIPanel Containing(VisualElement element)
        {
            foreach (var e in _entries)
                if (e.Element == element || e.Element.Contains(element)) return e.Panel;
            return null;
        }

        /// <summary>The element laid out for <paramref name="panel"/>.</summary>
        public VisualElement ElementOf(UIPanel panel)
        {
            foreach (var e in _entries) if (e.Panel == panel) return e.Element;
            return null;
        }

        void OnVisibility(Entry opened, bool visible)
        {
            if (visible && SheetMode) EnforceOne(opened);
            Changed?.Invoke();
        }

        void EnforceOne(Entry keep)
        {
            // When nothing is named, the first open sheet stays.
            if (keep == null)
            {
                foreach (var e in _entries)
                {
                    if (!e.Panel.IsVisible) continue;
                    if (keep == null) keep = e;
                }
            }
            if (keep == null) return;
            foreach (var e in _entries.ToArray())
                if (e != keep && e.Panel.IsVisible) _close(e.Panel);
        }
    }
}
