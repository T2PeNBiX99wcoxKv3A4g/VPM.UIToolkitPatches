using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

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

        /// <summary>
        ///     Instantiates a UXML layout whose root is a plain container. The template container returned by
        ///     <see cref="VisualTreeAsset.CloneTree()" /> owns the stylesheet, so the UXML root's classes and children are
        ///     flattened into it to avoid an extra nested layout element. Do not use for UXML rooted at an interactive
        ///     control such as a ScrollView.
        /// </summary>
        internal static VisualElement? InstantiateByGuid(string guid)
        {
            var template = LoadByGuid<VisualTreeAsset>(guid);
            if (template == null) return null;

            var container = template.CloneTree();
            if (container.childCount != 1) return container;

            var content = container[0];
            container.name = content.name;
            foreach (var className in content.GetClasses()) container.AddToClassList(className);
            while (content.childCount > 0)
            {
                var child = content[0];
                child.RemoveFromHierarchy();
                container.Add(child);
            }
            content.RemoveFromHierarchy();
            return container;
        }
    }
}
