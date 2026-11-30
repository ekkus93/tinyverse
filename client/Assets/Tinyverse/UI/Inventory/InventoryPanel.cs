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
        ulong _giving;
        ulong _rights;
        bool _rightsCopy, _rightsTransfer, _rightsModify;
        readonly VisualElement _dialog;

        /// <summary>The panel was opened: ask the server for the list.</summary>
        public event Action RefreshRequested;
        public event Action<ulong> PlaceRequested;
        public event Action<ulong, string> RenameRequested;
        /// <summary>Delete was confirmed.</summary>
        public event Action<ulong> DeleteRequested;
        /// <summary>Give an item (id) to an avatar (id).</summary>
        public event Action<ulong, ulong> GiveRequested;
        /// <summary>Set the flags of an item: id, copy, transfer, modify.</summary>
        public event Action<ulong, bool, bool, bool> FlagsRequested;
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
        public bool IsPickingRecipient => _giving != 0;
        public bool IsEditingRights => _rights != 0;
        /// <summary>The people present, for the give picker; the glue sets it.</summary>
        public Func<IEnumerable<PersonInfo>> PeopleProvider { get; set; }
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

            _dialog = new VisualElement { name = "inventoryDialog" };
            _dialog.AddToClassList("tv-panel");
            root.Add(_dialog);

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

        protected override void OnHidden() => _renaming = _giving = _rights = 0;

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
            if (_rights == item.Id) _rights = 0;
            Rebuild();
        }

        public void Remove(ulong id)
        {
            if (!_model.Remove(id)) return;
            if (_renaming == id) _renaming = 0;
            if (_giving == id) _giving = 0;
            if (_rights == id) _rights = 0;
            Rebuild();
        }

        public void Clear()
        {
            _model.Clear();
            _renaming = _giving = _rights = 0;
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
            if (!_model.TryGet(id, out var it) || !InventoryRules.CanRename(it.IsCreator, it.Modify)) return;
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

        /// <summary>Opens the list of people to give an item to, as the Give button does.</summary>
        public void BeginGive(ulong id)
        {
            if (!_model.TryGet(id, out var it) || !InventoryRules.CanGive(it.IsCreator, it.Transfer)) return;
            _giving = id;
            _rights = 0;
            Rebuild();
        }

        /// <summary>Gives the item to an avatar, as picking a name does.</summary>
        public void Give(ulong id, ulong avatarId)
        {
            _giving = 0;
            bool ok = _model.TryGet(id, out var it) && InventoryRules.CanGive(it.IsCreator, it.Transfer);
            Rebuild();
            if (ok) GiveRequested?.Invoke(id, avatarId);
        }

        /// <summary>Opens the three rights toggles, as the Set rights button does. Only the creator may.</summary>
        public void BeginSetRights(ulong id)
        {
            if (!_model.TryGet(id, out var it) || !InventoryRules.CanSetRights(it.IsCreator)) return;
            _rights = id;
            _giving = 0;
            _rightsCopy = it.Copy;
            _rightsTransfer = it.Transfer;
            _rightsModify = it.Modify;
            Rebuild();
        }

        /// <summary>Sets the rights toggles in the open editor.</summary>
        public void SetRightsToggles(bool copy, bool transfer, bool modify)
        {
            _rightsCopy = copy;
            _rightsTransfer = transfer;
            _rightsModify = modify;
        }

        /// <summary>Sends the toggles of the open editor.</summary>
        public void SaveRights()
        {
            ulong id = _rights;
            _rights = 0;
            bool ok = _model.TryGet(id, out var it) && InventoryRules.CanSetRights(it.IsCreator);
            Rebuild();
            if (ok) FlagsRequested?.Invoke(id, _rightsCopy, _rightsTransfer, _rightsModify);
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
            BuildDialog();
        }

        void BuildDialog()
        {
            _dialog.Clear();
            bool giving = _giving != 0 && _model.TryGet(_giving, out _);
            bool rights = _rights != 0 && _model.TryGet(_rights, out _);
            UIUtil.SetShown(_dialog, giving || rights);
            if (giving)
            {
                _model.TryGet(_giving, out var item);
                ulong id = _giving;
                _dialog.Add(UIUtil.PlainLabel($"Give \"{item.Name}\" to:", "tv-person__name"));
                _dialog.Add(UIUtil.Label(item.Copy || item.IsCreator ? "You keep yours; they get a copy." : "The item moves to them; you lose it.", "tv-hint-text"));
                var targets = InventoryRules.GiveTargets(PeopleProvider?.Invoke());
                if (targets.Count == 0)
                {
                    var none = UIUtil.Label("Nobody else is here.", "tv-hint-text");
                    none.name = "inventoryNobody";
                    _dialog.Add(none);
                }
                foreach (var p in targets)
                {
                    ulong avatar = p.AvatarId;
                    var b = UIUtil.Button(p.Name, null, () => Give(id, avatar));
                    b.name = "inventoryGiveTo";
                    b.userData = avatar;
                    b.enableRichText = false;
                    _dialog.Add(b);
                }
                var cancel = UIUtil.Button("Cancel", null, () => { _giving = 0; Rebuild(); });
                cancel.name = "inventoryGiveCancel";
                _dialog.Add(cancel);
            }
            else if (rights)
            {
                _model.TryGet(_rights, out var item);
                _dialog.Add(UIUtil.PlainLabel($"Rights of \"{item.Name}\" for later owners:", "tv-person__name"));
                _dialog.Add(MakeToggle("inventoryToggleCopy", "Can copy", _rightsCopy, v => _rightsCopy = v));
                _dialog.Add(MakeToggle("inventoryToggleTransfer", "Can give away", _rightsTransfer, v => _rightsTransfer = v));
                _dialog.Add(MakeToggle("inventoryToggleModify", "Can change", _rightsModify, v => _rightsModify = v));
                var save = UIUtil.Button("Save", null, SaveRights);
                save.name = "inventoryRightsSave";
                _dialog.Add(save);
                var cancel = UIUtil.Button("Cancel", null, () => { _rights = 0; Rebuild(); });
                cancel.name = "inventoryRightsCancel";
                _dialog.Add(cancel);
            }
        }

        static Toggle MakeToggle(string name, string label, bool value, Action<bool> set)
        {
            var t = new Toggle(label) { name = name, value = value };
            t.RegisterValueChangedCallback(e => set(e.newValue));
            return t;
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
            var rights = UIUtil.Label(InventoryRules.RightsText(item), "tv-hint-text");
            rights.name = "inventoryRights";
            rights.style.whiteSpace = WhiteSpace.Normal;
            text.Add(rights);
            string placeNote = InventoryRules.PlaceNote(item.IsCreator, item.Copy);
            if (placeNote.Length > 0)
            {
                var pn = UIUtil.Label(placeNote, "tv-hint-text");
                pn.name = "inventoryPlaceNote";
                pn.style.whiteSpace = WhiteSpace.Normal;
                text.Add(pn);
            }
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
                    place.tooltip = placeNote.Length > 0 ? placeNote : "Put a copy in the world.";
                    row.Add(place);
                }
                var rename = UIUtil.Button("Rename", null, () => BeginRename(id));
                rename.name = "inventoryRenameButton";
                bool mayRename = InventoryRules.CanRename(item.IsCreator, item.Modify);
                rename.SetEnabled(mayRename);
                rename.tooltip = mayRename ? "" : InventoryRules.RenameBlockedText;
                row.Add(rename);
                if (InventoryRules.CanGive(item.IsCreator, item.Transfer))
                {
                    var give = UIUtil.Button("Give", null, () => BeginGive(id));
                    give.name = "inventoryGive";
                    give.tooltip = "Give this item to someone in the world.";
                    row.Add(give);
                }
                if (InventoryRules.CanSetRights(item.IsCreator))
                {
                    var sr = UIUtil.Button("Set rights", null, () => BeginSetRights(id));
                    sr.name = "inventorySetRights";
                    sr.tooltip = "Choose what later owners may do.";
                    row.Add(sr);
                }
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

        public Button RowButton(ulong id, string name) => FindRow(id)?.Q<Button>(name);
        internal TextField RowRenameField(ulong id) => FindRow(id)?.Q<TextField>();
    }
}
