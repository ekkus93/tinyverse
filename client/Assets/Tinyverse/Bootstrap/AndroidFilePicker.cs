using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>A document the person chose, copied to a file in the app's cache that the receiver deletes.</summary>
    public sealed class PickedFile
    {
        public PickedFile(string path, string displayName)
        {
            Path = path;
            DisplayName = displayName;
        }

        /// <summary>The copy in the cache.</summary>
        public string Path { get; }

        /// <summary>The document's own file name, which the upload's default name comes from.</summary>
        public string DisplayName { get; }

        /// <summary>Deletes the copy (and the folder it was made in) if it is still there; never throws.</summary>
        public static void Delete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }
    }

    /// <summary>How a pick ended.</summary>
    public enum PickStatus { Picked, Cancelled, Failed }

    /// <summary>The outcome of one <see cref="IFilePicker.Pick"/>.</summary>
    public readonly struct PickResult
    {
        public PickStatus Status { get; }
        public PickedFile File { get; }
        public string Error { get; }

        PickResult(PickStatus status, PickedFile file, string error)
        {
            Status = status;
            File = file;
            Error = error;
        }

        public static PickResult Picked(PickedFile file) => new PickResult(PickStatus.Picked, file, null);
        public static PickResult Cancelled() => new PickResult(PickStatus.Cancelled, null, null);
        public static PickResult Failed(string error) => new PickResult(PickStatus.Failed, null, error);
    }

    /// <summary>The system's file picker (SPEC_ANDROID 8).</summary>
    public interface IFilePicker
    {
        /// <summary>
        /// Shows the picker. <paramref name="done"/> is called once, on the main thread, after this method returned.
        /// </summary>
        void Pick(Action<PickResult> done);
    }

    /// <summary>
    /// Android's Storage Access Framework picker, through the Java class <c>net.tinyverse.picker.TinyversePicker</c>
    /// (Plugins/Android/TinyversePicker.androidlib). The Java side copies the document to the app's cache and calls back
    /// on a Java thread; the result is posted to the main thread here. Off a device it reports a failure.
    /// </summary>
    public sealed class AndroidFilePicker : IFilePicker
    {
        public void Pick(Action<PickResult> done)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var main = SynchronizationContext.Current;
            Action<PickResult> post = r =>
            {
                if (main != null) main.Post(_ => done(r), null);
                else done(r);
            };
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var picker = new AndroidJavaClass("net.tinyverse.picker.TinyversePicker"))
                {
                    if (!cleaned)
                    {
                        picker.CallStatic("cleanStale", activity);
                        cleaned = true;
                    }
                    picker.CallStatic("pick", activity, new Callback(post));
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                post(PickResult.Failed("The file picker could not be opened."));
            }
#else
            done?.Invoke(PickResult.Failed("The file picker is only available on Android."));
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        static bool cleaned;

        /// <summary>Receives the Java callbacks; they arrive on a Java thread.</summary>
        sealed class Callback : AndroidJavaProxy
        {
            readonly Action<PickResult> post;

            public Callback(Action<PickResult> post) : base("net.tinyverse.picker.PickerCallback") => this.post = post;

            public void onPicked(string path, string displayName) => post(PickResult.Picked(new PickedFile(path, displayName)));
            public void onCancelled() => post(PickResult.Cancelled());
            public void onError(string message) => post(PickResult.Failed(message));
        }
#endif
    }
}
