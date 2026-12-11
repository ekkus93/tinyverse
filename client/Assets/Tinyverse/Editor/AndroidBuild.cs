using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Editor
{
    /// <summary>
    /// The Android player settings and the APK build (SPEC_ANDROID 2 and 11). Call with
    /// <c>-batchmode -projectPath client -buildTarget Android -executeMethod Tinyverse.Editor.AndroidBuild.Build</c>
    /// (scripts/package-android.sh does). <see cref="Configure"/> alone writes the settings into ProjectSettings.
    /// </summary>
    public static class AndroidBuild
    {
        public const string ApplicationId = "net.tinyverse.app";
        public const string DefaultOutput = "Builds/Android/tinyverse.apk";

        /// <summary>The launcher icon's two adaptive layers, drawn from scripts/appimage/tinyverse.svg.</summary>
        public const string IconFolder = "Assets/Tinyverse/Bootstrap/Icons/";
        public const string IconBackground = IconFolder + "android-icon-background.png";
        public const string IconForeground = IconFolder + "android-icon-foreground.png";

        /// <summary>Release signing: the keystore file, and the environment variables holding its passwords.</summary>
        public static readonly string ReleaseKeystore =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "tinyverse", "android-release.keystore");
        public const string KeystorePassVariable = "TINYVERSE_ANDROID_KEYSTORE_PASS";
        public const string KeyAliasVariable = "TINYVERSE_ANDROID_KEY_ALIAS";
        public const string KeyPassVariable = "TINYVERSE_ANDROID_KEY_PASS";

        /// <summary>
        /// The launcher icon, adaptive (sky behind, the world in front): every Android from 8 on uses it, and Unity 6.6
        /// has no other kind. The pictures are imported uncompressed so the icon stays sharp.
        /// </summary>
        static void SetIcons(NamedBuildTarget android)
        {
            var background = IconTexture(IconBackground);
            var foreground = IconTexture(IconForeground);
            SetKind(android, AndroidPlatformIconKind.Adaptive, icon =>
            {
                icon.SetTexture(background, 0);
                icon.SetTexture(foreground, 1);
            });
        }

        static void SetKind(NamedBuildTarget android, PlatformIconKind kind, Action<PlatformIcon> set)
        {
            var icons = PlayerSettings.GetPlatformIcons(android, kind);
            foreach (var icon in icons) set(icon);
            PlayerSettings.SetPlatformIcons(android, kind, icons);
        }

        static Texture2D IconTexture(string path)
        {
            if (AssetImporter.GetAtPath(path) is TextureImporter importer &&
                (importer.textureCompression != TextureImporterCompression.Uncompressed || importer.mipmapEnabled))
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.mipmapEnabled = false;
                importer.SaveAndReimport();
            }
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null) throw new FileNotFoundException("the Android icon is missing", path);
            return texture;
        }

        /// <summary>
        /// The Android versionCode for a version name: major*10000 + minor*100 + patch (0.2.0 is 200, 1.4.12 is 10412).
        /// Throws for anything that is not three numbers with minor and patch under 100.
        /// </summary>
        public static int VersionCode(string version)
        {
            var parts = (version ?? "").Split('.');
            if (parts.Length != 3 || !parts.All(p => p.Length > 0 && p.All(char.IsDigit)))
                throw new ArgumentException($"bundleVersion \"{version}\" is not major.minor.patch");
            int major = int.Parse(parts[0]), minor = int.Parse(parts[1]), patch = int.Parse(parts[2]);
            if (minor > 99 || patch > 99) throw new ArgumentException($"bundleVersion \"{version}\": minor and patch must be under 100");
            return major * 10000 + minor * 100 + patch;
        }

        /// <summary>Sets every Android player setting the spec fixes. Safe to run again.</summary>
        public static void Configure()
        {
            var android = NamedBuildTarget.Android;
            PlayerSettings.SetApplicationIdentifier(android, ApplicationId);
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.Android.bundleVersionCode = VersionCode(PlayerSettings.bundleVersion);

            // Landscape only, both ways round.
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToPortrait = false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;

            // Vulkan first, OpenGL ES 3 as the fallback.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });

            SetIcons(android);

            EditorUserBuildSettings.buildAppBundle = false;
            AssetDatabase.SaveAssets();
            Debug.Log($"[AndroidBuild] configured {ApplicationId} {PlayerSettings.bundleVersion} " +
                      $"(versionCode {PlayerSettings.Android.bundleVersionCode})");
        }

        /// <summary>
        /// Builds the APK at <c>$TINYVERSE_BUILD_OUTPUT</c> or <see cref="DefaultOutput"/>. Signed with the release
        /// keystore when it exists and its passwords are set, else with the debug key, and says which.
        /// </summary>
        /// <summary>Set to 1 for a debuggable development build (never release-signed).</summary>
        public const string DevelopmentVariable = "TINYVERSE_ANDROID_DEVELOPMENT";

        public static void Build()
        {
            int code = 1;
            bool signed = false;
            try
            {
                Configure();
                var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
                if (scenes.Length == 0) throw new InvalidOperationException("No enabled scenes in build settings.");

                string output = Environment.GetEnvironmentVariable(BuildScript.OutputEnvironmentVariable);
                if (string.IsNullOrEmpty(output)) output = DefaultOutput;
                output = Path.GetFullPath(output);
                Directory.CreateDirectory(Path.GetDirectoryName(output));

                // A development build is debuggable, so adb can read the app's own files (run-as) for checks
                // such as the picker cache. Never release-signed: a debuggable release would let anyone read them.
                bool development = Environment.GetEnvironmentVariable(DevelopmentVariable) == "1";
                signed = !development && UseReleaseKeystoreIfAvailable();
                if (development) Debug.Log($"[AndroidBuild] development build ({DevelopmentVariable}=1): debuggable, debug-signed");
                Debug.Log(signed
                    ? "[AndroidBuild] signing with the release keystore"
                    : $"[AndroidBuild] signing with the debug key (no release keystore at {ReleaseKeystore} with " +
                      $"{KeystorePassVariable}, {KeyAliasVariable} and {KeyPassVariable} set)");

                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = output,
                    target = BuildTarget.Android,
                    targetGroup = BuildTargetGroup.Android,
                    options = development ? BuildOptions.Development : BuildOptions.None,
                });
                var summary = report.summary;
                Debug.Log($"[AndroidBuild] {summary.result}: {summary.outputPath}, {summary.totalSize} bytes, " +
                          $"{summary.totalErrors} errors, {summary.totalWarnings} warnings, {summary.totalTime}, " +
                          (signed ? "release-signed" : "debug-signed"));
                code = summary.result == BuildResult.Succeeded ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogError("[AndroidBuild] " + e.Message);
                Debug.LogException(e);
                code = 1;
            }
            finally
            {
                // Never leave the keystore path or passwords in the project settings. Only touch them when a release
                // build set them, so a debug build leaves ProjectSettings as it was.
                if (signed) ClearKeystore();
            }

            if (Application.isBatchMode) EditorApplication.Exit(code);
            else if (code != 0) throw new BuildFailedException("Android build failed; see the log.");
        }

        static void ClearKeystore()
        {
            PlayerSettings.Android.useCustomKeystore = false;
            PlayerSettings.Android.keystoreName = "";
            PlayerSettings.Android.keyaliasName = "";
            PlayerSettings.Android.keystorePass = "";
            PlayerSettings.Android.keyaliasPass = "";
            AssetDatabase.SaveAssets();
        }

        static bool UseReleaseKeystoreIfAvailable()
        {
            string storePass = Environment.GetEnvironmentVariable(KeystorePassVariable);
            string alias = Environment.GetEnvironmentVariable(KeyAliasVariable);
            string keyPass = Environment.GetEnvironmentVariable(KeyPassVariable);
            if (!File.Exists(ReleaseKeystore) || string.IsNullOrEmpty(storePass) || string.IsNullOrEmpty(alias) || string.IsNullOrEmpty(keyPass))
            {
                PlayerSettings.Android.useCustomKeystore = false;
                return false;
            }
            PlayerSettings.Android.useCustomKeystore = true;
            PlayerSettings.Android.keystoreName = ReleaseKeystore;
            PlayerSettings.Android.keystorePass = storePass;
            PlayerSettings.Android.keyaliasName = alias;
            PlayerSettings.Android.keyaliasPass = keyPass;
            return true;
        }
    }
}
