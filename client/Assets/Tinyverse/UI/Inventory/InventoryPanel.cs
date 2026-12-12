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
        readonly TextField _search;
        string _query = "";
        const string EmptyText = "Nothing here yet. In build mode, select an object and press Take into inventory.";
        readonly ScrollView _list;
        VisualElement _topBarButton;
        UIRoot _ui;
        Action _onRequested;
        VisualElement _takeBox;
        Button _take;
        Label _takeNote;
        Role _role = Role.Builder;
        int _maxItems; // 0 until Welcome announces Limits.max_inventory_items
        int _maxNameChars = 64;
        ulong _renaming;
        ulong _giving;
        ulong _rights;
        ulong _wearing;
        ulong _expanded; // the row open to its details and buttons; 0 when none is
        ulong _adjusting;
        int _maxWorn; // 0 until Welcome announces Limits.max_worn_items
        readonly Label _worn;
        readonly TextField[] _fitFields = new TextField[9];
        readonly string[] _fitDraft = new string[9];
        int _rowWorn, _rowFree = 5;
        Label _fitError;
        static readonly string[] FitNames = { "px", "py", "pz", "rx", "ry", "rz", "sx", "sy", "sz" };
        bool _rightsCopy, _rightsTransfer, _rightsModify;
        readonly VisualElement _dialog;
        ulong _scripting;
        /// <summary>The member of the item whose script the editor shows (SPEC 19.6.1); 0 is the first.</summary>
        uint _scriptMember;
        string _scriptText = "";
        bool _scriptLoaded, _scriptSaving;
        string _scriptError = "";
        bool _wornScripts = true; // WorldInfo.worn_scripts
        int _maxScriptBytes;
        CodeEditor _code;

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
        /// <summary>Wear an item (id) on a point.</summary>
        public event Action<ulong, WearPoint> WearRequested;
        /// <summary>Take a worn item (id) off.</summary>
        public event Action<ulong> TakeOffRequested;
        /// <summary>Save the fit of a worn item: id, position, rotation, scale.</summary>
        public event Action<ulong, Vector3, Quaternion, Vector3> FitRequested;

        /// <summary>The Script button was pressed: load the item's source (id).</summary>
        public event Action<ulong, uint> ScriptRequested;
        /// <summary>Save pressed in the item script editor: id, source (empty removes the script).</summary>
        public event Action<ulong, uint, string> ScriptSaveRequested;
        /// <summary>The "Runs while worn" toggle was switched: id, on.</summary>
        public event Action<ulong, bool> RunWhileWornRequested;

        public bool IsEditingScript => _scripting != 0;
        public bool ScriptLoaded => _scriptLoaded;
        public string ScriptErrorText => _scriptError;
        public string ScriptSource => _code != null ? _code.Text : _scriptText;
        public bool WornScriptsOn => _wornScripts;
        public CodeEditor ScriptCode => _code;

        public int MaxWorn => _maxWorn;
        public int WornCount => InventoryRules.WornCount(_model.Sorted());
        public string WornText => _worn.text;
        public bool IsChoosingPoint => _wearing != 0;
        public bool IsAdjusting => _adjusting != 0;
        public string FitErrorText => _fitError?.text ?? "";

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
            // Its place (beside the people list, 440 wide) is in Hud.uss; on a small screen it is a side sheet.
            root.AddToClassList("tv-panel");
            root.AddToClassList("tv-inventory");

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
            // Only the list gives up height when the panel is full: the header and the search field keep their own.
            header.style.flexShrink = 0;
            root.Add(header);

            // Filters the rows by name as the user types. The rows are rebuilt on each change; the field itself is not.
            _search = new TextField { name = "inventorySearch", label = "Search", maxLength = 64 };
            _search.style.flexShrink = 0;
            _search.tooltip = "Show only the items whose name contains this";
            _search.RegisterValueChangedCallback(e => { _query = e.newValue; Rebuild(); });
            root.Add(_search);

            _note = UIUtil.PlainLabel("", "tv-hint-text");
            _note.name = "inventoryNote";
            _note.style.whiteSpace = WhiteSpace.Normal;
            root.Add(_note);

            _worn = UIUtil.PlainLabel("", "tv-hint-text");
            _worn.name = "inventoryWorn";
            _worn.style.flexShrink = 0;
            root.Add(_worn);

            _dialog = new VisualElement { name = "inventoryDialog" };
            _dialog.AddToClassList("tv-panel");
            root.Add(_dialog);
            // Typing on a touchscreen: the keyboard can take two thirds of a landscape screen, and the sheet ends
            // above it. The search field and the worn line step aside meanwhile, so the dialog has room to scroll the
            // field into view (on an emulator the dialog was left 70 pixels).
            _dialog.RegisterCallback<FocusInEvent>(e =>
            {
                var target = e.target as VisualElement;
                // The focus lands on the text box inside a field: scroll to the whole field, its frame included.
                _typingField = IsTextInput(target) ? (target?.GetFirstAncestorOfType<TextField>() ?? target) : null;
                SetTyping(_typingField != null);
            });
            // The dialog grows once they have stepped aside: the field was scrolled into the smaller view before, and
            // its top would be left above the larger one.
            _dialog.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (!IsMakingRoomForKeyboard || _typingField?.panel == null) return;
                var body = _dialog.Q<ScrollView>("inventoryDialogBody");
                if (body != null && body.Contains(_typingField)) body.ScrollTo(_typingField);
            });
            _dialog.RegisterCallback<FocusOutEvent>(e =>
            {
                var next = e.relatedTarget as VisualElement;
                if (next == null || !_dialog.Contains(next) || !IsTextInput(next)) SetTyping(false);
            });

            _list = new ScrollView(ScrollViewMode.Vertical) { name = "inventoryList" };
            _list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _list.style.flexShrink = 1;
            root.Add(_list);
            _empty = UIUtil.Label(EmptyText, "tv-hint-text");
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
            panel._ui = ui;
            ui.Sheets.Register(panel);
            panel._onRequested = panel.Toggle;
            ui.InventoryRequested += panel._onRequested;
            panel.VisibilityChanged += ui.SetInventoryOpen;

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
                take.AddToClassList("tv-take-button");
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
            if (_ui != null)
            {
                _ui.InventoryRequested -= _onRequested;
                VisibilityChanged -= _ui.SetInventoryOpen;
                _ui.SetInventoryOpen(false);
                _ui.Sheets.Unregister(this);
                _ui = null;
            }
            Root.RemoveFromHierarchy();
            _topBarButton?.RemoveFromHierarchy();
            _takeBox?.RemoveFromHierarchy();
        }

        internal Button TopBarButton => _topBarButton as Button;
        internal Button TakeButton => _take;

        protected override void OnShown() => RefreshRequested?.Invoke();

        protected override void OnHidden()
        {
            _expanded = 0;
            _renaming = _giving = _rights = _wearing = _adjusting = _scripting = 0;
        }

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
            if (_wearing == item.Id) _wearing = 0;
            if (_adjusting == item.Id) _adjusting = 0;
            Rebuild();
        }

        public void Remove(ulong id)
        {
            if (!_model.Remove(id)) return;
            if (_renaming == id) _renaming = 0;
            if (_giving == id) _giving = 0;
            if (_rights == id) _rights = 0;
            if (_wearing == id) _wearing = 0;
            if (_adjusting == id) _adjusting = 0;
            if (_scripting == id) _scripting = 0;
            Rebuild();
        }

        public void Clear()
        {
            _model.Clear();
            _renaming = _giving = _rights = _wearing = _adjusting = _scripting = 0;
            Rebuild();
        }

        /// <summary>Whether the world runs scripts on worn items (WorldInfo.worn_scripts); the panel says so when it does not.</summary>
        public void SetWornScripts(bool on)
        {
            _wornScripts = on;
            Rebuild();
        }

        /// <summary>The longest script the server takes (Limits.max_script_bytes); 0 while unknown.</summary>
        public void SetMaxScriptBytes(int bytes) => _maxScriptBytes = bytes > 0 ? bytes : 0;

        /// <summary>The most items an avatar may wear (Limits.max_worn_items); 0 while unknown.</summary>
        public void SetWornLimit(int maxWorn)
        {
            _maxWorn = maxWorn > 0 ? maxWorn : 0;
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
            _scripting = 0;
            _rights = _wearing = _adjusting = 0;
            Rebuild();
        }

        /// <summary>Opens the point chooser, as the Wear button does. Visitors may wear.</summary>
        public void BeginWear(ulong id)
        {
            if (!_model.TryGet(id, out var it) || it.IsWorn) return;
            if (!InventoryRules.CanWearMore(WornCount, _maxWorn)) return;
            if (InventoryRules.TakenPoints(_model.Sorted()).Count >= InventoryRules.WearPoints.Length) return;
            _wearing = id;
            _scripting = 0;
            _giving = _rights = _adjusting = 0;
            Rebuild();
        }

        /// <summary>The points of the chooser that can not be picked: the ones already taken.</summary>
        public HashSet<WearPoint> DisabledPoints => InventoryRules.TakenPoints(_model.Sorted());

        /// <summary>Wears the item on a point, as picking one does. A taken point is refused.</summary>
        public void Wear(ulong id, WearPoint point)
        {
            _wearing = 0;
            bool ok = point != WearPoint.None && _model.TryGet(id, out var it) && !it.IsWorn &&
                      !InventoryRules.TakenPoints(_model.Sorted()).Contains(point);
            Rebuild();
            if (ok) WearRequested?.Invoke(id, point);
        }

        /// <summary>Takes a worn item off, as the Take off button does.</summary>
        public void TakeOff(ulong id)
        {
            if (_model.TryGet(id, out var it) && it.IsWorn) TakeOffRequested?.Invoke(id);
        }

        /// <summary>Opens the fit fields of a worn item, as the Adjust button does.</summary>
        public void BeginAdjust(ulong id)
        {
            if (!_model.TryGet(id, out var it) || !it.IsWorn) return;
            _adjusting = id;
            _scripting = 0;
            _giving = _rights = _wearing = 0;
            Rebuild();
            var v = FitValues.Of(it);
            SetFitFields(v);
            ShowFitError("");
        }

        /// <summary>Shows a note under the fit fields; an empty text hides the note.</summary>
        void ShowFitError(string text)
        {
            if (_fitError == null) return;
            _fitError.text = text;
            UIUtil.SetShown(_fitError, text.Length > 0);
        }

        /// <summary>Puts numbers into the nine fields of the open Adjust dialog.</summary>
        public void SetFitFields(FitValues v)
        {
            float[] n = { v.Position.x, v.Position.y, v.Position.z, v.EulerDegrees.x, v.EulerDegrees.y, v.EulerDegrees.z, v.Scale.x, v.Scale.y, v.Scale.z };
            for (int i = 0; i < 9; i++)
                if (_fitFields[i] != null) _fitFields[i].value = InventoryRules.FieldText(n[i]);
        }

        /// <summary>One of the nine fields of the Adjust dialog: px py pz (position), rx ry rz (degrees), sx sy sz (scale).</summary>
        public TextField FitField(string name) => _dialog.Q<TextField>("inventoryFit_" + name);

        /// <summary>Sends the fit of the open Adjust dialog. A field that is not a number, or a value out of range,
        /// keeps the dialog open with a note and nothing is sent.</summary>
        public void SaveFit()
        {
            ulong id = _adjusting;
            if (id == 0 || !_model.TryGet(id, out _)) return;
            var texts = new string[9];
            for (int i = 0; i < 9; i++) texts[i] = _fitFields[i]?.value ?? "";
            if (!InventoryRules.TryParseFit(texts, out var v))
            {
                ShowFitError("Every field must be a number.");
                return;
            }
            string problem = InventoryRules.FitRangeProblem(v);
            if (problem != null)
            {
                ShowFitError(problem);
                return;
            }
            _adjusting = 0;
            Rebuild();
            FitRequested?.Invoke(id, v.Position, v.Rotation, v.Scale);
        }

        /// <summary>Closes the Adjust dialog without sending.</summary>
        public void CancelAdjust()
        {
            _adjusting = 0;
            Rebuild();
        }

        /// <summary>Opens the script editor of an item and asks for its source, as the Script button does.</summary>
        public void BeginScript(ulong id)
        {
            if (!_model.TryGet(id, out var it) || !InventoryRules.CanEditScript(it.IsCreator, it.Modify, it.IsWorn)) return;
            _scripting = id;
            // The first member with a script, or the first member.
            _scriptMember = it.ScriptedMembers.Length > 0 ? it.ScriptedMembers[0] : 0;
            _scriptText = "";
            _scriptLoaded = false;
            _scriptSaving = false;
            _scriptError = "";
            _giving = _rights = _wearing = _adjusting = 0;
            Rebuild();
            ScriptRequested?.Invoke(id, _scriptMember);
        }

        /// <summary>Shows the script of another member of the item being edited (SPEC 19.6.1).</summary>
        public void SelectScriptMember(uint member)
        {
            if (_scripting == 0 || member == _scriptMember) return;
            _scriptMember = member;
            _scriptText = "";
            _scriptLoaded = false;
            _scriptSaving = false;
            _scriptError = "";
            Rebuild();
            ScriptRequested?.Invoke(_scripting, member);
        }

        /// <summary>The source of the item being edited arrived (InventoryScript).</summary>
        public void SetScriptSource(ulong id, uint member, string source)
        {
            if (_scripting != id || member != _scriptMember) return;
            _scriptText = source ?? "";
            _scriptLoaded = true;
            _scriptSaving = false;
            _scriptError = "";
            _code = null; // the old editor held no text yet: do not read it back
            Rebuild();
        }

        /// <summary>Sends the editor's text (an empty text removes the script), as Save does.</summary>
        public void SaveScript()
        {
            ulong id = _scripting;
            if (id == 0 || !_scriptLoaded || _scriptSaving || !_model.TryGet(id, out var it)) return;
            if (!InventoryRules.CanEditScript(it.IsCreator, it.Modify, it.IsWorn)) return;
            string text = ScriptSource;
            if (_maxScriptBytes > 0 && System.Text.Encoding.UTF8.GetByteCount(text) > _maxScriptBytes)
            {
                _scriptText = text;
                _scriptError = $"The script is too long: the most is {_maxScriptBytes} bytes.";
                Rebuild();
                return;
            }
            _scriptText = text;
            _scriptSaving = true;
            _scriptError = "";
            Rebuild();
            ScriptSaveRequested?.Invoke(id, _scriptMember, text);
        }

        /// <summary>The server took the script: close the editor.</summary>
        public void ScriptSaved(ulong id)
        {
            if (_scripting != id) return;
            _scripting = 0;
            _scriptSaving = false;
            Rebuild();
        }

        /// <summary>The save or load was refused: keep the editor open with the text.</summary>
        public void ScriptFailed(ulong id, string reason)
        {
            if (_scripting != id) return;
            _scriptSaving = false;
            _scriptError = reason ?? "";
            Rebuild();
        }

        /// <summary>Closes the script editor without saving.</summary>
        public void CancelScript()
        {
            _scripting = 0;
            Rebuild();
        }

        /// <summary>Switches "Runs while worn", as the toggle does.</summary>
        public void SetRunWhileWorn(ulong id, bool on)
        {
            if (_model.TryGet(id, out var it) && InventoryRules.CanSetRunWhileWorn(it.IsCreator, it.Modify)) RunWhileWornRequested?.Invoke(id, on);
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
            _scripting = 0;
            _giving = _wearing = _adjusting = 0;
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
            UIUtil.SetClass(_count, "tv-error-text", IsFull);
            var sorted = _model.Sorted();
            int wornNow = InventoryRules.WornCount(sorted);
            _rowWorn = wornNow;
            _rowFree = InventoryRules.WearPoints.Length - InventoryRules.TakenPoints(sorted).Count;
            _worn.text = InventoryRules.WornText(wornNow, _maxWorn);
            UIUtil.SetClass(_worn, "tv-error-text", !InventoryRules.CanWearMore(wornNow, _maxWorn));
            bool canPlace = InventoryRules.CanPlace(_role);
            _note.text = canPlace ? "" : "Visitors can't place items. Ask an owner to make you a builder.";
            _noteWanted = !canPlace;
            UIUtil.SetShown(_note, _noteWanted && !IsMakingRoomForKeyboard);
            _list.Clear();
            var items = _model.Sorted();
            var shown = new List<InventoryItemInfo>();
            foreach (var item in items)
                if (InventoryRules.NameMatches(item.Name, _query)) shown.Add(item);
            _empty.text = items.Count == 0 ? EmptyText : $"No items match \"{_query.Trim()}\".";
            UIUtil.SetShown(_empty, shown.Count == 0);
            _count.text = InventoryRules.CountLabel(_model.Count, _maxItems, _query, shown.Count);
            foreach (var item in shown) _list.Add(MakeRow(item, canPlace));
            BuildDialog();
        }

        void BuildDialog()
        {
            // Keep what the user typed in the script editor while the list refreshes around it.
            if (_code != null && _scriptLoaded && !_scriptSaving) _scriptText = _code.Text;
            _code = null;
            // Keep what the user typed in the fit fields while the list refreshes around them.
            if (_adjusting != 0 && _fitFields[0] != null)
                for (int i = 0; i < 9; i++) _fitDraft[i] = _fitFields[i].value;
            _dialog.Clear();
            for (int i = 0; i < 9; i++) _fitFields[i] = null;
            _fitError = null;
            bool giving = _giving != 0 && _model.TryGet(_giving, out _);
            bool rights = _rights != 0 && _model.TryGet(_rights, out _);
            bool wearing = _wearing != 0 && _model.TryGet(_wearing, out _);
            bool adjusting = _adjusting != 0 && _model.TryGet(_adjusting, out _);
            bool scripting = _scripting != 0 && _model.TryGet(_scripting, out _);
            bool dialogOpen = giving || rights || wearing || adjusting || scripting;
            UIUtil.SetShown(_dialog, dialogOpen);
            // The dialog takes the list's place while it is open: the list's layout did not move down for it, so the
            // rows showed through the dialog. Hiding the list keeps the two apart.
            UIUtil.SetShown(_list, !dialogOpen);
            if (scripting) { BuildScriptDialog(); return; }
            if (!giving && !rights && wearing)
            {
                _model.TryGet(_wearing, out var item);
                ulong id = _wearing;
                var body = DialogBody();
                body.Add(UIUtil.PlainLabel($"Wear \"{item.Name}\" on:", "tv-person__name"));
                var taken = InventoryRules.TakenPoints(_model.Sorted());
                foreach (var point in InventoryRules.WearPoints)
                {
                    var p = point;
                    var b = UIUtil.Button(InventoryRules.PointName(p), null, () => Wear(id, p));
                    b.name = "inventoryWearAt" + p;
                    bool free = !taken.Contains(p);
                    b.SetEnabled(free);
                    b.tooltip = free ? "" : "Something is worn here already.";
                    body.Add(b);
                }
                var cancel = UIUtil.Button("Cancel", null, () => { _wearing = 0; Rebuild(); });
                cancel.name = "inventoryWearCancel";
                body.Add(cancel);
            }
            else if (!giving && !rights && adjusting)
            {
                _model.TryGet(_adjusting, out var item);
                var body = DialogBody();
                body.Add(UIUtil.PlainLabel($"Adjust \"{item.Name}\" on the {InventoryRules.PointName(item.WornAt).ToLowerInvariant()}:", "tv-person__name"));
                var start = FitValues.Of(item);
                float[] n = { start.Position.x, start.Position.y, start.Position.z, start.EulerDegrees.x, start.EulerDegrees.y, start.EulerDegrees.z, start.Scale.x, start.Scale.y, start.Scale.z };
                string[] titles = { "Position (m)", "Rotation (degrees)", "Size (scale)" };
                for (int set = 0; set < 3; set++)
                {
                    body.Add(UIUtil.Label(titles[set], "tv-hint-text"));
                    var line = new VisualElement();
                    line.AddToClassList("tv-row");
                    for (int axis = 0; axis < 3; axis++)
                    {
                        int i = set * 3 + axis;
                        var f = new TextField { name = "inventoryFit_" + FitNames[i], value = _fitDraft[i] ?? InventoryRules.FieldText(n[i]) };
                        f.style.flexGrow = 1;
                        f.style.minWidth = 50;
                        _fitFields[i] = f;
                        line.Add(f);
                    }
                    body.Add(line);
                }
                _fitError = UIUtil.Label("", "tv-error-text");
                _fitError.name = "inventoryFitError";
                UIUtil.SetShown(_fitError, false); // no note until there is an error to show
                body.Add(_fitError);
                var save = UIUtil.Button("Save", null, SaveFit);
                save.name = "inventoryFitSave";
                body.Add(save);
                var cancel = UIUtil.Button("Cancel", null, CancelAdjust);
                cancel.name = "inventoryFitCancel";
                body.Add(cancel);
            }
            if (_adjusting == 0) System.Array.Clear(_fitDraft, 0, 9);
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

        /// <summary>Whether the search field and the worn line are out of the way of a keyboard (see the constructor).</summary>
        public bool IsMakingRoomForKeyboard { get; private set; }

        /// <summary>On the panel while it makes room for a keyboard.</summary>
        public const string TypingClass = "tv-inventory--typing";

        void SetTyping(bool typing)
        {
            typing = typing && _ui != null && _ui.IsTouchscreen;
            if (typing == IsMakingRoomForKeyboard) return;
            IsMakingRoomForKeyboard = typing;
            UIUtil.SetClass(Root, TypingClass, typing); // Touch.uss: the dialog's own frame gives up its room too
            UIUtil.SetShown(_search, !typing);
            UIUtil.SetShown(_worn, !typing);
            UIUtil.SetShown(_note, _noteWanted && !typing);
        }

        bool _noteWanted;
        VisualElement _typingField;

        static bool IsTextInput(VisualElement e)
        {
            for (; e != null; e = e.hierarchy.parent)
                if (e is TextField || e.ClassListContains(UIRoot.KeyboardFitClass)) return true;
            return false;
        }

        /// <summary>
        /// A scrolling box for the Wear and Adjust dialogs. On a short sheet the dialog has less height than its
        /// content: without it the labels, fields and buttons shrank into each other, and the keyboard's scroll to a
        /// focused field found nothing to scroll (UIRoot scrolls the sheet's outermost scroll view).
        /// </summary>
        ScrollView DialogBody()
        {
            var body = new ScrollView(ScrollViewMode.Vertical) { name = "inventoryDialogBody" };
            body.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            body.style.flexShrink = 1;
            _dialog.Add(body);
            return body;
        }

        void BuildScriptDialog()
        {
            _model.TryGet(_scripting, out var item);
            _dialog.Add(UIUtil.PlainLabel($"Script of \"{item.Name}\":", "tv-person__name"));
            if (item.ObjectCount > 1)
            {
                // One script per scripted member (SPEC 19.6.1): a row of members, the shown one is off.
                var members = new VisualElement { name = "inventoryScriptMembers" };
                members.style.flexDirection = FlexDirection.Row;
                members.style.flexWrap = Wrap.Wrap;
                for (int m = 0; m < item.ObjectCount; m++)
                {
                    uint index = (uint)m;
                    bool scripted = System.Array.IndexOf(item.ScriptedMembers, index) >= 0;
                    var button = UIUtil.Button($"Part {m + 1}{(scripted ? " *" : "")}", null, () => SelectScriptMember(index));
                    button.name = $"inventoryScriptMember{m}";
                    button.SetEnabled(index != _scriptMember);
                    members.Add(button);
                }
                _dialog.Add(members);
            }
            var host = new VisualElement { name = "inventoryScriptCode" };
            host.style.height = 220;
            host.style.flexShrink = 0;
            // The code editor's size and look are in Build.uss, which the HUD does not load. Give the editor's own
            // box the sheets the Build UXML links: they reach only the editor, not the rest of the HUD.
            foreach (var sheet in UIResources.LinkedStyleSheets(UIResources.Build)) host.styleSheets.Add(sheet);
            _dialog.Add(host);
            var font = Resources.Load<Font>(ScriptEditor.FontPath);
            _code = new CodeEditor(host, font);
            _code.SetText(_scriptText);
            _code.SetReadOnly(!_scriptLoaded || _scriptSaving);
            _code.SaveShortcut += SaveScript;
            var note = UIUtil.Label(!_scriptLoaded ? "Loading the script..." : "An empty script removes it. It starts when you wear the item.", "tv-hint-text");
            note.name = "inventoryScriptNote";
            note.style.whiteSpace = WhiteSpace.Normal;
            _dialog.Add(note);
            var err = UIUtil.Label(_scriptError, "tv-error-text");
            err.name = "inventoryScriptError";
            err.style.whiteSpace = WhiteSpace.Normal;
            UIUtil.SetShown(err, _scriptError.Length > 0);
            _dialog.Add(err);
            var save = UIUtil.Button("Save", null, SaveScript);
            save.name = "inventoryScriptSave";
            save.SetEnabled(_scriptLoaded && !_scriptSaving);
            _dialog.Add(save);
            var cancel = UIUtil.Button("Cancel", null, CancelScript);
            cancel.name = "inventoryScriptCancel";
            _dialog.Add(cancel);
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
            // One line per item: the card's header has the name and a + or - that opens the rest. Under the header come
            // the details and then the buttons (the row). Both are always built and only hidden while the item is shut,
            // so the buttons can still be found by name. The buttons wrap onto lines of their own, so none is pushed
            // past the panel's edge however narrow the panel is (a row of seven buttons is wider than it).
            var card = new VisualElement { userData = id };
            card.AddToClassList("tv-person");
            card.style.flexDirection = FlexDirection.Column;
            card.style.alignItems = Align.Stretch; // tv-person centres its children, which would shrink the header
            bool open = _expanded == id || _renaming == id;
            var header = new VisualElement { name = "inventoryHeader" };
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.RegisterCallback<ClickEvent>(_ => ToggleRow(id));
            var row = new VisualElement { name = "inventoryBody" };
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap = Wrap.Wrap;
            row.style.alignItems = Align.FlexStart; // buttons keep their own height, not the details' height
            row.style.marginTop = 4;
            UIUtil.SetShown(row, open);
            // Two lines of buttons, each with its own group, so that a lone button never sits on a line by itself:
            // the first line takes the item's actions, the second the script, giving and rights.
            var row2 = new VisualElement { name = "inventoryBody2" };
            row2.style.flexDirection = FlexDirection.Row;
            row2.style.flexWrap = Wrap.Wrap;
            row2.style.alignItems = Align.FlexStart;
            UIUtil.SetShown(row2, open);

            // The details: a block of their own above the buttons, so the two never share a line.
            var text = new VisualElement { name = "inventoryDetails" };
            UIUtil.SetShown(text, open);
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.style.marginBottom = 4;
            text.style.minWidth = 80;
            if (_renaming == id)
            {
                var field = new TextField { value = item.Name, maxLength = _maxNameChars, name = "inventoryRename" };
                // Trickle-down, as the chat input does: the text field itself would otherwise take Enter first.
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
                }, TrickleDown.TrickleDown);
                field.style.flexGrow = 1;
                header.Add(field);
            }
            else
            {
                var name = UIUtil.PlainLabel(item.Name, "tv-person__name");
                name.style.flexGrow = 1;
                name.style.flexShrink = 1;
                name.style.minWidth = 0;
                header.Add(name);
            }
            if (item.IsWorn)
            {
                var wornTag = UIUtil.Label("worn", "tv-hint-text");
                wornTag.name = "inventoryWornTag";
                wornTag.style.marginLeft = 6;
                header.Add(wornTag);
            }
            var toggle = UIUtil.Label(open ? "-" : "+", "tv-hint-text");
            toggle.name = "inventoryToggle";
            toggle.style.marginLeft = 8;
            header.Add(toggle);
            card.Add(header);
            card.Add(text);
            card.Add(row);
            card.Add(row2);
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
            if (item.HasScript)
            {
                var hs = UIUtil.Label(InventoryRules.HasScriptText, "tv-hint-text");
                hs.name = "inventoryHasScript";
                text.Add(hs);
                var rww = new Toggle("Runs while worn") { name = "inventoryRunWhileWorn", value = item.RunWhileWorn };
                bool mayToggle = InventoryRules.CanSetRunWhileWorn(item.IsCreator, item.Modify);
                rww.SetEnabled(mayToggle);
                rww.RegisterValueChangedCallback(e => SetRunWhileWorn(id, e.newValue));
                text.Add(rww);
                string rwNote = InventoryRules.RunWhileWornNote(_wornScripts, item.IsCreator, item.Modify);
                if (rwNote.Length > 0)
                {
                    var rn = UIUtil.Label(rwNote, "tv-hint-text");
                    rn.name = "inventoryRunWhileWornNote";
                    rn.style.whiteSpace = WhiteSpace.Normal;
                    text.Add(rn);
                }
            }
            if (item.IsWorn)
            {
                var wornAt = UIUtil.Label(InventoryRules.WornAtText(item.WornAt), "tv-hint-text");
                wornAt.name = "inventoryWornAt";
                text.Add(wornAt);
            }

            if (_renaming == id)
            {
                var save = UIUtil.Button("Save", null, () => CommitRename(id, card.Q<TextField>()?.value));
                save.name = "inventorySave";
                row.Add(save);
                row.Add(UIUtil.Button("Cancel", null, CancelRename));
            }
            else
            {
                int worn = _rowWorn;
                int free = _rowFree;
                var wb = InventoryRules.RowWearButtons(item.IsWorn, worn, _maxWorn, free);
                if (wb.ShowWear)
                {
                    var wear = UIUtil.Button("Wear", null, () => BeginWear(id));
                    wear.name = "inventoryWear";
                    wear.SetEnabled(wb.WearEnabled);
                    wear.tooltip = InventoryRules.WearBlockedText(worn, _maxWorn, free);
                    row.Add(wear);
                }
                if (wb.ShowTakeOff)
                {
                    var off = UIUtil.Button("Take off", null, () => TakeOff(id));
                    off.name = "inventoryTakeOff";
                    row.Add(off);
                }
                if (wb.ShowAdjust)
                {
                    var adj = UIUtil.Button("Adjust", null, () => BeginAdjust(id));
                    adj.name = "inventoryAdjust";
                    adj.tooltip = "Move, turn and resize it on your body.";
                    row.Add(adj);
                }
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
                var scriptBtn = UIUtil.Button("Script", null, () => BeginScript(id));
                scriptBtn.name = "inventoryScript";
                bool mayScript = InventoryRules.CanEditScript(item.IsCreator, item.Modify, item.IsWorn);
                scriptBtn.SetEnabled(mayScript);
                scriptBtn.tooltip = mayScript ? "Edit the script of this item." : InventoryRules.ScriptBlockedText(item.IsCreator, item.Modify, item.IsWorn);
                row2.Add(scriptBtn);
                if (!mayScript)
                {
                    var why = UIUtil.Label(InventoryRules.ScriptBlockedText(item.IsCreator, item.Modify, item.IsWorn), "tv-hint-text");
                    why.name = "inventoryScriptWhy";
                    why.style.whiteSpace = WhiteSpace.Normal;
                    text.Add(why);
                }
                if (InventoryRules.CanGive(item.IsCreator, item.Transfer))
                {
                    var give = UIUtil.Button("Give", null, () => BeginGive(id));
                    give.name = "inventoryGive";
                    // The server refuses a worn item, so the button waits until it is taken off.
                    give.SetEnabled(!item.IsWorn);
                    give.tooltip = item.IsWorn ? "Take it off first to give it." : "Give this item to someone in the world.";
                    row2.Add(give);
                }
                if (InventoryRules.CanSetRights(item.IsCreator))
                {
                    var sr = UIUtil.Button("Set rights", null, () => BeginSetRights(id));
                    sr.name = "inventorySetRights";
                    sr.tooltip = "Choose what later owners may do.";
                    row2.Add(sr);
                }
                var del = new Button(() => AskDelete(id)) { name = "inventoryDelete", tooltip = "Delete from the inventory" };
                del.AddToClassList("tv-icon-button");
                del.Add(new Icon(IconKind.Trash));
                // On the name line, at the right edge. Its click stops here so that it does not also open the row.
                del.RegisterCallback<ClickEvent>(e => e.StopPropagation());
                header.Add(del);
            }
            return card;
        }

        /// <summary>Opens the row's details and buttons, or shuts them if they are open. One row is open at a time.</summary>
        void ToggleRow(ulong id)
        {
            if (_renaming == id) return; // the name field has the click while renaming
            _expanded = _expanded == id ? 0 : id;
            Rebuild();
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

        public VisualElement RowQuery(ulong id, string name) => FindRow(id)?.Q(name);
        public Button RowButton(ulong id, string name) => FindRow(id)?.Q<Button>(name);
        internal TextField RowRenameField(ulong id) => FindRow(id)?.Q<TextField>();
    }
}
