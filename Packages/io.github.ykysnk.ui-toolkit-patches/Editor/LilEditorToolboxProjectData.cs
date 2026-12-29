using System;
using System.Collections;
using System.Collections.Generic;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

#if UITP_LIL_EDITOR_TOOLBOX
namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Read-only access to lilEditorToolbox's existing project data (asset marker colors, icon overlay textures and
    ///     the selected imported unitypackage). UI Toolkit Patches renders these features itself; this bridge only reads
    ///     the data the user already maintains in lilEditorToolbox so existing customizations keep working. Missing or
    ///     malformed lilEditorToolbox data simply produces an empty snapshot.
    /// </summary>
    internal static class LilEditorToolboxProjectData
    {
        private const string NamespacePrefix = "jp.lilxyzw.editortoolbox.";
        private static readonly Type? IconOverlayDataType =
            ReflectionUtils.FindType(NamespacePrefix + "IconOverlayData");
        private static readonly Type? AssetMarkerButtonType =
            ReflectionUtils.FindType(NamespacePrefix + "AssetMarkerData+AssetMarkerButton");
        private static readonly Type? ProjectToolbarExtensionType =
            ReflectionUtils.FindType(NamespacePrefix + "ProjectToolbarExtension");
        private static DisplayStyle? _savedMarkerButtonDisplay;
        private static readonly Type? UnitypackageImporterType =
            ReflectionUtils.FindType(NamespacePrefix + "UnitypackageImporter");
        private static readonly Type? UnitypackageHilighterDataType =
            ReflectionUtils.FindType(NamespacePrefix + "UnitypackageHilighter+UnitypackageHilighterData");
        private static readonly Type? UnitypackageHilighterType =
            ReflectionUtils.FindType(NamespacePrefix + "UnitypackageHilighter");

        internal static void SyncAssetMarkerToolbar(bool rewriteActive)
        {
            if (AssetMarkerButtonType != null)
            {
                try
                {
                    if (Reflect.For(AssetMarkerButtonType).Field("button").TryGet<VisualElement>(out var button) &&
                        button != null)
                    {
                        if (rewriteActive)
                        {
                            _savedMarkerButtonDisplay ??= button.resolvedStyle.display;
                            if (button.style.display.value != DisplayStyle.None)
                                button.style.display = DisplayStyle.None;
                        }
                        else if (_savedMarkerButtonDisplay.HasValue)
                        {
                            button.style.display = _savedMarkerButtonDisplay.Value;
                            _savedMarkerButtonDisplay = null;
                        }
                    }
                }
                catch (Exception)
                {
                    // Toolbar replacement is best-effort; the UI Toolkit button still works independently.
                }
            }

            if (ProjectToolbarExtensionType != null)
            {
                try
                {
                    if (Reflect.For(ProjectToolbarExtensionType).Field("root").TryGet<VisualElement>(out var root) &&
                        root != null)
                    {
                        root.style.marginLeft = 36f;
                        root.style.display = rewriteActive ? DisplayStyle.None : DisplayStyle.Flex;
                    }
                }
                catch (Exception)
                {
                    // Ignore lilEditorToolbox toolbar layout changes.
                }
            }
        }

        internal static Dictionary<string, Texture> LoadIconOverlays()
        {
            var result = new Dictionary<string, Texture>(StringComparer.Ordinal);
            if (IconOverlayDataType == null) return result;
            try
            {
                if (!Reflect.For(IconOverlayDataType).Property("Dic").TryGet<IDictionary>(out var textures) ||
                    textures == null) return result;
                foreach (DictionaryEntry pair in textures)
                {
                    if (pair.Key is not string guid || string.IsNullOrEmpty(guid)) continue;
                    if (pair.Value is not Texture texture || texture == null) continue;
                    result[guid] = texture;
                }
            }
            catch (Exception)
            {
                // The overlay cache builds textures lazily; ignore failures from missing shaders or data.
            }

            return result;
        }

        internal static string GetSelectedUnitypackageName()
        {
            if (UnitypackageHilighterDataType == null) return string.Empty;
            try
            {
                if (!Reflect.For(UnitypackageHilighterDataType).Property("instance").TryGet<object>(out var instance) ||
                    instance == null) return string.Empty;
                if (!Reflect.For(instance).Field("target").TryGet<string>(out var target) ||
                    string.IsNullOrEmpty(target)) return string.Empty;
                return target!;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        internal static List<string> LoadUnitypackageNames()
        {
            var names = new List<string>();
            if (UnitypackageImporterType == null) return names;
            try
            {
                if (!Reflect.For(UnitypackageImporterType).Property("instance").TryGet<object>(out var instance) ||
                    instance == null) return names;
                if (!Reflect.For(instance).Field("importedAssets").TryGet<IEnumerable>(out var imported) ||
                    imported == null) return names;
                foreach (var item in imported)
                {
                    if (item == null) continue;
                    if (!Reflect.For(item).Field("name").TryGet<string>(out var name) ||
                        string.IsNullOrEmpty(name)) continue;
                    if (!names.Contains(name!)) names.Add(name!);
                }
            }
            catch (Exception)
            {
                // lilEditorToolbox import history is optional.
            }

            if (names.Count == 0) names.Add("None");
            return names;
        }

        internal static bool SelectUnitypackage(string name)
        {
            if (UnitypackageHilighterType == null) return false;
            try
            {
                return Reflect.For(UnitypackageHilighterType).Method("UpdateGUIDs", name).TryInvoke(out _);
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static void LoadUnitypackageHighlight(out string packageName, out HashSet<string> guids)
        {
            packageName = GetSelectedUnitypackageName();
            guids = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(packageName) || packageName == "None" ||
                UnitypackageImporterType == null) return;
            try
            {
                if (!Reflect.For(UnitypackageImporterType).Property("instance").TryGet<object>(out var instance) ||
                    instance == null) return;
                if (!Reflect.For(instance).Field("importedAssets").TryGet<IEnumerable>(out var imported) ||
                    imported == null) return;
                foreach (var item in imported)
                {
                    if (item == null) continue;
                    if (!Reflect.For(item).Field("name").TryGet<string>(out var name) ||
                        !string.Equals(name, packageName, StringComparison.Ordinal)) continue;
                    if (!Reflect.For(item).Field("guids").TryGet<IEnumerable>(out var list) || list == null) return;
                    foreach (var guid in list)
                    {
                        if (guid is string value && !string.IsNullOrEmpty(value)) guids.Add(value);
                    }

                    return;
                }
            }
            catch (Exception)
            {
                // The unitypackage highlighter is optional.
            }
        }
    }
}

#else
namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal static class LilEditorToolboxProjectData
    {
        internal static void SyncAssetMarkerToolbar(bool rewriteActive)
        {
        }

        internal static Dictionary<string, Texture> LoadIconOverlays() =>
            new(StringComparer.Ordinal);

        internal static string GetSelectedUnitypackageName() => string.Empty;

        internal static List<string> LoadUnitypackageNames() => new() { "None" };

        internal static bool SelectUnitypackage(string name) => false;

        internal static void LoadUnitypackageHighlight(out string packageName, out HashSet<string> guids)
        {
            packageName = string.Empty;
            guids = new HashSet<string>(StringComparer.Ordinal);
        }
    }
}
#endif
