using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Tinyverse.World
{
    /// <summary>
    /// Switches screen-space ambient occlusion (SSAO) on and off at run time (the "Ambient occlusion" client setting).
    /// The renderer asset keeps the SSAO feature (the player needs the feature present and active at build time to keep
    /// its shaders and resources), and this turns it off at start-up unless the user asked for it: SSAO's depth-normals
    /// prepass draws every opaque object a second time, about 2.3 ms of a 15.5 ms frame in the 10,000-object benchmark.
    /// The asset's own state is remembered and put back when the application quits (in the editor, when play mode
    /// ends), so the asset is never left changed or saved with the user's choice.
    /// </summary>
    public static class AmbientOcclusion
    {
        static bool? original;       // the asset's own state, before this class changed it
        static bool hooked;

        /// <summary>The SSAO feature of every renderer of the current pipeline asset (none when there is no URP asset or no feature).</summary>
        static System.Collections.Generic.List<ScreenSpaceAmbientOcclusion> Features()
        {
            var list = new System.Collections.Generic.List<ScreenSpaceAmbientOcclusion>();
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset)) return list;
            // The renderer data list is not public API; if a Unity update renames it, SSAO stays as the asset has it.
            var field = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
            if (!(field?.GetValue(asset) is ScriptableRendererData[] datas)) return list;
            foreach (var data in datas)
            {
                if (data == null) continue;
                foreach (var f in data.rendererFeatures)
                    if (f is ScreenSpaceAmbientOcclusion ssao) list.Add(ssao);
            }
            return list;
        }

        /// <summary>True when the pipeline has an SSAO feature to switch.</summary>
        public static bool Available => Features().Count > 0;

        /// <summary>True when the pipeline has an SSAO feature and it is active.</summary>
        public static bool IsOn
        {
            get
            {
                foreach (var f in Features()) if (f.isActive) return true;
                return false;
            }
        }

        /// <summary>Turns every SSAO feature on or off. Returns false, changing nothing, when there is none.</summary>
        public static bool SetEnabled(bool on)
        {
            var features = Features();
            if (features.Count == 0) return false;
            if (original == null) original = features[0].isActive;
            if (!hooked)
            {
                hooked = true;
                Application.quitting += Restore;
            }
            foreach (var f in features) if (f.isActive != on) f.SetActive(on);
            return true;
        }

        /// <summary>Puts the SSAO features back to the state the asset had before <see cref="SetEnabled"/> first changed it.</summary>
        public static void Restore()
        {
            if (original != null)
                foreach (var f in Features()) if (f.isActive != original.Value) f.SetActive(original.Value);
            original = null;
        }
    }
}
