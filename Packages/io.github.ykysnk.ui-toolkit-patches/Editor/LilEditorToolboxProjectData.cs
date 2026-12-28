using System;
using System.Collections;
using System.Collections.Generic;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEngine;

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
        private static readonly Type? AssetMarkerDataType =
            ReflectionUtils.FindType(NamespacePrefix + "AssetMarkerData");
        private static readonly Type? IconOverlayDataType =
            ReflectionUtils.FindType(NamespacePrefix + "IconOverlayData");
        private static readonly Type? UnitypackageImporterType =
            ReflectionUtils.FindType(NamespacePrefix + "UnitypackageImporter");
        private static readonly Type? UnitypackageHilighterDataType =
            ReflectionUtils.FindType(NamespacePrefix + "UnitypackageHilighter+UnitypackageHilighterData");

        internal static Dictionary<string, Color> LoadAssetMarkers()
        {
            var result = new Dictionary<string, Color>(StringComparer.Ordinal);
            if (AssetMarkerDataType == null) return result;
            try
            {
                if (!Reflect.For(AssetMarkerDataType).Property("instance").TryGet<object>(out var instance) ||
                    instance == null) return result;
                if (!Reflect.For(instance).Field("colors").TryGet<IEnumerable>(out var colors) || colors == null)
                    return result;
                foreach (var item in colors)
                {
                    if (item == null) continue;
                    if (!Reflect.For(item).Field("guid").TryGet<string>(out var guid) ||
                        string.IsNullOrEmpty(guid)) continue;
                    if (!Reflect.For(item).Field("color").TryGet<Color>(out var color)) continue;
                    result[guid!] = color;
                }
            }
            catch (Exception)
            {
                // lilEditorToolbox data is optional; an unreadable snapshot disables only the marker overlay.
            }

            return result;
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
