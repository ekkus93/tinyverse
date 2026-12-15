using System;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The network source for this platform: the Android library on a phone (as if there were no Wi-Fi if the library
    /// fails, so only loopback and "Allow mobile data" connect), otherwise nothing is restricted.
    /// </summary>
    public static class NetworkSources
    {
        public static INetworkSource Create()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidNetwork.TryCreate() ?? (INetworkSource)NoLocalNetwork.Instance;
#else
            return UnrestrictedNetwork.Instance;
#endif
        }
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    /// <summary>
    /// Wi-Fi and Ethernet binding through the Java class <c>net.tinyverse.network.TinyverseNetwork</c>
    /// (Plugins/Android/TinyverseNetwork.androidlib). Its methods are synchronized and return at once, and nothing in
    /// Java calls back into Unity: C# asks, so no thread crossing happens in that direction. C# may ask from a
    /// connection thread (a reconnect); the Java class is looked up once on the main thread and kept, and other threads
    /// attach to the JVM around each call.
    /// </summary>
    public sealed class AndroidNetwork : INetworkSource
    {
        readonly AndroidJavaClass library;
        readonly int mainThread;

        AndroidNetwork(AndroidJavaClass library)
        {
            this.library = library;
            mainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        }

        /// <summary>Starts the library; null when it is missing or fails (the caller then allows no Wi-Fi).</summary>
        public static AndroidNetwork TryCreate()
        {
            try
            {
                var lib = new AndroidJavaClass("net.tinyverse.network.TinyverseNetwork");
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    lib.CallStatic("start", activity);
                return new AndroidNetwork(lib);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Network] the Wi-Fi library could not start; only this device's worlds, or mobile data if allowed, can be joined: " + e.Message);
                return null;
            }
        }

        // A failed call answers "no Wi-Fi" and "not bound": a connection is refused rather than sent unbound.
        public bool LocalNetworkAvailable => Call(() => library.CallStatic<bool>("hasLocalNetwork"), false);

        public bool BindToLocal()
        {
            bool ok = Call(() => library.CallStatic<bool>("bindToLocal"), false);
            if (!ok) Debug.LogWarning("[Network] could not bind to a Wi-Fi or Ethernet network; not connecting.");
            return ok;
        }

        public void ClearBinding() => Call(() => { library.CallStatic("clear"); return true; }, true);

        T Call<T>(Func<T> call, T fallback)
        {
            bool attach = System.Threading.Thread.CurrentThread.ManagedThreadId != mainThread;
            try
            {
                if (attach) AndroidJNI.AttachCurrentThread();
                return call();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Network] " + e.Message);
                return fallback;
            }
            finally
            {
                if (attach) AndroidJNI.DetachCurrentThread();
            }
        }
    }
#endif
}
