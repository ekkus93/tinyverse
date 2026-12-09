using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The size of the player's window when it is not full screen. Unity keeps the full-screen size
    /// when it leaves full screen, so on a desktop with a panel the window's bottom (and the chat box)
    /// ended up off the screen. The window is made to fit the display's work area, with room for the
    /// window manager's title bar and borders.
    /// </summary>
    public static class WindowFit
    {
        /// <summary>The share of the work area the window takes, leaving room for decorations.</summary>
        public const float Share = 0.9f;

        /// <summary>The smallest window this ever asks for.</summary>
        public const int MinWidth = 640, MinHeight = 400;

        /// <summary>
        /// The usable area of a display of <paramref name="displayW"/> by <paramref name="displayH"/>
        /// pixels whose work area (the display less panels and docks) is <paramref name="workW"/> by
        /// <paramref name="workH"/>. A work area of 0, or one larger than the display, is unknown and
        /// the display is used instead.
        /// </summary>
        public static Vector2Int Area(int displayW, int displayH, int workW, int workH) => new Vector2Int(
            workW > 0 && workW <= displayW ? workW : displayW,
            workH > 0 && workH <= displayH ? workH : displayH);

        /// <summary>The window size for a usable <paramref name="area"/>: a share of it, with a usable minimum.</summary>
        public static Vector2Int Fit(Vector2Int area) => new Vector2Int(
            Mathf.Max(Mathf.Min(MinWidth, area.x), Mathf.FloorToInt(area.x * Share)),
            Mathf.Max(Mathf.Min(MinHeight, area.y), Mathf.FloorToInt(area.y * Share)));

        /// <summary>
        /// Whether a window of <paramref name="w"/> by <paramref name="h"/> cannot be shown whole in
        /// <paramref name="area"/>: larger than it either way, or filling all of it, which leaves no room
        /// for a title bar (the full-screen size, when the work area is unknown). A smaller window, or one
        /// the user maximised, is left alone.
        /// </summary>
        public static bool TooBig(int w, int h, Vector2Int area) =>
            w > area.x || h > area.y || (w >= area.x && h >= area.y);

        /// <summary>The usable area of the display the player is on.</summary>
        public static Vector2Int CurrentArea()
        {
            var info = Screen.mainWindowDisplayInfo;
            int dw = info.width > 0 ? info.width : Screen.currentResolution.width;
            int dh = info.height > 0 ? info.height : Screen.currentResolution.height;
            return Area(dw, dh, info.workArea.width, info.workArea.height);
        }
    }
}
