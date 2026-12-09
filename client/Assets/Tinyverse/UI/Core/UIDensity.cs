using System;
using UnityEngine;

namespace Tinyverse.UI
{
    /// <summary>How the client takes the input: keyboard and mouse, or a finger (SPEC_ANDROID 4.1).</summary>
    public enum UIInputMode
    {
        Desktop,
        Touchscreen,
    }

    /// <summary>The space the safe area leaves around the screen, in UI points.</summary>
    public readonly struct SafeInsets : IEquatable<SafeInsets>
    {
        public readonly float Left, Top, Right, Bottom;

        public SafeInsets(float left, float top, float right, float bottom)
        {
            Left = left; Top = top; Right = right; Bottom = bottom;
        }

        public static readonly SafeInsets None = default;

        public bool IsNone => Left <= 0f && Top <= 0f && Right <= 0f && Bottom <= 0f;

        public bool Equals(SafeInsets o) => Left == o.Left && Top == o.Top && Right == o.Right && Bottom == o.Bottom;
        public override bool Equals(object obj) => obj is SafeInsets o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);
        public override string ToString() => $"({Left}, {Top}, {Right}, {Bottom})";
    }

    /// <summary>
    /// Pure rules for fitting the UI to a phone (SPEC_ANDROID 6): the density scale, when panels become
    /// side sheets, the safe-area insets, and how far the on-screen keyboard pushes a field up.
    /// <para>
    /// The density scale makes one UI point about one Android dp (a dp is 1/160 inch). It applies on a
    /// mobile platform, or where <see cref="DpiOverride"/> forces a density (screenshots, tests), and only
    /// when the screen's dpi is known. Everywhere else, which is every desktop, the scale is the
    /// reference-resolution scale of <see cref="UIRoot.ComputeScale"/>, unchanged.
    /// </para>
    /// </summary>
    public static class UIDensity
    {
        /// <summary>Pixels per inch of one dp.</summary>
        public const float DpiPerDp = 160f;
        /// <summary>The density scale is held between these, whatever the dpi a device reports.</summary>
        public const float MinScale = 0.75f, MaxScale = 4f;
        /// <summary>A screen shorter than this many dp lays its panels out as side sheets.</summary>
        public const float SheetHeightDp = 600f;
        /// <summary>The smallest tappable target in touchscreen mode, in dp (also in the USS).</summary>
        public const float MinTouchTargetDp = 48f;
        /// <summary>The gap left between a field and the keyboard above it, in points.</summary>
        public const float KeyboardMargin = 8f;

        /// <summary>When above 0, behave as a mobile screen of this dpi (a test or screenshot option).</summary>
        public static float DpiOverride { get; set; }

        /// <summary>When set, the safe-area margins in pixels (left, top, right, bottom) in place of <c>Screen.safeArea</c>.</summary>
        public static Vector4? SafeAreaOverride { get; set; }

        /// <summary>Whether the density scale applies on this platform (or because of the override).</summary>
        public static bool DensityEnabled => DpiOverride > 0f || Application.isMobilePlatform;

        /// <summary>The screen's dpi: the override, else Unity's report; 0 when unknown.</summary>
        public static float CurrentDpi => DpiOverride > 0f ? DpiOverride : Mathf.Max(0f, Screen.dpi);

        /// <summary>The density scale for a dpi: dpi / 160, held between <see cref="MinScale"/> and <see cref="MaxScale"/>.</summary>
        public static float DensityScale(float dpi) => Mathf.Clamp(dpi / DpiPerDp, MinScale, MaxScale);

        /// <summary>
        /// The panel scale. With density on and a known dpi it is <see cref="DensityScale"/> times the user's
        /// UI scale; otherwise the reference-resolution scale of the desktop.
        /// </summary>
        public static float ComputeScale(int width, int height, float dpi, float uiScale, bool density, bool touchscreen = false)
        {
            if (density && dpi > 0f) return DensityScale(dpi) * TouchUserScale(uiScale, touchscreen);
            return UIRoot.ComputeScale(width, height, uiScale);
        }

        /// <summary>
        /// The user's UI scale as applied in density mode. In touchscreen mode it never goes below 1, so the 48 dp
        /// targets (48 points in Touch.uss) stay at least 48 physical dp at the smallest UI-scale setting; larger
        /// settings still enlarge the UI. The desktop and mouse mode use the setting as it is.
        /// </summary>
        public static float TouchUserScale(float uiScale, bool touchscreen) => touchscreen ? Mathf.Max(1f, uiScale) : uiScale;

        /// <summary>Pixels per dp: <see cref="DensityScale"/> where density applies and the dpi is known; else 0 (unknown).</summary>
        public static float DpScale(bool density, float dpi) => density && dpi > 0f ? DensityScale(dpi) : 0f;

        /// <summary>The screen's height in dp; 0 when the dpi is unknown.</summary>
        public static float HeightDp(int heightPixels, float dpi) => dpi > 0f ? heightPixels * DpiPerDp / dpi : 0f;

        /// <summary>Whether panels are side sheets: density on, dpi known, and the screen under <see cref="SheetHeightDp"/> tall.</summary>
        public static bool UseSheets(bool density, int heightPixels, float dpi)
        {
            if (!density || dpi <= 0f) return false;
            return HeightDp(heightPixels, dpi) < SheetHeightDp;
        }

        /// <summary>
        /// The safe-area insets in UI points. <paramref name="safeArea"/> is in pixels, origin bottom-left
        /// (as <c>Screen.safeArea</c>). An empty area gives no insets.
        /// </summary>
        public static SafeInsets Insets(Rect safeArea, int width, int height, float scale)
        {
            if (width <= 0 || height <= 0 || scale <= 0f || safeArea.width <= 0f || safeArea.height <= 0f) return SafeInsets.None;
            float l = Mathf.Max(0f, safeArea.xMin);
            float b = Mathf.Max(0f, safeArea.yMin);
            float r = Mathf.Max(0f, width - safeArea.xMax);
            float t = Mathf.Max(0f, height - safeArea.yMax);
            return new SafeInsets(l / scale, t / scale, r / scale, b / scale);
        }

        /// <summary>Insets from pixel margins (left, top, right, bottom), as the override gives them.</summary>
        public static SafeInsets InsetsFromMargins(Vector4 pixels, float scale)
        {
            if (scale <= 0f) return SafeInsets.None;
            return new SafeInsets(Mathf.Max(0f, pixels.x) / scale, Mathf.Max(0f, pixels.y) / scale,
                Mathf.Max(0f, pixels.z) / scale, Mathf.Max(0f, pixels.w) / scale);
        }

        /// <summary>
        /// How far up (in points) to move something whose bottom edge is at <paramref name="fieldBottom"/>
        /// (points from the top of the screen) so it clears a keyboard whose top edge is at
        /// <paramref name="keyboardTop"/>. 0 when it already clears it, or there is no keyboard.
        /// </summary>
        public static float KeyboardLift(float fieldBottom, float keyboardTop, float margin = KeyboardMargin)
        {
            if (float.IsNaN(fieldBottom) || float.IsNaN(keyboardTop) || keyboardTop <= 0f) return 0f;
            return Mathf.Max(0f, fieldBottom + margin - keyboardTop);
        }

        /// <summary>The top edge of a keyboard covering <paramref name="coveredPixels"/> of the screen's bottom, in points from the top.</summary>
        public static float KeyboardTop(int screenHeightPixels, float coveredPixels, float scale)
        {
            if (coveredPixels <= 0f || scale <= 0f) return 0f;
            return Mathf.Max(0f, screenHeightPixels - coveredPixels) / scale;
        }
    }
}
