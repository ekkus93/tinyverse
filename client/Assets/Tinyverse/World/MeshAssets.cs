using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tinyverse.World
{
    /// <summary>
    /// The meshes of the world's mesh assets (SPEC 22), loaded once and kept by name. An object names a mesh; until the
    /// bytes arrive the object shows as a box. <see cref="Loaded"/> says when a mesh is ready, so the objects that use
    /// it can be drawn again.
    /// </summary>
    public static class MeshAssets
    {
        static readonly Dictionary<string, Mesh> meshes = new Dictionary<string, Mesh>();
        static readonly Dictionary<string, Texture2D> images = new Dictionary<string, Texture2D>();
        static readonly HashSet<string> requested = new HashSet<string>();

        /// <summary>Raised with the name of a mesh once it is loaded.</summary>
        public static event Action<string> Loaded;

        /// <summary>The loaded mesh, or null while it is not loaded (or the name is empty).</summary>
        public static Mesh Get(string name) =>
            !string.IsNullOrEmpty(name) && meshes.TryGetValue(name, out var m) ? m : null;

        /// <summary>The model's own base colour image, if it has one and is loaded; otherwise null.</summary>
        public static Texture2D ImageOf(string name) =>
            !string.IsNullOrEmpty(name) && images.TryGetValue(name, out var t) ? t : null;

        /// <summary>True the first time a mesh that is not loaded is named: the caller then asks the server for it.</summary>
        public static bool NeedsRequest(string name)
        {
            if (string.IsNullOrEmpty(name) || meshes.ContainsKey(name)) return false;
            return requested.Add(name);
        }

        /// <summary>A test seam: called while the model's image is being made, so a test can fail it and check cleanup.</summary>
        internal static Action TestFault;

        /// <summary>Loads the bytes of a mesh asset (GLB). Returns false if they are not a usable GLB file.</summary>
        public static bool Put(string name, byte[] data) => Put(name, data, out _);

        /// <summary>As <see cref="Put(string, byte[])"/>, saying why a file was refused.</summary>
        public static bool Put(string name, byte[] data, out string reason)
        {
            var result = GlbLoader.Load(data, out reason);
            if (result == null)
            {
                requested.Remove(name);
                return false;
            }
            Texture2D decoded = null;
            Texture2D texture = null;
            try
            {
                TestFault?.Invoke();
                if (result.Image != null)
                {
                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = name + " image", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
                    if (UnityEngine.ImageConversion.LoadImage(texture, result.Image)) decoded = texture;
                    else { Discard(texture); texture = null; }
                }
            }
            catch (Exception e)
            {
                // Whatever went wrong, nothing built so far is left behind.
                if (texture != null) Discard(texture);
                Discard(result.Mesh);
                requested.Remove(name);
                reason = e.GetType().Name + ": " + e.Message;
                return false;
            }
            if (meshes.TryGetValue(name, out var previous)) Discard(previous);
            if (images.TryGetValue(name, out var oldImage)) Discard(oldImage);
            meshes[name] = result.Mesh;
            images.Remove(name);
            if (decoded != null) images[name] = decoded;
            Loaded?.Invoke(name);
            return true;
        }

        /// <summary>Forgets a mesh that could not be fetched, so it may be asked for again later.</summary>
        public static void Failed(string name) => requested.Remove(name);

        /// <summary>Keep fallback for this generation; Clear permits another attempt in the next world.</summary>
        public static void FailedPermanently(string name) => requested.Add(name);

        /// <summary>Drops every loaded mesh (the world changed).</summary>
        public static void Clear()
        {
            foreach (var m in meshes.Values) Discard(m);
            foreach (var t in images.Values) Discard(t);
            meshes.Clear();
            images.Clear();
            requested.Clear();
        }

        static void Discard(Object o)
        {
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }
    }
}
