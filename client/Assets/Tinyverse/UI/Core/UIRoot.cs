using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// Owns the whole UI: one <see cref="UIDocument"/> with a runtime copy of the PanelSettings asset,
    /// the front-end screens (Connect, Host), the in-world HUD and the overlays (menu, settings,
    /// confirmation, toasts). Create it once with <see cref="Create"/>.
    /// </summary>
    public sealed class UIRoot : MonoBehaviour
    {
        /// <summary>The layout is designed at this size; it scales with the window from there.</summary>
        public static readonly Vector2 ReferenceResolution = new Vector2(1440, 810);
        /// <summary>0 matches width, 1 matches height; 0.5 blends them on a log scale (like uGUI's CanvasScaler).</summary>
        public const float MatchWidthOrHeight = 0.5f;
        public const int SortingOrder = 100;
        /// <summary>Unity's built-in runtime font, present in every player build.</summary>
        public const string BuiltinFontName = "LegacyRuntime.ttf";

        UIDocument _document;
        PanelSettings _panelSettings;
        VisualElement _root;
        VisualElement _screenLayer;
        VisualElement _hudLayer;
        VisualElement _overlayLayer;
        float _uiScale = 1f;
        Vector2Int _lastScreen;
        bool _textFocused;
        int _textFocusLostFrame = -10;
        float _textFocusLostTime = -10f;
        const float BackAfterKeyboardSeconds = 0.35f;
        bool _settingsFromMenu;
        bool _buildMode;
        bool _modalOpen;
        UIInputMode _inputMode = UIInputMode.Desktop;
        float _scale = 1f;
        SafeInsets _insets;
        VisualElement _lifted;
        float _lift;
        float _liftRight;
        VisualElement _fitted;

        /// <summary>
        /// The class of a tall element around a text field (the code editor). With the on-screen keyboard up in a
        /// sheet, its height is capped to the room the sheet has left above the keyboard, so all of it shows there
        /// and its own scrolling keeps the line being typed in view; it gets its height back when the keyboard goes.
        /// </summary>
        public const string KeyboardFitClass = "tv-keyboard-fit";
        float _lastDpi;
        Rect _lastSafe;
        bool _lastDensity;
        Vector4? _lastSafeOverride;

        public UIDocument Document => _document;
        public PanelSettings PanelSettings => _panelSettings;
        /// <summary>The document's root element (class <c>tv-root</c>).</summary>
        public VisualElement RootElement => _root;

        public UIScreen Screen { get; private set; } = UIScreen.None;

        public ConnectScreen Connect { get; private set; }
        public HostScreen Host { get; private set; }
        public Hud Hud { get; private set; }
        public StatusBar StatusBar => Hud.StatusBar;
        public ChatPanel Chat => Hud.Chat;
        public PeopleList People => Hud.People;
        public BuildPanel Build => Hud.Build;
        public HintLine Hint => Hud.Hint;
        public ViewCube ViewCube => Hud.ViewCube;
        public MenuPanel Menu { get; private set; }
        public SettingsPanel Settings { get; private set; }
        public ConfirmDialog Confirm { get; private set; }
        public Toasts Toasts { get; private set; }

        /// <summary>When true (default) UIRoot reads Escape, Enter, B, P and 1-5 from the keyboard itself.</summary>
        public bool HotkeysEnabled { get; set; } = true;

        /// <summary>True while an editable text field has keyboard focus. Movement keys should be ignored.</summary>
        public bool IsTextInputFocused => _textFocused;

        /// <summary>Raised when <see cref="IsTextInputFocused"/> changes.</summary>
        public event Action<bool> TextInputFocusChanged;

        /// <summary>True while the menu, settings or a confirmation is open in-world (release the cursor, pause input).</summary>
        public bool IsModalOpen => _modalOpen;
        public event Action<bool> ModalOpenChanged;

        /// <summary>The build button or the B key. The glue decides and calls <see cref="SetBuildMode"/>.</summary>
        public event Action BuildModeToggled;

        public bool IsBuildMode => _buildMode;

        public event Action<UIScreen> ScreenChanged;

        /// <summary>
        /// Keyboard and mouse, or a finger (SPEC_ANDROID 4.1). The glue sets it from the last input used;
        /// the UI only follows it: the root carries <c>tv-touch</c> or <c>tv-desktop</c>, touchscreen mode
        /// has 48 dp targets and the shortcut row, and hover-only feedback is skipped.
        /// </summary>
        public UIInputMode InputMode
        {
            get => _inputMode;
            set
            {
                if (_inputMode == value) return;
                _inputMode = value;
                ApplyInputModeClasses();
                InputModeChanged?.Invoke(value);
            }
        }

        public bool IsTouchscreen => _inputMode == UIInputMode.Touchscreen;

        /// <summary>Raised when <see cref="InputMode"/> changes.</summary>
        public event Action<UIInputMode> InputModeChanged;

        /// <summary>The panel scale in use: points to pixels.</summary>
        public float Scale => _scale;

        /// <summary>True when the UI is scaled by screen density (a phone), not by window size.</summary>
        public bool UsesDensityScale { get; private set; }

        /// <summary>Screen pixels per dp (the density scale, without the UI-scale setting); 0 when density scaling is not in use.</summary>
        public float DpScale => UIDensity.DpScale(UIDensity.DensityEnabled, UIDensity.CurrentDpi);

        /// <summary>The safe-area insets the layers keep to, in UI points.</summary>
        public SafeInsets Insets => _insets;

        /// <summary>The side panels: they become one-at-a-time sheets on a small screen.</summary>
        public SheetManager Sheets { get; private set; }

        /// <summary>True when panels are laid out as side sheets (the screen is under 600 dp tall).</summary>
        public bool IsSheetLayout => Sheets.SheetMode;

        /// <summary>The inventory button of the shortcut row. The inventory panel is made by the glue and listens to this.</summary>
        public event Action InventoryRequested;

        /// <summary>
        /// How many pixels of the screen's bottom the on-screen keyboard covers; 0 when none. The default
        /// reads <c>TouchScreenKeyboard</c> (always 0 where there is no such keyboard); tests replace it.
        /// </summary>
        public Func<float> KeyboardCoverProvider { get; set; } = DefaultKeyboardCover;

        /// <summary>
        /// How many pixels at the screen's right edge a system bar covers while the on-screen keyboard is up
        /// (Android shows its navigation column beside the keyboard in landscape); 0 when none. Read only while
        /// the keyboard covers something. The glue sets it on Android; tests replace it.
        /// </summary>
        public Func<float> KeyboardRightInsetProvider { get; set; }

        static float DefaultKeyboardCover()
        {
            if (!TouchScreenKeyboard.isSupported || !TouchScreenKeyboard.visible) return 0f;
            return Mathf.Max(0f, TouchScreenKeyboard.area.height);
        }

        /// <summary>True when the mouse pointer is over interactive UI; 3D camera and build tools should ignore it.</summary>
        public bool IsPointerOverUI
        {
            get
            {
                var mouse = Mouse.current;
                return mouse != null && IsPointerOverUIAt(mouse.position.ReadValue());
            }
        }

        /// <summary>Creates the UI under a new GameObject (optionally parented) and shows the Connect screen.</summary>
        public static UIRoot Create(Transform parent = null)
        {
            var go = new GameObject("Tinyverse UI");
            go.SetActive(false);
            if (parent != null) go.transform.SetParent(parent, false);

            // A runtime copy of the asset: keeps its shader references, and changing the scale never
            // dirties the asset itself.
            var settings = Instantiate(UIResources.Load<PanelSettings>(UIResources.PanelSettingsAsset));
            settings.name = "Tinyverse PanelSettings (runtime)";
            settings.themeStyleSheet = UIResources.Load<ThemeStyleSheet>(UIResources.Theme);
            // The scale is set by ApplyScale: by screen density on a phone, by window size on a desktop.
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            settings.scale = 1f;
            settings.sortingOrder = SortingOrder;
            settings.clearColor = false;

            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            var ui = go.AddComponent<UIRoot>();
            ui._document = doc;
            ui._panelSettings = settings;
            go.SetActive(true);
            ui.Construct();
            return ui;
        }

        void Construct()
        {
            _root = _document.rootVisualElement;
            _root.AddToClassList("tv-root");
            _root.pickingMode = PickingMode.Ignore;
            // The runtime theme supplies no font of its own; use the one Unity ships in every player's
            // built-in resources, so text renders without importing or downloading anything.
            var font = Resources.GetBuiltinResource<Font>(BuiltinFontName);
            if (font != null) _root.style.unityFontDefinition = FontDefinition.FromFont(font);
            _root.RegisterCallback<AttachToPanelEvent>(_ => ApplyPanelClasses());

            _screenLayer = Layer("tv-screen-layer");
            var hudLayer = _hudLayer = Layer("tv-hud-layer");
            var overlay = _overlayLayer = UIResources.Clone(UIResources.Overlay);
            overlay.pickingMode = PickingMode.Ignore;

            Confirm = new ConfirmDialog(UIUtil.Require<VisualElement>(overlay, "confirmDialog"));
            Menu = new MenuPanel(UIUtil.Require<VisualElement>(overlay, "menuPanel"));
            Settings = new SettingsPanel(UIUtil.Require<VisualElement>(overlay, "settingsPanel"));
            Toasts = new Toasts(UIUtil.Require<VisualElement>(overlay, "toasts"));
            foreach (var scrim in overlay.Query(className: "tv-scrim").ToList())
            {
                scrim.RegisterCallback<PointerDownEvent>(e => { if (e.target == scrim) HandleEscape(); });
                // The overlay layer keeps inside the safe area; the dimming reaches past it to the screen's edges.
                var bleed = new VisualElement { name = scrim.name + "Bleed" };
                bleed.AddToClassList("tv-scrim__bleed");
                bleed.RegisterCallback<PointerDownEvent>(e => { if (e.target == bleed) HandleEscape(); });
                scrim.Insert(0, bleed);
                _scrimBleeds.Add(bleed);
            }

            Connect = new ConnectScreen(UIResources.Clone(UIResources.Connect));
            Host = new HostScreen(UIResources.Clone(UIResources.Host));
            Hud = new Hud(UIResources.Clone(UIResources.Hud), UIResources.Clone(UIResources.Build), Confirm);
            _screenLayer.Add(Connect.Root);
            _screenLayer.Add(Host.Root);
            hudLayer.Add(Hud.Root);
            _root.Add(_screenLayer);
            _root.Add(hudLayer);
            _root.Add(overlay);

            Sheets = new SheetManager(CloseSheet);
            Sheets.Register(Hud.People);
            Sheets.Register(Hud.Build, Hud.BuildSlot);
            Sheets.Changed += RefreshSheetClasses;

            Wire();
            _root.RegisterCallback<FocusInEvent>(e => RefreshTextFocus(e.target as Focusable, true), TrickleDown.TrickleDown);
            _root.RegisterCallback<FocusOutEvent>(e => RefreshTextFocus(e.relatedTarget, true), TrickleDown.TrickleDown);
            // Nothing in the HUD keeps focus after a click, so Space and WASD never "press" a HUD button.
            Hud.Root.RegisterCallback<PointerUpEvent>(_ => Hud.Root.schedule.Execute(BlurNonText), TrickleDown.TrickleDown);

            SetBuildMode(false);
            ApplyInputModeClasses();
            ApplyScale(true);
            ShowScreen(UIScreen.Connect);
        }

        static VisualElement Layer(string cls)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.AddToClassList("tv-layer");
            e.AddToClassList(cls);
            return e;
        }

        void Wire()
        {
            Connect.SettingsRequested += () => OpenSettings();
            Menu.SettingsRequested += () => OpenSettings();
            Menu.VisibilityChanged += _ => RefreshModal();
            Settings.VisibilityChanged += _ => RefreshModal();
            Confirm.VisibilityChanged += _ => RefreshModal();
            Settings.Closed += () =>
            {
                if (_settingsFromMenu && Screen == UIScreen.Hud) Menu.Show();
                _settingsFromMenu = false;
            };
            Settings.SettingsChanged += s => UIScale = s.UIScale;
            StatusBar.MenuClicked += () => { if (Menu.IsVisible) Menu.Hide(); else OpenMenu(); };
            StatusBar.PeopleClicked += TogglePeople;
            StatusBar.BuildClicked += () => BuildModeToggled?.Invoke();
            Build.CloseRequested += () => BuildModeToggled?.Invoke();
            Hud.Shortcuts.Pressed += OnShortcut;
            People.VisibilityChanged += v => Hud.Shortcuts.SetActive(Shortcut.People, v);
            Build.VisibilityChanged += v => Hud.Shortcuts.SetActive(Shortcut.Build, v);
            Menu.VisibilityChanged += v => Hud.Shortcuts.SetActive(Shortcut.Menu, v);
            Chat.InputOpenChanged += v => Hud.Shortcuts.SetActive(Shortcut.Chat, v);
        }

        /// <summary>Marks the inventory button of the shortcut row; the inventory panel calls this when it opens or closes.</summary>
        public void SetInventoryOpen(bool open) => Hud.Shortcuts.SetActive(Shortcut.Inventory, open);

        /// <summary>A shortcut-row button: does what the key does (Enter, P, B, I, Esc).</summary>
        void OnShortcut(Shortcut s)
        {
            if (Screen != UIScreen.Hud) return;
            switch (s)
            {
                case Shortcut.Chat: if (Chat.IsInputOpen) Chat.CloseInput(); else OpenChat(); break;
                case Shortcut.People: TogglePeople(); break;
                case Shortcut.Build: BuildModeToggled?.Invoke(); break;
                case Shortcut.Inventory: InventoryRequested?.Invoke(); break;
                case Shortcut.Menu: if (Menu.IsVisible) Menu.Hide(); else OpenMenu(); break;
            }
        }

        /// <summary>Closes a sheet another one replaces. Build mode closes as its X does, so the session turns it off.</summary>
        void CloseSheet(UIPanel panel)
        {
            if (panel == Build)
            {
                BuildModeToggled?.Invoke();
                if (Build.IsVisible) SetBuildMode(false);
            }
            else panel.Hide();
        }

        static readonly string[] CompensationClasses = { "tv-touch-s75", "tv-touch-s80", "tv-touch-s85", "tv-touch-s90", "tv-touch-s95" };

        /// <summary>In touchscreen mode below UI scale 1 puts the class that keeps touch targets at 48 dp (Theme.uss).</summary>
        void ApplyTouchCompensation()
        {
            if (_root == null) return;
            string want = _inputMode == UIInputMode.Touchscreen ? UIDensity.TouchCompensationClass(_uiScale) : null;
            foreach (var c in CompensationClasses) UIUtil.SetClass(_root, c, c == want);
            ApplyPanelClasses();
        }

        /// <summary>
        /// Unity opens a drop-down's list on the panel's top element, outside <c>.tv-root</c>. That element gets the
        /// class <c>tv-top</c>, the font and the touch classes, so the list is styled as the rest (Theme.uss).
        /// </summary>
        void ApplyPanelClasses()
        {
            var top = _root?.panel?.visualTree;
            if (top == null) return;
            top.AddToClassList("tv-top");
            if (top.style.unityFontDefinition != _root.style.unityFontDefinition) top.style.unityFontDefinition = _root.style.unityFontDefinition;
            UIUtil.SetClass(top, "tv-touch", _inputMode == UIInputMode.Touchscreen);
            foreach (var c in CompensationClasses) UIUtil.SetClass(top, c, _root.ClassListContains(c));
        }

        void ApplyInputModeClasses()
        {
            if (_root == null) return;
            UIUtil.SetClass(_root, "tv-touch", _inputMode == UIInputMode.Touchscreen);
            UIUtil.SetClass(_root, "tv-desktop", _inputMode == UIInputMode.Desktop);
            ApplyTouchCompensation();
            Hud?.Hint.SetSuppressed(_inputMode == UIInputMode.Touchscreen);
            var build = Hud?.Build;
            if (build != null)
            {
                build.CaretOnScriptTab = _inputMode != UIInputMode.Touchscreen;
                build.TouchWording = _inputMode == UIInputMode.Touchscreen;
            }
            if (Connect != null) Connect.TouchWording = _inputMode == UIInputMode.Touchscreen;
        }

        void RefreshSheetClasses()
        {
            if (_root == null) return;
            UIUtil.SetClass(_root, "tv-sheets", Sheets.SheetMode);
            Connect?.SetCompact(Sheets.SheetMode);
            UIUtil.SetClass(_root, "tv-sheet-open", Sheets.SheetMode && Sheets.AnyOpen);
        }

        /// <summary>Switches between Connect, Host and the in-world HUD. Overlays close; toasts stay.</summary>
        public void ShowScreen(UIScreen screen)
        {
            _root.focusController?.focusedElement?.Blur();
            Menu.Hide();
            Settings.Hide();
            Confirm.Cancel();
            People.Actions.Close();
            if (screen != UIScreen.Hud && Chat.IsInputOpen) Chat.CloseInput();
            Connect.SetVisible(screen == UIScreen.Connect);
            Host.SetVisible(screen == UIScreen.Host);
            Hud.SetVisible(screen == UIScreen.Hud);
            UIUtil.SetClass(_screenLayer, "tv-screen-layer--active", screen == UIScreen.Connect || screen == UIScreen.Host);
            bool changed = Screen != screen;
            Screen = screen;
            RefreshModal();
            RefreshTextFocus();
            if (changed) ScreenChanged?.Invoke(screen);
        }

        /// <summary>Shows or hides the build panel and highlights the status-bar button.</summary>
        public void SetBuildMode(bool active)
        {
            _buildMode = active;
            Build.SetVisible(active);
            StatusBar.SetBuildActive(active);
        }

        public void OpenChat(ChatChannel? channel = null)
        {
            if (Screen != UIScreen.Hud) return;
            Chat.OpenInput(channel);
        }

        public void TogglePeople()
        {
            if (Screen != UIScreen.Hud) return;
            People.Toggle();
        }

        public void OpenMenu()
        {
            if (Screen != UIScreen.Hud) return;
            if (Chat.IsInputOpen) Chat.CloseInput();
            Settings.Hide();
            Menu.Show();
        }

        public void CloseMenu() => Menu.Hide();

        /// <summary>Opens settings; from the menu it returns to the menu when closed.</summary>
        public void OpenSettings()
        {
            _settingsFromMenu = Menu.IsVisible;
            Menu.Hide();
            Settings.Show();
        }

        /// <summary>
        /// Escape: leave the focused text field, else close the topmost panel, else (in-world) open the menu.
        /// Returns what it did, for tests and logging.
        /// </summary>
        public string HandleEscape()
        {
            // Android Back with the chat keyboard up hides the keyboard and also arrives as Escape, possibly after the
            // field has already lost focus: an open chat input takes the press, so it never opens the menu.
            if (!_textFocused && Chat.IsInputOpen && Screen == UIScreen.Hud)
            {
                Chat.CloseInput();
                return "blur";
            }
            if (_textFocused)
            {
                if (Chat.IsInputOpen) Chat.CloseInput();
                else _root.focusController?.focusedElement?.Blur();
                RefreshTextFocus();
                return "blur";
            }
            if (Confirm.IsVisible) { Confirm.Cancel(); return "confirm"; }
            if (Settings.IsVisible) { Settings.Close(); return "settings"; }
            if (People.Actions.IsOpen) { People.Actions.Close(); return "actions"; }
            switch (Screen)
            {
                case UIScreen.Hud:
                    if (Menu.IsVisible) { Menu.Hide(); return "menu"; }
                    if (People.IsVisible) { People.Hide(); return "people"; }
                    // Build mode closes as its X button does (the session turns it off), before the menu opens.
                    if (_buildMode) { BuildModeToggled?.Invoke(); return "build"; }
                    OpenMenu();
                    return "open-menu";
                case UIScreen.Host:
                    if (Host.State == HostState.Running) { Host.RequestJoin(); return "host-join"; }
                    Host.RequestBack();
                    return "host-back";
                case UIScreen.Connect:
                    if (Connect.IsBusy) { Connect.RequestCancel(); return "cancel"; }
                    return "none";
            }
            return "none";
        }

        /// <summary>
        /// Handles one hotkey as if pressed. Returns true if the UI used it. UIRoot calls this itself
        /// from the keyboard when <see cref="HotkeysEnabled"/>; the glue may call it instead.
        /// </summary>
        public bool HandleKey(Key key)
        {
            if (key == Key.Escape)
            {
                HandleEscape();
                return true;
            }
            if (_textFocused || Screen != UIScreen.Hud || _modalOpen) return false;
            switch (key)
            {
                case Key.Enter:
                case Key.NumpadEnter:
                    OpenChat();
                    return true;
                case Key.B:
                    BuildModeToggled?.Invoke();
                    return true;
                case Key.P:
                    TogglePeople();
                    return true;
                case Key.Digit1: case Key.Digit2: case Key.Digit3: case Key.Digit4: case Key.Digit5:
                    if (!_buildMode) return false;
                    Build.ChooseTool((BuildTool)(key - Key.Digit1));
                    return true;
            }
            return false;
        }

        /// <summary>True when <paramref name="screenPosition"/> (pixels, origin bottom-left, as the Input System reports) is over interactive UI.</summary>
        public bool IsPointerOverUIAt(Vector2 screenPosition)
        {
            var panel = _root?.panel;
            if (panel == null) return false;
            var flipped = new Vector2(screenPosition.x, UnityEngine.Screen.height - screenPosition.y);
            var picked = panel.Pick(RuntimePanelUtils.ScreenToPanel(panel, flipped));
            return picked != null && picked != _root && picked.pickingMode == PickingMode.Position;
        }

        /// <summary>Extra UI scale on top of the reference-resolution scale, 0.75 to 1.5.</summary>
        public float UIScale
        {
            get => _uiScale;
            set
            {
                float v = Mathf.Clamp(value <= 0f ? 1f : value, SettingsPanel.MinUIScale, SettingsPanel.MaxUIScale);
                if (Mathf.Approximately(v, _uiScale)) return;
                _uiScale = v;
                ApplyScale(true);
            }
        }

        /// <summary>The panel scale for a window size: reference-resolution matching times the user's UI scale.</summary>
        public static float ComputeScale(int width, int height, float uiScale)
        {
            if (width <= 0 || height <= 0) return uiScale;
            float logW = Mathf.Log(width / ReferenceResolution.x, 2f);
            float logH = Mathf.Log(height / ReferenceResolution.y, 2f);
            float s = Mathf.Pow(2f, Mathf.Lerp(logW, logH, MatchWidthOrHeight));
            return s * uiScale;
        }

        void ApplyScale(bool force)
        {
            var size = new Vector2Int(UnityEngine.Screen.width, UnityEngine.Screen.height);
            float dpi = UIDensity.CurrentDpi;
            bool density = UIDensity.DensityEnabled;
            Vector4? safeOverride = UIDensity.SafeAreaOverride;
            Rect safe = safeOverride.HasValue ? default : UnityEngine.Screen.safeArea;
            if (!force && size == _lastScreen && dpi == _lastDpi && density == _lastDensity && safeOverride == _lastSafeOverride && safe == _lastSafe) return;
            _lastScreen = size;
            _lastDpi = dpi;
            _lastSafe = safe;
            _lastSafeOverride = safeOverride;
            _lastDensity = density;
            UsesDensityScale = density && dpi > 0f;
            _scale = UIDensity.ComputeScale(size.x, size.y, dpi, _uiScale, density);
            ApplyTouchCompensation();
            _panelSettings.scale = _scale;
            Hud?.Touch.SetDpPoints(UsesDensityScale ? UIDensity.DensityScale(dpi) / _scale : 0f);
            _insets = safeOverride.HasValue
                ? UIDensity.InsetsFromMargins(safeOverride.Value, _scale)
                : UIDensity.Insets(safe, size.x, size.y, _scale);
            ApplyInsets();
            Sheets.SetSheetMode(UIDensity.UseSheets(density, size.y, dpi));
            RefreshSheetClasses();
        }



        readonly List<VisualElement> _scrimBleeds = new List<VisualElement>();

        /// <summary>The HUD, the overlays and the front-end screens keep inside the safe area.</summary>
        void ApplyInsets()
        {
            var i = _insets;
            foreach (var bleed in _scrimBleeds)
            {
                bleed.style.left = -i.Left;
                bleed.style.top = -i.Top;
                bleed.style.right = -i.Right;
                bleed.style.bottom = -i.Bottom;
            }
            foreach (var layer in new[] { _hudLayer, _overlayLayer })
            {
                layer.style.left = i.Left;
                layer.style.top = i.Top;
                layer.style.right = i.Right;
                layer.style.bottom = i.Bottom;
            }
            _screenLayer.style.paddingLeft = i.Left;
            _screenLayer.style.paddingTop = i.Top;
            _screenLayer.style.paddingRight = i.Right;
            _screenLayer.style.paddingBottom = i.Bottom;
        }

        /// <summary>
        /// While the on-screen keyboard is up and a text field has focus, moves the panel holding the
        /// field so the field clears the keyboard: a sheet shrinks from the bottom, anything else slides up.
        /// A no-op without a keyboard.
        /// </summary>
        void UpdateKeyboardAvoidance()
        {
            float covered = KeyboardCoverProvider != null ? KeyboardCoverProvider() : 0f;
            VisualElement target = null;
            VisualElement field = null;
            if (covered > 0f && _textFocused)
            {
                field = _root.focusController?.focusedElement as VisualElement;
                target = field != null ? PanelOf(field) : null;
            }
            if (target != _lifted)
            {
                ResetLift();
                _lifted = target;
                // Remember where the sheet was scrolled before the keyboard came, to put it back when it goes.
                if (target != null && field != null && Sheets.SheetMode && target.ClassListContains(SheetManager.SheetClass))
                {
                    _restoreScroll = SheetScrollOf(field);
                    _restoreOffset = _restoreScroll != null ? _restoreScroll.scrollOffset : Vector2.zero;
                }
            }
            if (target == null || field == null) return;

            float keyboardTop = UIDensity.KeyboardTop(UnityEngine.Screen.height, covered, _scale);
            if (Sheets.SheetMode && target.ClassListContains(SheetManager.SheetClass))
            {
                // The sheet ends above the keyboard; its content scrolls, to the field once the sheet has its new size.
                float bottom = covered / _scale;
                bool shrunk = !Mathf.Approximately(bottom, _lift);
                _lift = bottom;
                target.style.bottom = _lift;
                // A bar beside the keyboard covers the sheet's right edge: the sheet ends left of it. The layer
                // already keeps clear of the safe area, so only the part of the bar beyond that counts.
                float barPx = KeyboardRightInsetProvider != null ? KeyboardRightInsetProvider() : 0f;
                float right = Mathf.Max(0f, barPx / _scale - _insets.Right);
                if (!Mathf.Approximately(right, _liftRight))
                {
                    _liftRight = right;
                    target.style.right = right > 0f ? right : (StyleLength)StyleKeyword.Null;
                    shrunk = true;
                }
                FitAboveKeyboard(field);
                // A fitted control is kept with its top at the top of the sheet's view, every frame, so it lands
                // there once its new height is laid out.
                if (_fitted != null) AlignFittedTop(field);
                else if (shrunk || field != _scrolledTo) ScrollSheetTo(field);
                return;
            }
            // worldBound includes the translate as it is now (a transition may still be running); take it out
            // to see where the field belongs.
            float natural = field.worldBound.yMax - target.resolvedStyle.translate.y;
            float lift = UIDensity.KeyboardLift(natural, keyboardTop);
            if (!Mathf.Approximately(lift, _lift))
            {
                _lift = lift;
                target.style.translate = new Translate(0f, -lift);
            }
        }

        VisualElement _scrolledTo;
        ScrollView _restoreScroll;
        Vector2 _restoreOffset;
        float _statusRight = -1f;

        /// <summary>
        /// The left edge of an open sheet in screen pixels from the left (where the world on screen ends), or -1 with
        /// none open or not laid out yet.
        /// </summary>
        public float OpenSheetLeftPx
        {
            get
            {
                var sheet = Sheets != null && Sheets.SheetMode ? Sheets.OpenElement : null;
                if (sheet == null || sheet.panel == null || _root == null) return -1f;
                float left = sheet.worldBound.xMin, width = _root.worldBound.width;
                if (float.IsNaN(left) || float.IsNaN(width) || width <= 0f) return -1f;
                return left * UnityEngine.Screen.width / width;
            }
        }

        /// <summary>
        /// With a sheet open, the status bar ends a little left of it instead of running underneath, so the
        /// shortcut buttons stay reachable and the world name, connection and Walk/Fly readable (Touch.uss drops the
        /// position meanwhile and wraps the shortcut buttons onto a second line).
        /// </summary>
        void UpdateStatusBarRoom()
        {
            var bar = Hud?.StatusBar?.Root;
            var parent = bar?.hierarchy.parent;
            if (parent == null) return;
            var sheet = Sheets.SheetMode ? Sheets.OpenElement : null;
            float right = -1f;
            bool room = true;
            if (sheet != null && sheet.panel != null && !float.IsNaN(sheet.worldBound.xMin))
            {
                right = Mathf.Max(0f, parent.worldBound.xMax - sheet.worldBound.xMin) + StatusGap;
                // The widest line must fit: the shortcut buttons, or failing them the status itself.
                var shortcuts = Hud.Shortcuts?.Root;
                float needed = MinStatusRoom;
                if (shortcuts != null && shortcuts.resolvedStyle.display == DisplayStyle.Flex && !float.IsNaN(shortcuts.layout.width))
                    needed = Mathf.Max(needed, shortcuts.layout.width + 2f * StatusGap);
                room = sheet.worldBound.xMin - parent.worldBound.xMin >= needed;
            }
            if (!Mathf.Approximately(right, _statusRight))
            {
                _statusRight = right;
                bar.style.right = right < 0f ? new StyleLength(StyleKeyword.Null) : new StyleLength(right);
            }
            // Too narrow for even the world, the connection and Walk/Fly: the bar waits for the sheet to close.
            var visibility = room ? new StyleEnum<Visibility>(StyleKeyword.Null) : new StyleEnum<Visibility>(Visibility.Hidden);
            if (bar.style.visibility != visibility) bar.style.visibility = visibility;
            UpdateToastRoom(sheet);
        }

        float _toastRight = -1f, _toastTop = -1f;

        /// <summary>
        /// With a sheet open, toasts are centred in the world left of it instead of across the whole screen, where
        /// they were drawn over the sheet's top (its heading and first controls), and start below the status bar,
        /// whose shortcut buttons wrap onto a second line beside a sheet and reach down into the toasts' usual place.
        /// </summary>
        void UpdateToastRoom(VisualElement sheet)
        {
            var toasts = Toasts?.Root;
            var parent = toasts?.hierarchy.parent;
            if (parent == null) return;
            float right = -1f;
            if (sheet != null && sheet.panel != null && !float.IsNaN(sheet.worldBound.xMin) && !float.IsNaN(parent.worldBound.xMax))
                right = Mathf.Max(0f, parent.worldBound.xMax - sheet.worldBound.xMin) + StatusGap;
            if (!Mathf.Approximately(right, _toastRight))
            {
                _toastRight = right;
                toasts.style.right = right < 0f ? new StyleLength(StyleKeyword.Null) : new StyleLength(right);
            }

            float top = -1f;
            if (right >= 0f)
            {
                float bottom = float.NaN;
                foreach (var e in new[] { Hud?.StatusBar?.Root, Hud?.Shortcuts?.Root })
                {
                    if (e == null || e.panel == null || e.resolvedStyle.display != DisplayStyle.Flex) continue;
                    float y = e.worldBound.yMax;
                    if (!float.IsNaN(y) && (float.IsNaN(bottom) || y > bottom)) bottom = y;
                }
                if (!float.IsNaN(bottom) && !float.IsNaN(parent.worldBound.yMin))
                    top = Mathf.Max(0f, bottom - parent.worldBound.yMin) + StatusGap;
            }
            if (!Mathf.Approximately(top, _toastTop))
            {
                _toastTop = top;
                toasts.style.top = top < 0f ? new StyleLength(StyleKeyword.Null) : new StyleLength(top);
            }
        }

        /// <summary>Space between the status bar and an open sheet, in panel points.</summary>
        const float StatusGap = 12f;

        /// <summary>Points left of an open sheet below which the status bar hides until the sheet closes (more
        /// if the shortcut row is wider).</summary>
        const float MinStatusRoom = 200f;

        /// <summary>Scrolls the scroll view holding <paramref name="field"/> so the field shows, after the next layout.</summary>
        /// <summary>
        /// The sheet's own scroll view around a field: the outermost one inside the sheet. A control may scroll
        /// itself inside it (the code editor does); scrolling that one would leave the field under the keyboard.
        /// </summary>
        static ScrollView SheetScrollOf(VisualElement field)
        {
            ScrollView scroll = null;
            for (var e = field.hierarchy.parent; e != null; e = e.hierarchy.parent)
            {
                if (e is ScrollView s) scroll = s;
                if (e.ClassListContains(SheetManager.SheetClass)) break;
            }
            return scroll;
        }

        static VisualElement FitElementOf(VisualElement field)
        {
            for (var e = field; e != null; e = e.hierarchy.parent)
            {
                if (e.ClassListContains(KeyboardFitClass)) return e;
                if (e.ClassListContains(SheetManager.SheetClass)) break;
            }
            return null;
        }

        /// <summary>
        /// Caps a tall element around the field (<see cref="KeyboardFitClass"/>) to the room the sheet's view has
        /// left above the keyboard. True when its height changed, so the sheet scrolls to it again.
        /// </summary>
        bool FitAboveKeyboard(VisualElement field)
        {
            var fit = FitElementOf(field);
            if (fit != _fitted) RestoreFit();
            if (fit == null) return false;
            var scroll = SheetScrollOf(field);
            float room = scroll != null ? scroll.contentViewport.layout.height : float.NaN;
            if (float.IsNaN(room) || room <= 0f) return false;
            const float gap = 8f;
            float cap = Mathf.Max(60f, room - gap);
            bool capped = fit.style.height.keyword == StyleKeyword.Undefined && fit == _fitted;
            float natural = capped ? _fittedNatural : fit.layout.height;
            if (float.IsNaN(natural)) return false;
            if (natural <= cap)
            {
                if (!capped) return false;
                RestoreFit();
                return true;
            }
            if (capped && Mathf.Abs(fit.style.height.value.value - cap) < 1f) return false;
            if (!capped) _fittedNatural = natural;
            _fitted = fit;
            fit.style.height = cap;
            return true;
        }

        float _fittedNatural;

        void AlignFittedTop(VisualElement field)
        {
            _scrolledTo = field;
            var scroll = SheetScrollOf(field);
            if (scroll == null) return;
            var view = scroll.contentViewport.worldBound;
            float top = _fitted.worldBound.yMin;
            if (float.IsNaN(view.yMin) || float.IsNaN(top)) return;
            const float gap = 4f;
            float delta = top - view.yMin - gap;
            if (Mathf.Abs(delta) > 0.5f) scroll.scrollOffset = new Vector2(scroll.scrollOffset.x, Mathf.Max(0f, scroll.scrollOffset.y + delta));
        }

        void RestoreFit()
        {
            if (_fitted != null) _fitted.style.height = StyleKeyword.Null;
            _fitted = null;
        }

        void ScrollSheetTo(VisualElement field)
        {
            _scrolledTo = field;
            var scroll = SheetScrollOf(field);
            if (scroll == null) return;
            // A tall control around the field shows whole (it was fitted above the keyboard); a plain field itself.
            var target = FitElementOf(field) ?? field;
            scroll.schedule.Execute(() => { if (target.panel != null) scroll.ScrollTo(target); });
        }

        void ResetLift()
        {
            _scrolledTo = null;
            if (_lifted != null)
            {
                if (Sheets.SheetMode && _lifted.ClassListContains(SheetManager.SheetClass))
                {
                    _lifted.style.bottom = StyleKeyword.Null;
                    _lifted.style.right = StyleKeyword.Null;
                }
                else _lifted.style.translate = StyleKeyword.Null;
            }
            _lifted = null;
            _lift = 0f;
            _liftRight = 0f;
            RestoreFit();
            // The sheet goes back to where it was scrolled before the keyboard came (the field was in view there:
            // it was tapped). Once now, and again after the sheet has its full height back.
            var scroll = _restoreScroll;
            var offset = _restoreOffset;
            _restoreScroll = null;
            if (scroll != null && scroll.panel != null)
            {
                scroll.scrollOffset = offset;
                scroll.schedule.Execute(() => { if (scroll.panel != null) scroll.scrollOffset = offset; });
            }
        }

        /// <summary>The panel a field sits in: a registered sheet, or the element just below a layer.</summary>
        VisualElement PanelOf(VisualElement field)
        {
            for (var e = field; e != null && e != _root; e = e.hierarchy.parent)
            {
                if (e.ClassListContains(SheetManager.SheetClass)) return e;
                var parent = e.hierarchy.parent;
                if (parent == _hudLayer || parent == _screenLayer || parent == _overlayLayer || parent == Hud.Root) return e;
                if (parent != null && parent.ClassListContains("tv-scrim")) return e;
            }
            return null;
        }

        void Update()
        {
            if (_root == null) return;
            ApplyScale(false);
            RefreshTextFocus();
            UpdateKeyboardAvoidance();
            UpdateStatusBarRoom();
            float dt = Time.unscaledDeltaTime;
            Toasts.Tick(dt);
            Chat.Tick(dt);
            if (HotkeysEnabled) PollKeyboard();
        }

        void PollKeyboard()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            // The key that closed a text field (Enter, Escape) must not act again this frame or the next.
            bool justLeftText = Time.frameCount - _textFocusLostFrame <= 1;
            // On a phone Back hides the keyboard first and its Escape can land a few frames later.
            if (IsTouchscreen && Time.unscaledTime - _textFocusLostTime < BackAfterKeyboardSeconds) justLeftText = true;
            if (kb.escapeKey.wasPressedThisFrame && !justLeftText) HandleKey(Key.Escape);
            if (_textFocused) return;
            if ((kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) && !justLeftText) HandleKey(Key.Enter);
            bool modifier = kb.ctrlKey.isPressed || kb.altKey.isPressed || kb.leftMetaKey.isPressed || kb.rightMetaKey.isPressed;
            if (modifier) return;
            if (kb.bKey.wasPressedThisFrame) HandleKey(Key.B);
            if (kb.pKey.wasPressedThisFrame) HandleKey(Key.P);
            for (var k = Key.Digit1; k <= Key.Digit5; k++)
                if (kb[k].wasPressedThisFrame) HandleKey(k);
        }

        void BlurNonText()
        {
            var focused = _root.focusController?.focusedElement as VisualElement;
            if (focused == null || UIUtil.IsTextInput(focused)) return;
            if (Hud.Root.Contains(focused)) focused.Blur();
        }

        void RefreshTextFocus(Focusable next = null, bool leaving = false)
        {
            // During FocusOut the controller still reports the old element; the event names the new one.
            var focused = leaving ? next : _root?.focusController?.focusedElement;
            bool text = focused != null && UIUtil.IsTextInput(focused) && IsDisplayed(focused as VisualElement);
            if (text == _textFocused) return;
            _textFocused = text;
            if (!text) { _textFocusLostFrame = Time.frameCount; _textFocusLostTime = Time.unscaledTime; }
            TextInputFocusChanged?.Invoke(text);
        }

        static bool IsDisplayed(VisualElement e)
        {
            for (var p = e; p != null; p = p.hierarchy.parent)
                if (p.style.display == DisplayStyle.None) return false;
            return true;
        }

        void RefreshModal()
        {
            bool modal = Screen == UIScreen.Hud && (Menu.IsVisible || Settings.IsVisible || Confirm.IsVisible);
            if (modal == _modalOpen) return;
            _modalOpen = modal;
            ModalOpenChanged?.Invoke(modal);
        }

        void OnDestroy()
        {
            if (_panelSettings != null) Destroy(_panelSettings);
        }
    }
}
