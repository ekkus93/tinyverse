using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>Settings: values in and out as <see cref="ClientSettings"/>; storing them is the glue's job.</summary>
    public sealed class SettingsPanel : UIPanel
    {
        public const float MinSensitivity = 0.1f, MaxSensitivity = 5f;
        public const float MinFov = 50f, MaxFov = 110f;
        public const float MinUIScale = 0.75f, MaxUIScale = 1.5f;

        public static readonly IReadOnlyList<(string keys, string action)> DefaultKeyBindings = new[]
        {
            ("W A S D", "Move"),
            ("Shift", "Run"),
            ("Caps Lock", "Run without holding Shift (on / off)"),
            ("F", "Toggle fly"),
            ("Space / Ctrl", "Up / down while flying"),
            ("Right mouse drag", "Look around"),
            ("Mouse wheel", "Zoom"),
            ("Q / E", "Turn the view left / right"),
            ("Page Up / Page Down", "Tilt the view up / down"),
            ("+ / −", "Zoom in / out"),
            ("Home", "Reset the view"),
            ("View cube", "Drag to turn, click a side to look from it"),
            ("Enter", "Chat"),
            ("Tab (in chat)", "Switch local / world"),
            ("Up / Down (in chat)", "Previous messages"),
            ("B", "Build mode"),
            ("P", "People"),
            ("Esc", "Close panel / menu"),
        };

        readonly Slider _sensitivity;
        readonly Toggle _invertY;
        readonly Slider _fov;
        readonly Toggle _viewCube;
        readonly DropdownField _quality;
        readonly Toggle _fullscreen;
        readonly Toggle _ambientOcclusion;
        readonly VisualElement _ambientOcclusionHint;
        readonly Slider _volume;
        readonly Slider _uiScale;
        readonly Toggle _allowMobileData;
        readonly Label _networkTitle, _allowMobileDataHint;
        readonly Label _sensitivityValue, _fovValue, _volumeValue, _uiScaleValue;
        readonly VisualElement _bindings;
        ClientSettings _settings = ClientSettings.Default;

        /// <summary>Raised with the full settings after any change by the user.</summary>
        public event Action<ClientSettings> SettingsChanged;
        /// <summary>The panel was closed with Done or Escape.</summary>
        public event Action Closed;

        public ClientSettings Settings => _settings;

        public IReadOnlyList<string> QualityLevels => _quality.choices;

        internal SettingsPanel(VisualElement root) : base(root)
        {
            _sensitivity = Q<Slider>("settingsSensitivity");
            _invertY = Q<Toggle>("settingsInvertY");
            _fov = Q<Slider>("settingsFov");
            _viewCube = Q<Toggle>("settingsViewCube");
            _quality = Q<DropdownField>("settingsQuality");
            _fullscreen = Q<Toggle>("settingsFullscreen");
            _ambientOcclusion = Q<Toggle>("settingsAmbientOcclusion");
            _ambientOcclusionHint = HintAfter(_ambientOcclusion.parent);
            _volume = Q<Slider>("settingsVolume");
            _uiScale = Q<Slider>("settingsUIScale");
            _sensitivityValue = Q<Label>("settingsSensitivityValue");
            _fovValue = Q<Label>("settingsFovValue");
            _volumeValue = Q<Label>("settingsVolumeValue");
            _uiScaleValue = Q<Label>("settingsUIScaleValue");
            _bindings = Q<VisualElement>("settingsBindings");
            _allowMobileData = Q<Toggle>("settingsAllowMobileData");
            _networkTitle = Q<Label>("settingsNetworkTitle");
            _allowMobileDataHint = Q<Label>("settingsAllowMobileDataHint");

            _sensitivity.lowValue = MinSensitivity; _sensitivity.highValue = MaxSensitivity;
            _fov.lowValue = MinFov; _fov.highValue = MaxFov;
            _volume.lowValue = 0f; _volume.highValue = 1f;
            _uiScale.lowValue = MinUIScale; _uiScale.highValue = MaxUIScale;
            _quality.choices = new List<string> { "Default" };

            _sensitivity.RegisterValueChangedCallback(e => Change(s => { s.MouseSensitivity = e.newValue; return s; }));
            _invertY.RegisterValueChangedCallback(e => Change(s => { s.InvertY = e.newValue; return s; }));
            _fov.RegisterValueChangedCallback(e => Change(s => { s.FieldOfView = Mathf.Round(e.newValue); return s; }));
            _viewCube.RegisterValueChangedCallback(e => Change(s => { s.HideViewCube = !e.newValue; return s; }));
            _quality.RegisterValueChangedCallback(_ => Change(s => { s.QualityIndex = Mathf.Max(0, _quality.index); return s; }));
            _fullscreen.RegisterValueChangedCallback(e => Change(s => { s.Fullscreen = e.newValue; return s; }));
            _ambientOcclusion.RegisterValueChangedCallback(e => Change(s => { s.AmbientOcclusion = e.newValue; return s; }));
            _volume.RegisterValueChangedCallback(e => Change(s => { s.MasterVolume = e.newValue; return s; }));
            _uiScale.RegisterValueChangedCallback(e => Change(s => { s.UIScale = Mathf.Round(e.newValue * 20f) / 20f; return s; }));
            _allowMobileData.RegisterValueChangedCallback(e => Change(s => { s.AllowMobileData = e.newValue; return s; }));
            Q<Button>("settingsDone").clicked += Close;

            SetKeyBindings(DefaultKeyBindings);
            SetSettings(_settings);
            Hide();
        }

        void Change(Func<ClientSettings, ClientSettings> apply)
        {
            _settings = apply(_settings);
            RefreshValueLabels();
            SettingsChanged?.Invoke(_settings);
        }

        /// <summary>Shows the given values without raising <see cref="SettingsChanged"/>. Out-of-range values are clamped.</summary>
        public void SetSettings(ClientSettings s)
        {
            s.MouseSensitivity = Mathf.Clamp(s.MouseSensitivity, MinSensitivity, MaxSensitivity);
            s.FieldOfView = Mathf.Clamp(s.FieldOfView, MinFov, MaxFov);
            s.MasterVolume = Mathf.Clamp01(s.MasterVolume);
            s.UIScale = Mathf.Clamp(s.UIScale <= 0f ? 1f : s.UIScale, MinUIScale, MaxUIScale);
            s.QualityIndex = Mathf.Clamp(s.QualityIndex, 0, Mathf.Max(0, _quality.choices.Count - 1));
            _settings = s;
            _sensitivity.SetValueWithoutNotify(s.MouseSensitivity);
            _invertY.SetValueWithoutNotify(s.InvertY);
            _fov.SetValueWithoutNotify(s.FieldOfView);
            _viewCube.SetValueWithoutNotify(!s.HideViewCube);
            _fullscreen.SetValueWithoutNotify(s.Fullscreen);
            _ambientOcclusion.SetValueWithoutNotify(s.AmbientOcclusion);
            _volume.SetValueWithoutNotify(s.MasterVolume);
            _uiScale.SetValueWithoutNotify(s.UIScale);
            _allowMobileData.SetValueWithoutNotify(s.AllowMobileData);
            if (_quality.choices.Count > 0) _quality.SetValueWithoutNotify(_quality.choices[s.QualityIndex]);
            RefreshValueLabels();
        }

        /// <summary>
        /// Shows or hides the settings that only mean something on a desktop: mouse sensitivity (a phone has no
        /// mouse, and finger look does not use it) and fullscreen (a phone app has no window). Shown by default.
        /// </summary>
        public void ShowDesktopOnlySettings(bool show)
        {
            UIUtil.SetShown(_sensitivity.parent, show);
            UIUtil.SetShown(_fullscreen.parent, show);
        }

        /// <summary>True while the desktop-only settings are shown.</summary>
        public bool DesktopOnlySettingsShown => UIUtil.IsShown(_fullscreen.parent);

        /// <summary>
        /// Shows or hides the ambient-occlusion setting and the hint under it. Hidden where the graphics pipeline has
        /// no SSAO to switch (Android's only quality level, Mobile, SPEC_ANDROID 10), so the box is never one that
        /// does nothing. The saved choice is kept either way. Shown by default.
        /// </summary>
        public void ShowAmbientOcclusionSetting(bool show)
        {
            UIUtil.SetShown(_ambientOcclusion.parent, show);
            if (_ambientOcclusionHint != null) UIUtil.SetShown(_ambientOcclusionHint, show);
        }

        /// <summary>True while the ambient-occlusion setting is shown.</summary>
        public bool AmbientOcclusionSettingShown => UIUtil.IsShown(_ambientOcclusion.parent);

        /// <summary>
        /// Shows or hides the Network section ("Allow mobile data"), which only means something on Android; a desktop
        /// has no Wi-Fi rule. The saved choice is kept either way. Shown by default.
        /// </summary>
        public void ShowNetworkSettings(bool show)
        {
            UIUtil.SetShown(_networkTitle, show);
            UIUtil.SetShown(_allowMobileData.parent, show);
            UIUtil.SetShown(_allowMobileDataHint, show);
        }

        /// <summary>True while the Network section is shown.</summary>
        public bool NetworkSettingsShown => UIUtil.IsShown(_allowMobileData.parent);

        /// <summary>The hint label that follows a setting's row, if there is one.</summary>
        static VisualElement HintAfter(VisualElement row)
        {
            var parent = row?.parent;
            if (parent == null) return null;
            int i = parent.IndexOf(row) + 1;
            if (i >= parent.childCount) return null;
            var next = parent[i];
            return next.ClassListContains("tv-setting__hint") ? next : null;
        }

        /// <summary>Sets the names in the graphics-quality list (for example from <c>QualitySettings.names</c>).</summary>
        public void SetQualityLevels(IReadOnlyList<string> names)
        {
            var list = new List<string>();
            if (names != null) list.AddRange(names);
            if (list.Count == 0) list.Add("Default");
            _quality.choices = list;
            SetSettings(_settings);
        }

        /// <summary>Replaces the read-only key bindings reference.</summary>
        public void SetKeyBindings(IReadOnlyList<(string keys, string action)> bindings)
        {
            _bindings.Clear();
            foreach (var (keys, action) in bindings)
            {
                var row = new VisualElement();
                row.AddToClassList("tv-binding");
                row.Add(UIUtil.PlainLabel(keys, "tv-binding__keys"));
                row.Add(UIUtil.PlainLabel(action, "tv-binding__action"));
                _bindings.Add(row);
            }
        }

        public int KeyBindingCount => _bindings.childCount;

        public void Close()
        {
            if (!IsVisible) return;
            Hide();
            Closed?.Invoke();
        }

        protected override void OnShown() => _sensitivity.schedule.Execute(() => { if (IsVisible) _sensitivity.Focus(); });

        void RefreshValueLabels()
        {
            _sensitivityValue.text = _settings.MouseSensitivity.ToString("0.00", CultureInfo.InvariantCulture);
            _fovValue.text = Mathf.RoundToInt(_settings.FieldOfView) + "°";
            _volumeValue.text = Mathf.RoundToInt(_settings.MasterVolume * 100f) + "%";
            _uiScaleValue.text = Mathf.RoundToInt(_settings.UIScale * 100f) + "%";
        }

        // Test hooks: drive the controls as a user would.
        internal Slider SensitivitySlider => _sensitivity;
        internal Toggle InvertYToggle => _invertY;
        internal Slider FovSlider => _fov;
        internal Toggle ViewCubeToggle => _viewCube;
        internal DropdownField QualityDropdown => _quality;
        internal Toggle FullscreenToggle => _fullscreen;
        internal Toggle AmbientOcclusionToggle => _ambientOcclusion;
        internal Slider VolumeSlider => _volume;
        internal Slider UIScaleSlider => _uiScale;
        internal Toggle AllowMobileDataToggle => _allowMobileData;
        internal string AllowMobileDataHintText => _allowMobileDataHint.text;
    }
}
