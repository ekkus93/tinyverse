using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// The inventory: the user's items by name, each with Place, Rename and Delete, and the count against the limit.
    /// Built from code on top of the HUD (<see cref="Create"/>); it also adds the top-bar button and the build
    /// panel's "Take into inventory" action, so the UI core stays as it is.
    /// </summary>
    public sealed class InventoryPanel : UIPanel
    {
        readonly InventoryModel _model = new InventoryModel();
        readonly ConfirmDialog _confirm;
        readonly Label _count;
        readonly Label _note;
        readonly Label _empty;
        readonly ScrollView _list;
        VisualElement _topBarButton;
        VisualElement _takeBox;
        Button _take;
        Label _takeNote;
        Role _role = Role.Builder;
        int _maxItems; // 0 until Welcome announces Limits.max_inventory_items
        int _maxNameChars = 64;
        ulong _renaming;

        /// <summary>The panel was opened: ask the server for the list.</summary>
        public event Action RefreshRequested;
        public event Action<ulong> PlaceRequested;
        public event Action<ulong, string> RenameRequested;
        /// <summary>Delete was confirmed.</summary>
        public event Action<ulong> DeleteRequested;
        /// <summary>The "Take into inventory" button was pressed.</summary>
        public event Action TakeRequested;

        public InventoryModel Model => _model;
        public int Count => _model.Count;
        public int MaxItems => _maxItems;
        public Role LocalRole => _role;
        public string CountText => _count.text;
        public string NoteText => _note.text;
        public bool TakeEnabled => _take != null && _take.enabledSelf;
        public string TakeNote => _takeNote?.text ?? "";
        public bool IsRenaming => _renaming != 0;
        /// <summary>Whether the inventory has no room for another item.</summary>
        public bool IsFull => InventoryRules.IsFull(_model.Count, _maxItems);

        InventoryPanel(VisualElement root, ConfirmDialog confirm) : base(root)
        {
            _confirm = confirm;
            root.name = "inventoryPanel";
            root.AddToClassList("tv-panel");
            var s = root.style;
            s.position = Position.Absolute;
            s.top = 60;
            s.left = 332;
            s.width = 340;
            s.maxHeight = new Length(60, LengthUnit.Percent);
            s.paddingLeft = s.paddingRight = s.paddingTop = s.paddingBottom = 10;

            var header = new VisualElement();
            header.AddToClassList("tv-row");
            header.Add(UIUtil.Label("Inventory", "tv-people__title"));
            _count = UIUtil.Label("", "tv-hint-text");
            _count.name = "inventoryCount";
            header.Add(_count);
            var close = new Button(Hide) { name = "inventoryClose" };
            close.AddToClassList("tv-icon-button");
            close.Add(new Icon(IconKind.Close));
            header.Add(close);
            root.Add(header);

            _note = UIUtil.PlainLabel("", "tv-hint-text");
            _note.name = "inventoryNote";
            _note.style.whiteSpace = WhiteSpace.Normal;
            root.Add(_note);

            _list = new ScrollView(ScrollViewMode.Vertical) { name = "inventoryList" };
            _list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _list.style.flexShrink = 1;
            root.Add(_list);
            _empty = UIUtil.Label("Nothing here yet. In build mode, select an object and press Take into inventory.", "tv-hint-text");
            _empty.name = "inventoryEmpty";
            _empty.style.whiteSpace = WhiteSpace.Normal;
            root.Add(_empty);

            Rebuild();
            Hide();
        }

        /// <summary>
        /// Builds the panel inside the HUD, a button for it in the top bar and the Take action in the build
        /// panel. <see cref="Detach"/> takes them out again (the UI outlives a session).
        /// </summary>
        public static InventoryPanel Create(UIRoot ui)
        {
            var panel = new InventoryPanel(new VisualElement(), ui.Confirm);
            ui.Hud.Root.Add(panel.Root);

            var buttons = ui.StatusBar.Root.Q(className: "tv-status__buttons");
            if (buttons != null)
            {
                var b = new Button(panel.Toggle) { name = "statusInventoryButton", tooltip = "Inventory (I)" };
                b.AddToClassList("tv-hud-button");
                b.Add(UIUtil.Label("Items", "tv-hud-button__label"));
                var menu = ui.StatusBar.Root.Q("statusMenuButton");
                if (menu != null && menu.parent == buttons) buttons.Insert(buttons.IndexOf(menu), b);
                else buttons.Add(b);
                panel._topBarButton = b;
                panel.VisibilityChanged += v => UIUtil.SetClass(b, "tv-toggle-button--on", v);
            }

            var del = ui.Build.Root.Q<Button>("inspectorDelete");
            var actions = del?.parent;
            if (actions?.parent != null)
            {
                var box = new VisualElement { name = "inventoryTake" };
                var take = new Button(() => panel.TakeRequested?.Invoke()) { name = "inventoryTakeButton", text = "Take into inventory" };
                take.style.minHeight = 28;
                var note = UIUtil.Label("", "tv-hint-text");
                note.name = "inventoryTakeNote";
                note.style.whiteSpace = WhiteSpace.Normal;
                box.Add(take);
                box.Add(note);
                actions.parent.Insert(actions.parent.IndexOf(actions) + 1, box);
                panel._takeBox = box;
                panel._take = take;
                panel._takeNote = note;
                panel.SetTake(TakeAvailability.NothingSelected);
            }
            return panel;
        }

        /// <summary>Takes the panel, the top-bar button and the Take action out of the UI.</summary>
        public void Detach()
        {
            Root.RemoveFromHierarchy();
            _topBarButton?.RemoveFromHierarchy();
            _takeBox?.RemoveFromHierarchy();
        }

        internal Button TopBarButton => _topBarButton as Button;
        internal Button TakeButton => _take;

        protected override void OnShown() => RefreshRequested?.Invoke();

        protected override void OnHidden() => _renaming = 0;

        // ---------------------------------------------------------------- state from the glue

        public void SetItems(IEnumerable<InventoryItemInfo> items)
        {
            _model.SetItems(items);
            Rebuild();
        }

        public void AddOrUpdate(InventoryItemInfo item)
        {
            _model.AddOrUpdate(item);
            if (_renaming == item.Id) _renaming = 0;
            Rebuild();
        }

        public void Remove(ulong id)
        {
            if (!_model.Remove(id)) return;
            if (_renaming == id) _renaming = 0;
            Rebuild();
        }

        public void Clear()
        {
            _model.Clear();
            _renaming = 0;
            Rebuild();
        }

        public void SetLimits(int maxItems, int maxNameChars)
        {
            _maxItems = maxItems > 0 ? maxItems : 0;
            if (maxNameChars > 0) _maxNameChars = maxNameChars;
            Rebuild();
        }

        public void SetRole(Role role)
        {
            _role = role;
            Rebuild();
        }

        /// <summary>Enables or disables the Take action and says why when it is off.</summary>
        public void SetTake(TakeAvailability a)
        {
            if (_take == null) return;
            bool ok = a == TakeAvailability.Available;
            _take.SetEnabled(ok);
            string text = InventoryRules.TakeText(a);
            _take.tooltip = text;
            _takeNote.text = ok || a == TakeAvailability.NothingSelected ? "" : text;
        }

        // ---------------------------------------------------------------- rows

        public bool HasRow(ulong id) => FindRow(id) != null;

        VisualElement FindRow(ulong id)
        {
            foreach (var child in _list.contentContainer.Children())
                if (child.userData is ulong v && v == id) return child;
            return null;
        }

        /// <summary>Starts renaming an item, as the Rename button does.</summary>
        public void BeginRename(ulong id)
        {
            if (!_model.TryGet(id, out _)) return;
            _renaming = id;
            Rebuild();
            var field = FindRow(id)?.Q<TextField>();
            field?.schedule.Execute(() => field.Focus());
        }

        /// <summary>Asks for a copy of an item in the world, as the Place button does. Visitors can not place.</summary>
        public void Place(ulong id)
        {
            if (InventoryRules.CanPlace(_role) && _model.TryGet(id, out _)) PlaceRequested?.Invoke(id);
        }

        /// <summary>Asks to delete an item, as the Delete button does.</summary>
        public void AskDelete(ulong id)
        {
            if (!_model.TryGet(id, out var item)) return;
            _confirm.Ask("Delete item", $"Delete \"{item.Name}\" from your inventory? Objects you already placed stay in the world.", "Delete",
                () => DeleteRequested?.Invoke(id));
        }

        void Rebuild()
        {
            _count.text = InventoryRules.CountText(_model.Count, _maxItems);
            UIUtil.SetClass(_count, "tv-error-text", IsFull);
            bool canPlace = InventoryRules.CanPlace(_role);
            _note.text = canPlace ? "" : "Visitors can't place items. Ask an owner to make you a builder.";
            UIUtil.SetShown(_note, !canPlace);
            _list.Clear();
            var items = _model.Sorted();
            UIUtil.SetShown(_empty, items.Count == 0);
            foreach (var item in items) _list.Add(MakeRow(item, canPlace));
        }

        VisualElement MakeRow(InventoryItemInfo item, bool canPlace)
        {
            ulong id = item.Id;
            var row = new VisualElement { userData = id };
            row.AddToClassList("tv-person");

            var text = new VisualElement();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.style.minWidth = 80;
            if (_renaming == id)
            {
                var field = new TextField { value = item.Name, maxLength = _maxNameChars, name = "inventoryRename" };
                field.RegisterCallback<KeyDownEvent>(e =>
                {
                    if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                    {
                        e.StopPropagation();
                        CommitRename(id, field.value);
                    }
                    else if (e.keyCode == KeyCode.Escape)
                    {
                        e.StopPropagation();
                        CancelRename();
                    }
                });
                text.Add(field);
            }
            else
            {
                text.Add(UIUtil.PlainLabel(item.Name, "tv-person__name"));
            }
            text.Add(UIUtil.Label(InventoryRules.ObjectsText(item.ObjectCount), "tv-hint-text"));
            row.Add(text);

            if (_renaming == id)
            {
                var save = UIUtil.Button("Save", null, () => CommitRename(id, row.Q<TextField>()?.value));
                save.name = "inventorySave";
                row.Add(save);
                row.Add(UIUtil.Button("Cancel", null, CancelRename));
            }
            else
            {
                if (canPlace)
                {
                    var place = UIUtil.Button("Place", null, () => Place(id));
                    place.name = "inventoryPlace";
                    place.tooltip = "Put a copy in the world.";
                    row.Add(place);
                }
                var rename = UIUtil.Button("Rename", null, () => BeginRename(id));
                rename.name = "inventoryRenameButton";
                row.Add(rename);
                var del = new Button(() => AskDelete(id)) { name = "inventoryDelete", tooltip = "Delete from the inventory" };
                del.AddToClassList("tv-icon-button");
                del.Add(new Icon(IconKind.Trash));
                row.Add(del);
            }
            return row;
        }

        void CommitRename(ulong id, string typed)
        {
            _renaming = 0;
            string name = _model.TryGet(id, out var item) ? InventoryRules.RenameTo(item.Name, typed, _maxNameChars) : null;
            Rebuild();
            if (name != null) RenameRequested?.Invoke(id, name);
        }

        void CancelRename()
        {
            _renaming = 0;
            Rebuild();
        }

        internal Button RowButton(ulong id, string name) => FindRow(id)?.Q<Button>(name);
        internal TextField RowRenameField(ulong id) => FindRow(id)?.Q<TextField>();
    }
}
