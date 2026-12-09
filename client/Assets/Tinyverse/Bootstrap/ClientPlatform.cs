using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// What the client can do on the platform it runs on (SPEC_ANDROID 1 and 7). On a phone it only joins worlds: it
    /// cannot host (no bundled server), has no window to fit, and is not started with command-line options.
    /// </summary>
    public static class ClientPlatform
    {
        /// <summary>For tests only: act as another platform. Null (the default) means the real one; reset it after use.</summary>
        public static RuntimePlatform? Override;

        /// <summary>The platform the rules apply to: <see cref="Override"/> when set, else <see cref="Application.platform"/>.</summary>
        public static RuntimePlatform Current => Override ?? Application.platform;

        /// <summary>Whether this is a phone or tablet.</summary>
        public static bool IsMobile(RuntimePlatform p) => p == RuntimePlatform.Android || p == RuntimePlatform.IPhonePlayer;

        /// <summary>Whether "Host a world" is offered: not on a phone (SPEC_ANDROID 1).</summary>
        public static bool CanHost(RuntimePlatform p) => !IsMobile(p);

        /// <summary>Whether the player runs in a desktop window that window-fit sizes.</summary>
        public static bool HasWindow(RuntimePlatform p) => !IsMobile(p);

        /// <summary>Whether start-up options are read from the command line; a phone app has none.</summary>
        public static bool ReadsCommandLine(RuntimePlatform p) => !IsMobile(p);
    }
}
