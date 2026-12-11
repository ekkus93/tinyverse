using System;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Android's navigation bar beside the on-screen keyboard. The app runs with its system bars hidden, but while
    /// the keyboard is up Android shows the navigation column at the right edge in landscape, over the app. Its
    /// width is read once each time the keyboard comes up (a JNI call is too costly for every frame).
    /// </summary>
    public static class AndroidSystemBars
    {
        static bool cached;
        static float cachedRight;

        /// <summary>
        /// Pixels the navigation bar takes at the screen's right edge while the keyboard is up; 0 with no keyboard,
        /// with the bar elsewhere, or off Android.
        /// </summary>
        public static float KeyboardRightInset()
        {
            if (!TouchScreenKeyboard.isSupported || !TouchScreenKeyboard.visible)
            {
                cached = false;
                return 0f;
            }
            if (!cached)
            {
                cachedRight = ReadNavigationBarRight();
                cached = true;
            }
            return cachedRight;
        }

        static float ReadNavigationBarRight()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var window = activity.Call<AndroidJavaObject>("getWindow"))
                using (var decor = window.Call<AndroidJavaObject>("getDecorView"))
                using (var insets = decor.Call<AndroidJavaObject>("getRootWindowInsets"))
                {
                    if (insets == null) return 0f;
                    if (version.GetStatic<int>("SDK_INT") < 30) return Mathf.Max(0, insets.Call<int>("getStableInsetRight"));
                    using (var type = new AndroidJavaClass("android.view.WindowInsets$Type"))
                    {
                        int bars = type.CallStatic<int>("navigationBars");
                        // Ignoring visibility: hidden bars report nothing, and the column beside the keyboard may
                        // be drawn over the app without counting as shown.
                        using (var bar = insets.Call<AndroidJavaObject>("getInsetsIgnoringVisibility", bars))
                            return Mathf.Max(0, bar.Get<int>("right"));
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SystemBars] cannot read the navigation bar: " + e.Message);
                return 0f;
            }
#else
            return 0f;
#endif
        }
    }
}
