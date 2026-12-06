using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tinyverse.World
{
    /// <summary>
    /// The images of the world's assets (SPEC 21), decoded once and kept by name. An object names an asset; until the
    /// bytes arrive the object shows its colour alone. <see cref="Loaded"/> says when one is ready, so the objects
    /// that use it can be drawn again.
    /// </summary>
    public static class TextureAssets
    {
        static readonly Dictionary<string, Texture2D> loaded = new Dictionary<string, Texture2D>();
        static readonly HashSet<string> requested = new HashSet<string>();

        /// <summary>The largest side of an image, in pixels; the server's limit (SPEC 21.1).</summary>
        const int MaxSide = 1024;

        /// <summary>Raised with the name of an asset once its image is decoded.</summary>
        public static event Action<string> Loaded;

        /// <summary>The decoded image of an asset, or null while it is not loaded (or the name is empty).</summary>
        public static Texture2D Get(string name) =>
            !string.IsNullOrEmpty(name) && loaded.TryGetValue(name, out var t) ? t : null;

        /// <summary>
        /// True the first time an asset that is not loaded is named: the caller then asks the server for it. Later
        /// calls return false, so an asset is asked for once.
        /// </summary>
        public static bool NeedsRequest(string name)
        {
            if (string.IsNullOrEmpty(name) || loaded.ContainsKey(name)) return false;
            return requested.Add(name);
        }

        /// <summary>Decodes the bytes of an asset (PNG or JPEG). Returns false if they are not an image.</summary>
        public static bool Put(string name, byte[] data)
        {
            // Measure the header first, as for an image inside a model: decoding a huge picture is the cost to avoid.
            if (data == null || data.Length == 0 || !GlbLoader.ImageDimensions(data, out int width, out int height) ||
                width <= 0 || height <= 0 || width > MaxSide || height > MaxSide)
            {
                requested.Remove(name);
                return false;
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            if (!ImageConversion.LoadImage(texture, data))
            {
                Discard(texture);
                requested.Remove(name);
                return false;
            }
            if (loaded.TryGetValue(name, out var previous)) Discard(previous);
            loaded[name] = texture;
            Loaded?.Invoke(name);
            return true;
        }

        // Destroy in play mode, DestroyImmediate in edit mode (tests).
        static void Discard(Object o)
        {
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }

        /// <summary>Forgets an asset that could not be fetched, so it may be asked for again later.</summary>
        public static void Failed(string name) => requested.Remove(name);

        /// <summary>Keep fallback for this generation; Clear permits another attempt in the next world.</summary>
        public static void FailedPermanently(string name) => requested.Add(name);

        /// <summary>Drops every decoded image (the world changed).</summary>
        public static void Clear()
        {
            foreach (var t in loaded.Values) Discard(t);
            loaded.Clear();
            requested.Clear();
        }
    }
}
