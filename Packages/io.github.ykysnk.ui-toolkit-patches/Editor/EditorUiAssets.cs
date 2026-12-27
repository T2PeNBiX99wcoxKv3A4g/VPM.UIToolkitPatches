using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Loads editor UI assets by stable GUID. Used by programmatic views and static providers that cannot hold a
    ///     serialized <see cref="VisualTreeAsset" /> reference.
    /// </summary>
    internal static class EditorUiAssets
    {
        internal static T? LoadByGuid<T>(string guid) where T : Object
        {
            if (string.IsNullOrEmpty(guid)) return null;
            var path = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<T>(path);
        }
    }
}
