using System;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The frame-rate cap (SPEC_ANDROID 10): 120 on a desktop; on a phone 60, or 30 while the battery saver is on.
    /// The battery saver is read when the app starts, whenever it regains focus (turning the saver on from the quick
    /// settings takes the focus away and gives it back) and every few seconds, and the cap follows it.
    /// </summary>
    public sealed class FrameRatePolicy
    {
        public const int Desktop = 120, Phone = 60, PhoneSaving = 30;

        /// <summary>Seconds between battery-saver checks while the app has focus.</summary>
        public const float CheckEvery = 5f;

        readonly RuntimePlatform platform;
        readonly Func<bool> powerSaving;
        readonly Action<int> apply;
        float nextCheck;

        /// <param name="powerSaving">Whether the battery saver is on; null reads Android's (always off elsewhere).</param>
        /// <param name="apply">Sets the cap; null sets <see cref="Application.targetFrameRate"/>.</param>
        public FrameRatePolicy(RuntimePlatform platform, Func<bool> powerSaving = null, Action<int> apply = null)
        {
            this.platform = platform;
            this.powerSaving = powerSaving ?? AndroidPowerSaveMode;
            this.apply = apply ?? (fps => Application.targetFrameRate = fps);
        }

        /// <summary>The cap last applied (0 before <see cref="Check"/>).</summary>
        public int Current { get; private set; }

        public static int TargetFor(RuntimePlatform platform, bool powerSaving) =>
            !ClientPlatform.IsMobile(platform) ? Desktop : powerSaving ? PhoneSaving : Phone;

        /// <summary>Reads the battery saver and applies the cap if it changed.</summary>
        public void Check()
        {
            bool saving = ClientPlatform.IsMobile(platform) && powerSaving();
            int target = TargetFor(platform, saving);
            if (target == Current) return;
            Current = target;
            apply(target);
        }

        /// <summary>Once a frame, with unscaled seconds: checks every <see cref="CheckEvery"/> seconds on a phone.</summary>
        public void Tick(float now)
        {
            if (!ClientPlatform.IsMobile(platform) || now < nextCheck) return;
            nextCheck = now + CheckEvery;
            Check();
        }

        /// <summary>Unity's OnApplicationFocus.</summary>
        public void OnFocus(bool focused)
        {
            if (focused) Check();
        }

        static bool AndroidPowerSaveMode()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var power = activity.Call<AndroidJavaObject>("getSystemService", "power"))
                    return power != null && power.Call<bool>("isPowerSaveMode");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[FrameRate] cannot read the battery saver: " + e.Message);
                return false;
            }
#else
            return false;
#endif
        }
    }
}
