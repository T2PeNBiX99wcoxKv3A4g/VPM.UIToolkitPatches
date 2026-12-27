using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.Editor;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using JetBrains.Annotations;
using UnityEditor.Search;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Optional performance and reliability fixes for Unity's built-in Search module.
    /// </summary>
    internal sealed class UnitySearchPatches : Patch<UnitySearchPatches>
    {
        private const string SearchDatabaseTypeName = "UnityEditor.Search.SearchDatabase";
        private const string DefaultIndexSettingsPath = "UserSettings/Search.index";

        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.unity-search";
        public override string DisplayName => "UI Toolkit Patches / Unity Search";

        public override bool Enabled =>
            UiToolkitPatchesPreferences.SpeedUpUnitySearch ||
            UiToolkitPatchesPreferences.FixUnitySearchFolderScore;

        protected override void Execute(Harmony harmony)
        {
        }

        internal static void ReloadDefaultIndex()
        {
            if (!File.Exists(DefaultIndexSettingsPath)) return;

            try
            {
                var databaseType = ReflectionUtils.FindType(SearchDatabaseTypeName);
                if (databaseType == null) return;

                // EnumerateAll initializes the default database if needed and loads it through CreateIndexer, which
                // applies the property-indexing option and picks the matching artifact suffix. If it was already
                // loaded with the other option, cancel its background build and reload the settings.
                var databases = new List<object>();
                if (Reflect.For(databaseType).Method("EnumerateAll").Invoke() is IEnumerable enumerated)
                {
                    foreach (var database in enumerated)
                    {
                        if (database != null) databases.Add(database);
                    }
                }

                foreach (var database in databases)
                {
                    var path = Reflect.For(database).Property("path").TryGet<string>(out var databasePath)
                        ? databasePath
                        : null;
                    if (!string.Equals(path, DefaultIndexSettingsPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var settingsField = Reflect.For(database).Field("settings");
                    if (settingsField.TryGet<object>(out var settings) && settings != null)
                    {
                        var optionsField = Reflect.For(settings).Field("options");
                        if (optionsField.TryGet<object>(out var options) && options != null)
                        {
                            var propertiesField = Reflect.For(options).Field("properties");
                            if (propertiesField.TryGet<bool>(out var properties) &&
                                properties == !UiToolkitPatchesPreferences.SpeedUpUnitySearch)
                                continue;
                        }
                    }

                    foreach (var taskFieldName in new[] { "m_CurrentResolveTask", "m_CurrentUpdateTask" })
                    {
                        var taskField = Reflect.For(database).Field(taskFieldName);
                        if (!taskField.TryGet<object>(out var task) || task == null) continue;
                        try
                        {
                            Reflect.For(task).Method("Cancel").TryInvoke(out _);
                        }
                        catch (Exception)
                        {
                            // Cancellation is best effort; Reload still replaces the settings and starts a new build.
                        }
                    }

                    Reflect.For(database).Method("Reload", DefaultIndexSettingsPath).TryInvoke(out _);
                }

                SearchService.RefreshWindows();
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(UnitySearchPatches),
                    $"Failed to reload Unity Search index: {exception.Message}");
            }
        }

        /// <summary>
        ///     Unity's default project index has options.properties enabled, which walks every serialized object
        ///     property for every asset. Skipping that keeps file/type/label search while making the index much
        ///     smaller and faster to build and refresh.
        /// </summary>
        [UsedImplicitly]
        private sealed class SkipSerializedPropertyIndexing : PatchMethod<SkipSerializedPropertyIndexing>
        {
            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var databaseType = ReflectionUtils.FindType(SearchDatabaseTypeName);
                return databaseType == null
                    ? null
                    : ReflectionUtils.FindMethod(databaseType, "CreateIndexer");
            }

            public override string QualifiedName =>
                $"{UnitySearchPatches.Instance.QualifiedName}.skip-serialized-properties";

            public override string DisplayName => "UI Toolkit Patches / Unity Search property indexing";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.SpeedUpUnitySearch && Target != null;

            [UsedImplicitly]
            private static void Prefix(object settings)
            {
                if (!UiToolkitPatchesPreferences.SpeedUpUnitySearch) return;
                if (settings == null) return;

                var optionsField = Reflect.For(settings).Field("options");
                if (!optionsField.TryGet<object>(out var options) || options == null) return;

                Reflect.For(options).Field("properties").Set(false);
            }
        }

        /// <summary>
        ///     Unity's AssetProvider.ComputeSearchDocumentScore indexes fileName[0] for filter-only queries even when
        ///     Path.GetFileName leaves an empty string (for example a directory path ending with '/'), throwing
        ///     IndexOutOfRangeException and failing the whole Project provider fetch. Keep the original scoring and
        ///     only substitute the previously-throwing empty-file-name case.
        /// </summary>
        [UsedImplicitly]
        private sealed class FixUnitySearchFolderScore : PatchMethod<FixUnitySearchFolderScore>
        {
            private const string AssetProviderTypeName = "UnityEditor.Search.Providers.AssetProvider";

            private static readonly MethodInfo? Target = FindTarget();
            private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(AssetProviderTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "ComputeSearchDocumentScore");
            }

            public override string QualifiedName =>
                $"{UnitySearchPatches.Instance.QualifiedName}.fix-folder-score";

            public override string DisplayName => "UI Toolkit Patches / Unity Search folder score";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.FixUnitySearchFolderScore && Target != null;

            [UsedImplicitly]
            private static bool Prefix(ref SearchContext context, ref SearchDocument doc, int score,
                ref int __result)
            {
                if (!UiToolkitPatchesPreferences.FixUnitySearchFolderScore) return true;
                if (context.searchWords != null && context.searchWords.Length != 0) return true;

                var text = doc.name;
                if (string.IsNullOrEmpty(text)) return true;

                foreach (var invalidChar in InvalidPathChars)
                    text = text.Replace(invalidChar, '_');

                if (Path.GetFileName(text).Length != 0) return true;

                // The original reads fileName[0] here and throws. Leaving the caller score unchanged keeps the
                // document in the result set instead of aborting the whole provider fetch.
                __result = score;
                return false;
            }
        }
    }
}
