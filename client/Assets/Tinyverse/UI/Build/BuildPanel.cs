using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// The build toolbar and inspector, shown in build mode. Setters show state without raising
    /// events; every user change raises an event for the glue.
    /// </summary>
    public sealed class BuildPanel : UIPanel
    {
        public const float MinScale = 0.01f, MaxScale = 64f;
        public const float MinSnapStep = 0.01f, MaxSnapStep = 16f;
        /// <summary>The server's floating-text limit unless it says otherwise (SPEC 14.4).</summary>
        public const int DefaultMaxFloatingTextLength = 100;

        static readonly ShapeKind[] Shapes = (ShapeKind[])Enum.GetValues(typeof(ShapeKind));
        static readonly BuildTool[] Tools = (BuildTool[])Enum.GetValues(typeof(BuildTool));
        static readonly MaterialKind[] Materials = (MaterialKind[])Enum.GetValues(typeof(MaterialKind));

        readonly Dictionary<ShapeKind, Button> _shapeButtons = new Dictionary<ShapeKind, Button>();
        readonly Dictionary<BuildTool, Button> _toolButtons = new Dictionary<BuildTool, Button>();
        readonly Dictionary<MaterialKind, Button> _materialButtons = new Dictionary<MaterialKind, Button>();
        readonly Button _undo, _redo, _close, _duplicate, _delete, _link, _unlink;
        readonly Button _multi, _quickDuplicate, _quickDelete;
        readonly Toggle _snap;
        readonly TextField _snapStep;
        readonly VisualElement _disabled;
        readonly Label _disabledText;
        readonly VisualElement _tools;
        readonly VisualElement _inspectorBody;
        readonly VisualElement _meta;
        readonly Label _nothing;
        readonly Label _readOnlyNote;
        readonly TextField _name;
        readonly TextField _text;
        readonly TextField _texture, _mesh, _uploadPath, _uploadName;
        readonly Button _uploadChoose;
        readonly Label _uploadChosen;
        string _chosenPath = "";
        readonly Button _uploadButton;
        readonly Label _uploadStatus;
        int _maxTextLength = DefaultMaxFloatingTextLength;
        readonly Toggle _solid, _locked, _seat, _water;
        readonly Label _owner, _id;
        readonly VisualElement _tabs, _tabScriptDot;
        readonly Button _tabBuild, _tabObject, _tabScript;
        readonly VisualElement _pageBuild, _pageObject, _pageScript;

        public ColorPicker ColorPicker { get; }
        public Vector3Fields PositionFields { get; }
        public Vector3Fields RotationFields { get; }
        public Vector3Fields ScaleFields { get; }
        /// <summary>The Script section for the selected object; the glue wires its events to the network.</summary>
        public ScriptEditor Script { get; }

        public event Action<ShapeKind> ShapeSelected;
        public event Action<BuildTool> ToolSelected;
        /// <summary>Snap toggled or its step changed: (enabled, step in metres).</summary>
        public event Action<bool, float> SnapChanged;
        /// <summary>Live colour while dragging in the picker.</summary>
        public event Action<Color> ColorChanged;
        /// <summary>Final colour of an edit (release, hex submit, swatch).</summary>
        public event Action<Color> ColorCommitted;
        public event Action<MaterialKind> MaterialSelected;
        public event Action<string> NameChanged;
        /// <summary>The floating text was committed (Enter or leaving the field); empty removes it.</summary>
        public event Action<string> FloatingTextChanged;
        public event Action<string> TextureChanged;
        /// <summary>The mesh name typed in the inspector (SPEC 22.2); empty for the primitive shape.</summary>
        public event Action<string> MeshChanged;
        /// <summary>A picture to upload: its file path, and the name it is uploaded as (empty to take the file name).</summary>
        public event Action<string, string> ImageUploadRequested;
        /// <summary>Choose... was pressed (phone only, see <see cref="SetFilePickerMode"/>).</summary>
        public event Action ChooseFileRequested;
        public event Action<Vector3> PositionChanged;
        /// <summary>Euler angles in degrees.</summary>
        public event Action<Vector3> RotationChanged;
        public event Action<Vector3> ScaleChanged;
        public event Action<bool> SolidChanged;
        public event Action<bool> LockedChanged;
        /// <summary>The Seat checkbox changed: avatars can (true) or cannot sit on the object.</summary>
        public event Action<bool> SeatChanged;
        /// <summary>The Water checkbox changed: the object is (true) or is not water that avatars swim in.</summary>
        public event Action<bool> WaterChanged;
        public event Action DuplicateRequested;
        public event Action DeleteRequested;
        /// <summary>The Link button: link the picked objects into one group.</summary>
        public event Action LinkRequested;
        /// <summary>The Unlink button: dissolve the selected group.</summary>
        public event Action UnlinkRequested;
        public event Action UndoRequested;
        public event Action RedoRequested;
        /// <summary>The Multi toggle changed: taps add to and remove from the selection (what Shift+click does).</summary>
        public event Action<bool> MultiSelectChanged;
        /// <summary>The panel's close button; UIRoot turns it into BuildModeToggled.</summary>
        public event Action CloseRequested;

        public ShapeKind Shape { get; private set; } = ShapeKind.Box;
        public BuildTool Tool { get; private set; } = BuildTool.Place;
        public bool SnapEnabled => _snap.value;
        public bool MultiSelect { get; private set; }
        public float SnapStep { get; private set; } = 0.25f;
        public Color Color => ColorPicker.Color;
        public MaterialKind Material { get; private set; } = MaterialKind.Matte;
        public bool BuildAllowed { get; private set; } = true;
        public bool HasSelection { get; private set; }
        public SelectedObjectInfo Selection { get; private set; }
        public bool IsInspectorReadOnly { get; private set; }
        public bool CanUndo => _undo.enabledSelf;
        public bool CanRedo => _redo.enabledSelf;
        public string DisabledReason => BuildAllowed ? null : _disabledText.text;

        internal BuildPanel(VisualElement root) : this(root, null) { }

        internal BuildPanel(VisualElement root, ConfirmDialog confirm) : base(root)
        {
            _undo = Q<Button>("buildUndo");
            _redo = Q<Button>("buildRedo");
            _close = Q<Button>("buildClose");
            _undo.Add(new Icon(IconKind.Undo));
            _redo.Add(new Icon(IconKind.Redo));
            _close.Add(new Icon(IconKind.Close));
            _undo.clicked += () => UndoRequested?.Invoke();
            _redo.clicked += () => RedoRequested?.Invoke();
            _close.clicked += () => CloseRequested?.Invoke();

            _tabs = Q<VisualElement>("buildTabs");
            _tabBuild = Q<Button>("buildTabBuild");
            _tabObject = Q<Button>("buildTabObject");
            _tabScript = Q<Button>("buildTabScript");
            _tabScriptDot = Q<VisualElement>("buildTabScriptDot");
            _pageBuild = Q<VisualElement>("buildPageBuild");
            _pageObject = Q<VisualElement>("buildPageObject");
            _pageScript = Q<VisualElement>("buildPageScript");
            _tabBuild.tooltip = "Shapes, tools, colour and material";
            _tabObject.tooltip = "The selected object: its name, text, position, flags, pictures and meshes";
            _tabBuild.clicked += () => ShowTab(BuildTab.Build);
            _tabObject.clicked += () => ShowTab(BuildTab.Object);
            _tabScript.clicked += ShowScriptEditor;

            _disabled = Q<VisualElement>("buildDisabled");
            _disabledText = Q<Label>("buildDisabledText");
            _tools = Q<VisualElement>("buildTools");
            // Larger wheel steps so the panel scrolls briskly when it is taller than the window.
            ((ScrollView)_tools).mouseWheelScrollSize = 60f;

            var shapeRow = Q<VisualElement>("buildShapes");
            foreach (var s in Shapes)
            {
                var shape = s;
                var b = IconButton(Icon.For(s), Title(s.ToString()), "tv-tile");
                b.clicked += () => { SetShape(shape); ShapeSelected?.Invoke(shape); };
                _shapeButtons[s] = b;
                shapeRow.Add(b);
            }

            var toolRow = Q<VisualElement>("buildToolRow");
            string[] toolKeys = { "1", "2", "3", "4", "5" };
            for (int i = 0; i < Tools.Length; i++)
            {
                var tool = Tools[i];
                var b = IconButton(Icon.For(tool), Title(tool.ToString()), "tv-segment");
                b.tooltip = Title(tool.ToString()) + " (" + toolKeys[i] + ")";
                b.clicked += () => ChooseTool(tool);
                _toolButtons[tool] = b;
                toolRow.Add(b);
            }

            // Multi replaces Shift+click; Duplicate and Delete are the keys' buttons within reach of a thumb (the inspector
            // has them too, further down). The two actions show on a touchscreen only (Build.uss).
            var quick = new VisualElement();
            quick.AddToClassList("tv-segments");
            quick.AddToClassList("tv-build__quick");
            quick.name = "buildQuickRow";
            _multi = IconButton(IconKind.Plus, "Multi", "tv-segment");
            _multi.name = "buildMulti";
            _multi.tooltip = "Multi-select: taps add objects to the selection and remove them (Shift+click)";
            _multi.clicked += () => { SetMultiSelect(!MultiSelect); MultiSelectChanged?.Invoke(MultiSelect); };
            _quickDuplicate = IconButton(IconKind.Duplicate, "Duplicate", "tv-segment");
            _quickDuplicate.name = "buildQuickDuplicate";
            _quickDuplicate.AddToClassList("tv-build__quick-action");
            _quickDuplicate.clicked += () => { if (HasSelection && _duplicate.enabledSelf) DuplicateRequested?.Invoke(); };
            _quickDelete = IconButton(IconKind.Trash, "Delete", "tv-segment");
            _quickDelete.name = "buildQuickDelete";
            _quickDelete.AddToClassList("tv-build__quick-action");
            _quickDelete.clicked += () => { if (HasSelection && !IsInspectorReadOnly) DeleteRequested?.Invoke(); };
            quick.Add(_multi);
            quick.Add(_quickDuplicate);
            quick.Add(_quickDelete);
            toolRow.parent.Insert(toolRow.parent.IndexOf(toolRow) + 1, quick);

            _snap = Q<Toggle>("buildSnap");
            _snapStep = Q<TextField>("buildSnapStep");
            _snapStep.maxLength = 6;
            _snap.RegisterValueChangedCallback(e => { _snapStep.SetEnabled(e.newValue); SnapChanged?.Invoke(e.newValue, SnapStep); });
            _snapStep.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.StopPropagation(); CommitSnapStep(_snapStep.value); }
            }, TrickleDown.TrickleDown);
            _snapStep.RegisterCallback<FocusOutEvent>(_ => CommitSnapStep(_snapStep.value));

            ColorPicker = new ColorPicker(Q<VisualElement>("colorPicker"));
            ColorPicker.ColorChanged += c => ColorChanged?.Invoke(c);
            ColorPicker.ColorCommitted += c => ColorCommitted?.Invoke(c);

            var materialRow = Q<VisualElement>("buildMaterials");
            foreach (var m in Materials)
            {
                var mat = m;
                var b = new Button(() => { SetMaterial(mat); MaterialSelected?.Invoke(mat); }) { tooltip = Title(m.ToString()) };
                b.AddToClassList("tv-material");
                var chip = new VisualElement { pickingMode = PickingMode.Ignore };
                chip.AddToClassList("tv-material__chip");
                chip.AddToClassList("tv-material__chip--" + m.ToString().ToLowerInvariant());
                var shine = new VisualElement { pickingMode = PickingMode.Ignore };
                shine.AddToClassList("tv-material__shine");
                chip.Add(shine);
                b.Add(chip);
                var label = UIUtil.Label(Title(m.ToString()), "tv-material__label");
                label.pickingMode = PickingMode.Ignore;
                b.Add(label);
                _materialButtons[m] = b;
                materialRow.Add(b);
            }

            _inspectorBody = Q<VisualElement>("inspectorBody");
            _meta = Q<VisualElement>("inspectorMeta");
            _nothing = Q<Label>("inspectorNothing");
            _readOnlyNote = Q<Label>("inspectorReadOnly");
            _name = Q<TextField>("inspectorName");
            _name.maxLength = Validation.MaxObjectNameLength;
            _name.textEdition.placeholder = "Unnamed";
            _name.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.StopPropagation(); CommitName(_name.value); }
            }, TrickleDown.TrickleDown);
            _name.RegisterCallback<FocusOutEvent>(_ => CommitName(_name.value));

            _text = Q<TextField>("inspectorText");
            _text.maxLength = _maxTextLength;
            _text.textEdition.placeholder = "Shown above the object";
            _text.tooltip = $"Floating text, at most {_maxTextLength} characters";
            _text.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.StopPropagation(); CommitFloatingText(_text.value); }
            }, TrickleDown.TrickleDown);
            _text.RegisterCallback<FocusOutEvent>(_ => CommitFloatingText(_text.value));

            _texture = Q<TextField>("inspectorTexture");
            _texture.maxLength = Validation.MaxPictureNameLength;
            _texture.textEdition.placeholder = "None";
            _texture.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.StopPropagation(); CommitTexture(_texture.value); }
            }, TrickleDown.TrickleDown);
            _texture.RegisterCallback<FocusOutEvent>(_ => CommitTexture(_texture.value));

            _mesh = Q<TextField>("inspectorMesh");
            _mesh.maxLength = Validation.MaxPictureNameLength;
            _mesh.textEdition.placeholder = "None";
            _mesh.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.StopPropagation(); CommitMesh(_mesh.value); }
            }, TrickleDown.TrickleDown);
            _mesh.RegisterCallback<FocusOutEvent>(_ => CommitMesh(_mesh.value));

            _uploadPath = Q<TextField>("uploadPath");
            _uploadPath.textEdition.placeholder = "/path/to/picture.png or model.glb";
            _uploadName = Q<TextField>("uploadName");
            _uploadName.maxLength = Validation.MaxPictureNameLength;
            _uploadName.textEdition.placeholder = "file name";
            _uploadStatus = Q<Label>("uploadStatus");
            _uploadButton = Q<Button>("uploadImage");
            _uploadChoose = Q<Button>("uploadChoose");
            _uploadChosen = Q<Label>("uploadChosen");
            _uploadChoose.clicked += () => ChooseFileRequested?.Invoke();
            SetFilePickerMode(false);
            _uploadButton.clicked += () => ImageUploadRequested?.Invoke(_filePickerMode ? _chosenPath : _uploadPath.value.Trim(), _uploadName.value.Trim());

            Script = new ScriptEditor(Q<VisualElement>("scriptSection"), confirm);
            Script.WideChanged += wide => UIUtil.SetClass(Root.parent ?? Root, "tv-build-slot--wide", wide);
            Script.StatusChanged += _ => RefreshTabs();

            PositionFields = new Vector3Fields(Q<VisualElement>("inspectorPosition")) { Step = 0.1f };
            RotationFields = new Vector3Fields(Q<VisualElement>("inspectorRotation"), r => Mathf.Repeat(r + 180f, 360f) - 180f) { Step = 15f };
            ScaleFields = new Vector3Fields(Q<VisualElement>("inspectorScale"), s => Mathf.Clamp(s, MinScale, MaxScale)) { Step = 0.1f };
            PositionFields.Changed += v => { var s = Selection; s.Position = v; Selection = s; PositionChanged?.Invoke(v); };
            RotationFields.Changed += v => { var s = Selection; s.Rotation = v; Selection = s; RotationChanged?.Invoke(v); };
            ScaleFields.Changed += v => { var s = Selection; s.Scale = v; Selection = s; ScaleChanged?.Invoke(v); };

            _solid = Q<Toggle>("inspectorSolid");
            _locked = Q<Toggle>("inspectorLocked");
            _seat = Q<Toggle>("inspectorSeat");
            _water = Q<Toggle>("inspectorWater");
            _solid.RegisterValueChangedCallback(e => { var s = Selection; s.Solid = e.newValue; Selection = s; SolidChanged?.Invoke(e.newValue); });
            _locked.RegisterValueChangedCallback(e => { var s = Selection; s.Locked = e.newValue; Selection = s; LockedChanged?.Invoke(e.newValue); });
            _seat.RegisterValueChangedCallback(e => { var s = Selection; s.Seat = e.newValue; Selection = s; SeatChanged?.Invoke(e.newValue); });
            _water.RegisterValueChangedCallback(e => { var s = Selection; s.Water = e.newValue; Selection = s; WaterChanged?.Invoke(e.newValue); });
            _owner = Q<Label>("inspectorOwner");
            _owner.enableRichText = false;
            _id = Q<Label>("inspectorId");
            _id.selection.isSelectable = true;
            _duplicate = Q<Button>("inspectorDuplicate");
            _delete = Q<Button>("inspectorDelete");
            _duplicate.Insert(0, new Icon(IconKind.Duplicate));
            _delete.Insert(0, new Icon(IconKind.Trash));
            _duplicate.clicked += () => { if (HasSelection) DuplicateRequested?.Invoke(); };
            _delete.clicked += () => { if (HasSelection && !IsInspectorReadOnly) DeleteRequested?.Invoke(); };
            _link = LinkButton("Link", "Link the picked objects into one group (Shift+click, or the Multi toggle, picks more).");
            _unlink = LinkButton("Unlink", "Break the selected group into separate objects.");
            _link.clicked += () => { if (HasSelection && !IsInspectorReadOnly) LinkRequested?.Invoke(); };
            _unlink.clicked += () => { if (HasSelection && !IsInspectorReadOnly) UnlinkRequested?.Invoke(); };
            var actions = _duplicate.parent;
            actions.Insert(actions.IndexOf(_duplicate) + 1, _link);
            actions.Insert(actions.IndexOf(_duplicate) + 2, _unlink);
            SetLinkState(1, false, false);

            SetShape(ShapeKind.Box);
            SetTool(BuildTool.Place);
            SetSnap(true, SnapStep);
            SetMaterial(MaterialKind.Matte);
            SetUndoRedo(false, false);
            SetBuildAllowed(true);
            ClearSelection();
            ShowTab(BuildTab.Build);
            Hide();
        }

        public void SetShape(ShapeKind shape)
        {
            Shape = shape;
            foreach (var kv in _shapeButtons) UIUtil.SetClass(kv.Value, "tv-tile--active", kv.Key == shape);
        }

        public void SetTool(BuildTool tool)
        {
            Tool = tool;
            foreach (var kv in _toolButtons) UIUtil.SetClass(kv.Value, "tv-segment--active", kv.Key == tool);
        }

        /// <summary>Shows the Multi toggle on or off, without raising <see cref="MultiSelectChanged"/>.</summary>
        public void SetMultiSelect(bool on)
        {
            MultiSelect = on;
            UIUtil.SetClass(_multi, "tv-segment--active", on);
        }

        void RefreshQuickActions()
        {
            if (_quickDuplicate == null) return;
            _quickDuplicate.SetEnabled(HasSelection && _duplicate.enabledSelf);
            _quickDelete.SetEnabled(HasSelection && !IsInspectorReadOnly && BuildAllowed);
        }

        /// <summary>Selects a tool as the user would (button or number key); raises <see cref="ToolSelected"/>.</summary>
        public void ChooseTool(BuildTool tool)
        {
            if (!BuildAllowed) return;
            SetTool(tool);
            ToolSelected?.Invoke(tool);
        }

        public void SetSnap(bool enabled, float step)
        {
            SnapStep = Mathf.Clamp(step, MinSnapStep, MaxSnapStep);
            _snap.SetValueWithoutNotify(enabled);
            _snapStep.SetValueWithoutNotify(Validation.FormatFloat(SnapStep));
            _snapStep.SetEnabled(enabled);
        }

        /// <summary>Applies a typed snap step as committing the field would. Returns false (and reverts) if invalid.</summary>
        public bool CommitSnapStep(string text)
        {
            if (!Validation.TryParseFloat(text, out float step) || step <= 0f)
            {
                _snapStep.SetValueWithoutNotify(Validation.FormatFloat(SnapStep));
                return false;
            }
            step = Mathf.Clamp(step, MinSnapStep, MaxSnapStep);
            _snapStep.SetValueWithoutNotify(Validation.FormatFloat(step));
            if (Mathf.Approximately(step, SnapStep)) return true;
            SnapStep = step;
            SnapChanged?.Invoke(SnapEnabled, step);
            return true;
        }

        public void SetColor(Color c) => ColorPicker.SetColor(c);

        public void SetMaterial(MaterialKind material)
        {
            Material = material;
            foreach (var kv in _materialButtons) UIUtil.SetClass(kv.Value, "tv-material--active", kv.Key == material);
        }

        public void SetUndoRedo(bool canUndo, bool canRedo)
        {
            _undo.SetEnabled(canUndo);
            _redo.SetEnabled(canRedo);
            _undo.tooltip = "Undo (Ctrl+Z)";
            _redo.tooltip = "Redo (Ctrl+Y)";
        }

        /// <summary>Whether the user may build at all. When not, the tools are replaced by <paramref name="reason"/>.</summary>
        public void SetBuildAllowed(bool allowed, string reason = null)
        {
            BuildAllowed = allowed;
            _disabledText.text = string.IsNullOrEmpty(reason)
                ? "Visitors can look around but not build. Ask an owner of this world to make you a builder."
                : reason;
            UIUtil.SetShown(_disabled, !allowed);
            UIUtil.SetShown(_tools, allowed);
            UIUtil.SetShown(_tabs, allowed);
            RefreshTabs();
        }

        /// <summary>Shows the selected object. With <paramref name="editable"/> false, the inspector is read-only.</summary>
        public void SetSelection(SelectedObjectInfo info, bool editable = true, bool canDuplicate = true)
        {
            bool another = !HasSelection || Selection.Id != info.Id;
            HasSelection = true;
            Selection = info;
            UIUtil.SetShown(_nothing, false);
            UIUtil.SetShown(_inspectorBody, true);
            UIUtil.SetShown(_meta, true);
            if (_name.focusController?.focusedElement != _name) _name.SetValueWithoutNotify(info.Name ?? "");
            if (_text.focusController?.focusedElement != _text) _text.SetValueWithoutNotify(info.Text ?? "");
            if (_texture.focusController?.focusedElement != _texture) _texture.SetValueWithoutNotify(info.Texture ?? "");
            if (_mesh.focusController?.focusedElement != _mesh) _mesh.SetValueWithoutNotify(info.Mesh ?? "");
            PositionFields.SetValue(info.Position);
            RotationFields.SetValue(info.Rotation);
            ScaleFields.SetValue(info.Scale);
            _solid.SetValueWithoutNotify(info.Solid);
            _locked.SetValueWithoutNotify(info.Locked);
            _seat.SetValueWithoutNotify(info.Seat);
            _water.SetValueWithoutNotify(info.Water);
            _owner.text = string.IsNullOrEmpty(info.OwnerName) ? "unknown" : info.OwnerName;
            _owner.tooltip = info.OriginDescription ?? "";
            _id.text = "#" + info.Id.ToString(CultureInfo.InvariantCulture);
            SetShape(info.Shape);
            SetMaterial(info.Material);
            ColorPicker.SetColor(info.Color);
            SetInspectorReadOnly(!editable);
            _duplicate.SetEnabled(canDuplicate && BuildAllowed);
            _duplicate.tooltip = canDuplicate ? "Duplicate (Ctrl+D)" : "The creator does not allow copying this selection.";
            Script.SetObject(info.Id, editable);
            RefreshTabs();
            RefreshQuickActions();
            // Picking an object with the Select tool is asking to look at it. Placing selects each new object too, and
            // Move, Rotate and Scale act through the gizmo: those stay on the tools.
            if (another && Tool == BuildTool.Select && Tab == BuildTab.Build) ShowTab(BuildTab.Object);
        }

        /// <summary>Updates only the transform, for live changes while a gizmo is dragged. Fields being typed in are left alone.</summary>
        public void UpdateSelectionTransform(Vector3 position, Vector3 rotation, Vector3 scale)
        {
            if (!HasSelection) return;
            var s = Selection;
            s.Position = position;
            s.Rotation = rotation;
            s.Scale = scale;
            Selection = s;
            PositionFields.SetValue(position);
            RotationFields.SetValue(rotation);
            ScaleFields.SetValue(scale);
        }

        public void ClearSelection()
        {
            HasSelection = false;
            Selection = default;
            UIUtil.SetShown(_nothing, true);
            UIUtil.SetShown(_inspectorBody, false);
            UIUtil.SetShown(_meta, false);
            SetInspectorReadOnly(false);
            Script.SetObject(null, false);
            RefreshTabs();
            RefreshQuickActions();
            if (Tab == BuildTab.Script) ShowTab(BuildTab.Object);
        }

        // ------------------------------------------------------------------ tabs

        /// <summary>The page shown: the build tools, the selected object, or its script.</summary>
        public BuildTab Tab { get; private set; } = BuildTab.Build;

        /// <summary>Raised when the page shown changes.</summary>
        public event Action<BuildTab> TabChanged;

        /// <summary>What the script tab's tooltip says the script is doing (for tests).</summary>
        public string ScriptTabStatus => ScriptButtonText(Script.Status, HasSelection && Selection.Scripted);

        /// <summary>Shows a page and scrolls it to the top. The script page needs a selection.</summary>
        public void ShowTab(BuildTab tab)
        {
            if (tab == BuildTab.Script && !HasSelection) tab = BuildTab.Object;
            bool changed = tab != Tab;
            Tab = tab;
            UIUtil.SetShown(_pageBuild, tab == BuildTab.Build);
            UIUtil.SetShown(_pageObject, tab == BuildTab.Object);
            UIUtil.SetShown(_pageScript, tab == BuildTab.Script);
            UIUtil.SetClass(_tabBuild, "tv-segment--active", tab == BuildTab.Build);
            UIUtil.SetClass(_tabObject, "tv-segment--active", tab == BuildTab.Object);
            UIUtil.SetClass(_tabScript, "tv-segment--active", tab == BuildTab.Script);
            var scroll = (ScrollView)_tools;
            scroll.scrollOffset = Vector2.zero;
            if (changed) TabChanged?.Invoke(tab);
        }

        /// <summary>What the script's state is called: the script tab's tooltip.</summary>
        public static string ScriptButtonText(ScriptEditorStatus status, bool scripted)
        {
            switch (status)
            {
                case ScriptEditorStatus.Running: return "Script running";
                case ScriptEditorStatus.Failed: return "Script error";
                case ScriptEditorStatus.Disabled: return "Script off";
                case ScriptEditorStatus.NoScript: return "Add script";
                case ScriptEditorStatus.NotAllowed: return scripted ? "Scripted" : "No script";
                default: return "Script";
            }
        }

        void RefreshTabs()
        {
            if (_tabScript == null) return;
            bool selected = HasSelection && BuildAllowed;
            _tabScript.SetEnabled(selected);
            var status = Script.Status;
            string dot = status switch
            {
                ScriptEditorStatus.Running => "running",
                ScriptEditorStatus.Failed => "failed",
                ScriptEditorStatus.Loading or ScriptEditorStatus.Saving or ScriptEditorStatus.Removing => "connecting",
                _ => "stopped",
            };
            foreach (var d in new[] { "running", "failed", "connecting", "stopped" })
                UIUtil.SetClass(_tabScriptDot, "tv-dot--" + d, d == dot);
            bool hasScript = selected && status != ScriptEditorStatus.NoScript
                && !(status == ScriptEditorStatus.NotAllowed && !Selection.Scripted);
            UIUtil.SetShown(_tabScriptDot, hasScript);
            _tabScript.tooltip = selected ? ScriptTabStatus : "Select an object to see its script";
        }

        /// <summary>
        /// Whether the Script tab puts the caret in the code. True on a desktop, where typing can start at once;
        /// false on a touchscreen, where the caret would bring up the on-screen keyboard over most of the page
        /// when you only want to read the script (a tap in the code still brings it up). Set by UIRoot from the
        /// input mode.
        /// </summary>
        public bool CaretOnScriptTab { get; set; } = true;

        const string NothingClick = "Nothing selected. Use the Select tool and click an object.";
        const string NothingTap = "Nothing selected. Use the Select tool and tap an object.";

        /// <summary>Hints say "tap" rather than "click": set on a touchscreen.</summary>
        public bool TouchWording
        {
            get => _nothing.text == NothingTap;
            set => _nothing.text = value ? NothingTap : NothingClick;
        }

        /// <summary>Shows the selected object's script (the Script tab), with the caret in it on a desktop.</summary>
        public void ShowScriptEditor()
        {
            if (!HasSelection) return;
            ShowTab(BuildTab.Script);
            if (CaretOnScriptTab) Script.FocusCode();
        }

        /// <summary>Shows the selected object's properties (the Object tab).</summary>
        public void ShowProperties() => ShowTab(BuildTab.Object);

        /// <summary>The scroll position (pixels from the top of the body) that would put the element at the top, or null before layout.</summary>
        internal float? ScrollOffsetFor(VisualElement element)
        {
            var scroll = (ScrollView)_tools;
            if (element == null) return null;
            float y = element.worldBound.y - scroll.contentContainer.worldBound.y;
            if (float.IsNaN(y)) return null;
            return Mathf.Max(0f, y - 4f);
        }

        static Button LinkButton(string text, string tooltip)
        {
            var b = new Button { tooltip = tooltip };
            b.AddToClassList("tv-inspector__action");
            var l = new Label(text);
            l.AddToClassList("tv-inspector__action-label");
            b.Add(l);
            return b;
        }

        /// <summary>
        /// Shows the Link button when two or more objects are picked and can be linked, and the Unlink button when
        /// the selection is one group. <paramref name="count"/> is the number of objects selected, a group counted by its members.
        /// </summary>
        public void SetLinkState(int count, bool isGroup, bool canLink)
        {
            LinkShown = count >= 2 && !isGroup && canLink;
            UnlinkShown = isGroup;
            UIUtil.SetShown(_link, LinkShown);
            UIUtil.SetShown(_unlink, UnlinkShown);
        }

        public bool LinkShown { get; private set; }
        public bool UnlinkShown { get; private set; }

        /// <summary>Marks the inspector fields read-only (for an object the user may not edit).</summary>
        public void SetInspectorReadOnly(bool readOnly)
        {
            IsInspectorReadOnly = readOnly;
            RefreshQuickActions();
            _name.isReadOnly = readOnly;
            _name.focusable = !readOnly;
            UIUtil.SetClass(_name, "tv-field--readonly", readOnly);
            _text.isReadOnly = readOnly;
            _text.focusable = !readOnly;
            UIUtil.SetClass(_text, "tv-field--readonly", readOnly);
            _texture.isReadOnly = readOnly;
            _texture.focusable = !readOnly;
            UIUtil.SetClass(_texture, "tv-field--readonly", readOnly);
            _mesh.isReadOnly = readOnly;
            _mesh.focusable = !readOnly;
            UIUtil.SetClass(_mesh, "tv-field--readonly", readOnly);
            PositionFields.SetReadOnly(readOnly);
            RotationFields.SetReadOnly(readOnly);
            ScaleFields.SetReadOnly(readOnly);
            _solid.SetEnabled(!readOnly);
            _locked.SetEnabled(!readOnly);
            _seat.SetEnabled(!readOnly);
            _water.SetEnabled(!readOnly);
            _delete.SetEnabled(!readOnly);
            UIUtil.SetShown(_readOnlyNote, readOnly && HasSelection);
        }

        /// <summary>Applies a typed name as committing the field would.</summary>
        public void CommitName(string text)
        {
            if (!HasSelection || IsInspectorReadOnly) return;
            string n = (text ?? "").Trim();
            if (n.Length > Validation.MaxObjectNameLength) n = n.Substring(0, Validation.MaxObjectNameLength);
            _name.SetValueWithoutNotify(n);
            if (n == (Selection.Name ?? "")) return;
            var s = Selection;
            s.Name = n;
            Selection = s;
            NameChanged?.Invoke(n);
        }

        /// <summary>Longest floating text, in characters; the glue sets it from the server's limits. Default 100.</summary>
        public int MaxFloatingTextLength
        {
            get => _maxTextLength;
            set
            {
                _maxTextLength = value > 0 ? value : DefaultMaxFloatingTextLength;
                _text.maxLength = _maxTextLength;
                _text.tooltip = $"Floating text, at most {_maxTextLength} characters";
            }
        }

        /// <summary>Applies typed floating text as committing the field would. Cut to the limit; ends trimmed.</summary>
        public void CommitFloatingText(string text)
        {
            if (!HasSelection || IsInspectorReadOnly) return;
            string t = (text ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (t.Length > _maxTextLength) t = t.Substring(0, _maxTextLength).TrimEnd();
            _text.SetValueWithoutNotify(t);
            if (t == (Selection.Text ?? "")) return;
            var s = Selection;
            s.Text = t;
            Selection = s;
            FloatingTextChanged?.Invoke(t);
        }

        /// <summary>Commits the picture name typed in the inspector (empty for none). Only a change is raised.</summary>
        public void CommitTexture(string text)
        {
            if (!HasSelection || IsInspectorReadOnly) return;
            string t = (text ?? "").Trim();
            if (t.Length > Validation.MaxPictureNameLength) t = t.Substring(0, Validation.MaxPictureNameLength);
            _texture.SetValueWithoutNotify(t);
            if (t == (Selection.Texture ?? "")) return;
            var s = Selection;
            s.Texture = t;
            Selection = s;
            TextureChanged?.Invoke(t);
        }

        /// <summary>Commits the mesh name typed in the inspector (empty for the primitive shape). Only a change is raised.</summary>
        public void CommitMesh(string text)
        {
            if (!HasSelection || IsInspectorReadOnly) return;
            string t = (text ?? "").Trim();
            if (t.Length > Validation.MaxPictureNameLength) t = t.Substring(0, Validation.MaxPictureNameLength);
            _mesh.SetValueWithoutNotify(t);
            if (t == (Selection.Mesh ?? "")) return;
            var s = Selection;
            s.Mesh = t;
            Selection = s;
            MeshChanged?.Invoke(t);
        }

        bool _filePickerMode;

        /// <summary>
        /// On a phone there is no path to type: a Choose... button and the chosen file's name replace the path field.
        /// Upload then sends the path given to <see cref="SetChosenFile"/>.
        /// </summary>
        public void SetFilePickerMode(bool on)
        {
            _filePickerMode = on;
            _uploadPath.style.display = on ? DisplayStyle.None : DisplayStyle.Flex;
            _uploadChoose.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            _uploadChosen.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            if (!on) SetChosenFile(null, null);
        }

        /// <summary>Whether Choose... replaces the path field.</summary>
        public bool FilePickerMode => _filePickerMode;

        /// <summary>Shows the file that Upload will send: <paramref name="path"/> goes to the glue, <paramref name="displayName"/> is shown. Null clears.</summary>
        public void SetChosenFile(string path, string displayName)
        {
            _chosenPath = path ?? "";
            _uploadChosen.text = string.IsNullOrEmpty(path) ? "No file chosen" : displayName ?? "";
        }

        /// <summary>The file Upload will send in file-picker mode; empty if none.</summary>
        public string ChosenPath => _chosenPath;

        /// <summary>Shows the outcome of an upload under the Pictures section. An error is shown in red.</summary>
        public void SetUploadStatus(string text, bool error = false)
        {
            _uploadStatus.text = text ?? "";
            UIUtil.SetClass(_uploadStatus, "tv-error-text", error);
        }

        /// <summary>The text shown under the Pictures section.</summary>
        public string UploadStatus => _uploadStatus.text;

        /// <summary>Disables the upload controls while a picture is being sent.</summary>
        public void SetUploadBusy(bool busy)
        {
            _uploadButton.SetEnabled(!busy);
            _uploadPath.SetEnabled(!busy);
            _uploadChoose.SetEnabled(!busy);
            _uploadName.SetEnabled(!busy);
        }

        internal Button ShapeButton(ShapeKind s) => _shapeButtons[s];
        internal Button ToolButton(BuildTool t) => _toolButtons[t];
        internal Button MaterialButton(MaterialKind m) => _materialButtons[m];
        internal Button UndoButton => _undo;
        internal Button RedoButton => _redo;
        internal Button CloseButton => _close;
        internal Button DuplicateButton => _duplicate;
        internal Button DeleteButton => _delete;
        internal Button MultiButton => _multi;
        internal Button QuickDuplicateButton => _quickDuplicate;
        internal Button QuickDeleteButton => _quickDelete;
        internal Button LinkButtonElement => _link;
        internal Button UnlinkButtonElement => _unlink;
        internal Toggle SnapToggle => _snap;
        internal TextField SnapStepField => _snapStep;
        internal TextField NameField => _name;
        internal TextField FloatingTextField => _text;
        internal Toggle SolidToggle => _solid;
        internal Toggle LockedToggle => _locked;
        internal Toggle SeatToggle => _seat;
        internal Toggle WaterToggle => _water;
        internal string OwnerText => _owner.text;
        internal string IdText => _id.text;
        internal bool NothingSelectedShown => UIUtil.IsShown(_nothing);
        internal Button BuildTabButton => _tabBuild;
        internal Button ObjectTabButton => _tabObject;
        internal Button ScriptTabButton => _tabScript;
        internal VisualElement ScriptTabDot => _tabScriptDot;
        internal ScrollView Body => (ScrollView)_tools;

        static Button IconButton(IconKind icon, string label, string cls)
        {
            var b = new Button();
            b.AddToClassList(cls);
            b.Add(new Icon(icon));
            if (label != null)
            {
                var l = UIUtil.Label(label, cls + "__label");
                l.pickingMode = PickingMode.Ignore;
                b.Add(l);
                b.tooltip = label;
            }
            return b;
        }

        static string Title(string enumName) => enumName;
    }
}
