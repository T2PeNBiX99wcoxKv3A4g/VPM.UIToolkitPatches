using System;
using System.IO;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Applies the optional asset import worker count preference to Unity's per-project
    ///     <c>EditorUserSettings.desiredImportWorkerCount</c>. The previous project value is saved while the option is
    ///     enabled and restored when it is turned off. Changes affect the next asset import; they do not speed up
    ///     single-file imports or script compilation/domain reloads.
    /// </summary>
    [InitializeOnLoad]
    internal static class AssetImportWorkerSettings
    {
        private const string EditorUserSettingsTypeName = "UnityEditor.EditorUserSettings";
        private const string OriginalCountKeyPrefix =
            "io.github.ykysnk.ui-toolkit-patches.asset-import-worker-original-count.";

        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();

        static AssetImportWorkerSettings()
        {
            EditorApplication.delayCall += ApplyPreference;
        }

        internal static void ApplyPreference()
        {
            try
            {
                var settingsType = ReflectionUtils.FindType(EditorUserSettingsTypeName);
                if (settingsType == null) return;
                var desiredCount = Reflect.For(settingsType).Property("desiredImportWorkerCount");
                if (!desiredCount.CanWrite) return;

                var originalKey = OriginalCountKeyPrefix + ProjectRoot.GetHashCode();
                if (UiToolkitPatchesPreferences.IncreaseAssetImportWorkers)
                {
                    if (!EditorPrefs.HasKey(originalKey) && desiredCount.TryGet<int>(out var current))
                        EditorPrefs.SetInt(originalKey, current);

                    var configured = Mathf.Clamp(UiToolkitPatchesPreferences.AssetImportWorkerCount,
                        UiToolkitPatchesPreferences.MinAssetImportWorkerCount,
                        UiToolkitPatchesPreferences.MaxAssetImportWorkerCount);
                    if (!desiredCount.TryGet<int>(out var active) || active != configured)
                        desiredCount.Set(configured);
                }
                else if (EditorPrefs.HasKey(originalKey))
                {
                    var original = EditorPrefs.GetInt(originalKey, 0);
                    if (original > 0) desiredCount.Set(original);
                    EditorPrefs.DeleteKey(originalKey);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    "UI Toolkit Patches: Could not apply asset import worker setting: " + exception.Message);
            }
        }
    }
}
