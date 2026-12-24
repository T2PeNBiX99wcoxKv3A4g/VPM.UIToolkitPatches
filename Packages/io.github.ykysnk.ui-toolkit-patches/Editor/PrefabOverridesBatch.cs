using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal static partial class PrefabOverridesReflection
    {
        private static readonly MethodInfo? GetFileIdHintMethod =
            typeof(Unsupported).GetMethod("GetFileIDHint",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? GetOrGenerateFileIdHintMethod =
            typeof(Unsupported).GetMethod("GetOrGenerateFileIDHint",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? ReadFileContentBinaryMethod =
            typeof(FileUtil).GetMethod("ReadFileContentBinary",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? RegisterFileChangeUndoMethod =
            typeof(Undo).GetMethod("RegisterFileChangeUndo",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? GetCoupledComponentMethod =
            typeof(Component).GetMethod("GetCoupledComponent",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? GetRemovedComponentDependenciesMethod =
            typeof(PrefabUtility).GetMethod("GetRemovedComponentDependencies",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? GetAddedComponentDependenciesMethod =
            typeof(PrefabUtility).GetMethod("GetAddedComponentDependencies",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? RemoveRemovedComponentOverrideMethod =
            typeof(PrefabUtility).GetMethod("RemoveRemovedComponentOverride",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? RemoveRemovedComponentOverridesWhichAreInvalidMethod =
            typeof(PrefabUtility).GetMethod("RemoveRemovedComponentOverridesWhichAreInvalid",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo? RemoveRemovedGameObjectOverridesWhichAreNullMethod =
            typeof(PrefabUtility).GetMethod("RemoveRemovedGameObjectOverridesWhichAreNull",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private sealed class RemovalBatchItem
        {
            internal bool IsGameObject;
            internal ulong FileIdHint;
            internal ulong CoupledFileIdHint;
            internal GameObject? InstanceGameObject;
            internal Component? AssetComponent;
            internal Component? CoupledAssetComponent;
            internal Object? PrefabInstanceHandle;
            internal bool Applied;
        }

        internal static bool IsBatchRemoval(PrefabOverride? modification) =>
            modification is RemovedGameObject or RemovedComponent;

        // AddedComponent dependencies must all be part of the selection; otherwise Unity's native selected-apply
        // flow blocks the whole selection. Returning false lets that native flow show its dialog unchanged.
        internal static bool CanBatchModifications(IReadOnlyList<PrefabOverride>? modifications)
        {
            if (modifications == null || modifications.Count == 0) return true;
            HashSet<Component>? selectedAddedComponents = null;
            foreach (var modification in modifications)
            {
                if (modification is AddedComponent { instanceComponent: not null } addedComponent)
                {
                    selectedAddedComponents ??= new HashSet<Component>();
                    selectedAddedComponents.Add(addedComponent.instanceComponent);
                }
            }

            if (selectedAddedComponents == null || selectedAddedComponents.Count == 0) return true;
            foreach (var component in selectedAddedComponents)
            {
                if (!TryGetAddedComponentDependencies(component, out var dependencies)) continue;
                foreach (var dependency in dependencies)
                {
                    if (dependency == null || selectedAddedComponents.Contains(dependency)) continue;
                    return false;
                }
            }

            return true;
        }

        private static bool TryGetAddedComponentDependencies(Component component,
            out List<Component> dependencies)
        {
            dependencies = new List<Component>();
            if (GetAddedComponentDependenciesMethod == null || component == null) return false;
            var operationType = ReflectionUtils.FindType("UnityEditor.PrefabUtility+OverrideOperation");
            if (operationType == null) return false;
            try
            {
                var operation = Enum.Parse(operationType, "Apply");
                var result = GetAddedComponentDependenciesMethod.Invoke(null,
                    new object[] { component, operation });
                if (result is IEnumerable enumerable)
                {
                    foreach (var item in enumerable)
                        if (item is Component dependency && dependency != null) dependencies.Add(dependency);
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Removing many objects/components with the native one-by-one path loads, edits and saves the whole prefab
        // file once per removed item. Doing the whole contiguous removal batch inside one LoadPrefabContents scope
        // keeps every removal in one file write while preserving the candidate validation and override cleanup.
        internal static bool ApplyRemovalBatch(IReadOnlyList<PrefabOverride> modifications, string assetPath)
        {
            if (modifications.Count == 0 || string.IsNullOrEmpty(assetPath)) return false;

            var items = new List<RemovalBatchItem>(modifications.Count);
            var selectedAssetComponents = new HashSet<Component>();
            var gameObjectRoots = new HashSet<GameObject>();
            var componentHandles = new HashSet<Object>();

            foreach (var modification in modifications)
            {
                if (modification is RemovedGameObject removedGameObject)
                {
                    var assetObject = ResolveApplyTargetAssetObject(modification, assetPath) as GameObject;
                    if (assetObject == null || assetObject.transform.root == assetObject.transform)
                    {
                        Utils.LogWarning(nameof(PrefabOverridesReflection),
                            $"Removed GameObject target is invalid for '{assetPath}'.");
                        continue;
                    }

                    var instanceParent = removedGameObject.parentOfRemovedGameObjectInInstance;
                    var handle = instanceParent != null ? PrefabUtility.GetPrefabInstanceHandle(instanceParent) : null;
                    var outermostRoot = instanceParent != null
                        ? PrefabUtility.GetOutermostPrefabInstanceRoot(instanceParent)
                        : null;
                    items.Add(new RemovalBatchItem
                    {
                        IsGameObject = true,
                        FileIdHint = GetFileIdHint(assetObject),
                        PrefabInstanceHandle = handle
                    });
                    if (outermostRoot != null) gameObjectRoots.Add(outermostRoot);
                }
                else if (modification is RemovedComponent removedComponent)
                {
                    var instanceGameObject = removedComponent.containingInstanceGameObject;
                    var assetComponent = ResolveApplyTargetAssetObject(modification, assetPath) as Component;
                    if (assetComponent == null)
                    {
                        Utils.LogWarning(nameof(PrefabOverridesReflection),
                            $"Removed Component target is invalid for '{assetPath}'.");
                        continue;
                    }

                    selectedAssetComponents.Add(assetComponent);
                    var coupledComponent = GetCoupledComponent(assetComponent);
                    if (coupledComponent != null) selectedAssetComponents.Add(coupledComponent);
                    var handle = instanceGameObject != null
                        ? PrefabUtility.GetPrefabInstanceHandle(instanceGameObject)
                        : null;
                    items.Add(new RemovalBatchItem
                    {
                        IsGameObject = false,
                        FileIdHint = GetFileIdHint(assetComponent),
                        CoupledFileIdHint = coupledComponent != null ? GetFileIdHint(coupledComponent) : 0UL,
                        InstanceGameObject = instanceGameObject,
                        AssetComponent = assetComponent,
                        CoupledAssetComponent = coupledComponent,
                        PrefabInstanceHandle = handle
                    });
                    if (handle != null) componentHandles.Add(handle);
                }
            }

            if (items.Count == 0) return false;

            // Removed components can depend on other removed components through RequireComponent. Native apply blocks
            // the selection when a dependency is not selected; let the individual fallback show Unity's dialog then.
            foreach (var item in items)
            {
                if (item.IsGameObject || item.AssetComponent == null || item.InstanceGameObject == null) continue;
                if (!TryGetRemovedComponentDependencies(item.AssetComponent, item.InstanceGameObject,
                        out var dependencies) || dependencies.Count == 0)
                    continue;
                foreach (var dependency in dependencies)
                {
                    if (dependency == null || selectedAssetComponents.Contains(dependency)) continue;
                    return false;
                }
            }

            foreach (var root in gameObjectRoots)
            {
                if (root == null) continue;
                Undo.RegisterFullObjectHierarchyUndo(root, "Apply Prefab removed GameObject");
            }

            foreach (var handle in componentHandles)
            {
                if (handle == null) continue;
                Undo.RegisterCompleteObjectUndo(handle, "Apply Prefab removed component");
            }

            var before = ReadFileContentBinary(assetPath);
            GameObject? contentsRoot = null;
            var saved = false;
            try
            {
                contentsRoot = PrefabUtility.LoadPrefabContents(assetPath);
                if (contentsRoot == null)
                {
                    Utils.LogWarning(nameof(PrefabOverridesReflection),
                        $"Failed to load prefab contents for '{assetPath}'.");
                    return false;
                }

                var lookup = BuildFileIdLookup(contentsRoot);
                foreach (var item in items)
                {
                    if (item.IsGameObject)
                    {
                        if (lookup.TryGetValue(item.FileIdHint, out var value) &&
                            value is GameObject gameObject && gameObject != null &&
                            gameObject != contentsRoot)
                        {
                            Object.DestroyImmediate(gameObject);
                            item.Applied = true;
                        }

                        continue;
                    }

                    if (!lookup.TryGetValue(item.FileIdHint, out var componentValue) ||
                        componentValue is not Component component || component == null)
                        continue;

                    Object.DestroyImmediate(component);
                    if (item.CoupledFileIdHint != 0UL &&
                        lookup.TryGetValue(item.CoupledFileIdHint, out var coupledValue) &&
                        coupledValue is Component coupled && coupled != null)
                        Object.DestroyImmediate(coupled);
                    item.Applied = true;

                    if (item.InstanceGameObject != null && item.AssetComponent != null)
                        InvokeRemoveRemovedComponentOverride(item.InstanceGameObject, item.AssetComponent);
                    if (item.InstanceGameObject != null && item.CoupledAssetComponent != null)
                        InvokeRemoveRemovedComponentOverride(item.InstanceGameObject, item.CoupledAssetComponent);
                }

                if (items.Exists(item => item.Applied))
                {
                    saved = PrefabUtility.SaveAsPrefabAsset(contentsRoot, assetPath) != null;
                }
            }
            catch (Exception e)
            {
                Utils.LogWarning(nameof(PrefabOverridesReflection),
                    $"Failed to apply prefab override batch to '{assetPath}': {e.Message}");
            }
            finally
            {
                if (contentsRoot != null) PrefabUtility.UnloadPrefabContents(contentsRoot);
            }

            if (!saved) return false;

            RegisterFileChangeUndo(assetPath, before);

            var cleanedGameObjectHandles = new HashSet<Object>();
            var cleanedComponentHandles = new HashSet<Object>();
            foreach (var item in items)
            {
                if (!item.Applied || item.PrefabInstanceHandle == null) continue;
                if (item.IsGameObject) cleanedGameObjectHandles.Add(item.PrefabInstanceHandle);
                else cleanedComponentHandles.Add(item.PrefabInstanceHandle);
            }

            foreach (var handle in cleanedGameObjectHandles)
                InvokeCleanup(RemoveRemovedGameObjectOverridesWhichAreNullMethod, handle);
            foreach (var handle in cleanedComponentHandles)
                InvokeCleanup(RemoveRemovedComponentOverridesWhichAreInvalidMethod, handle);

            return true;
        }

        private static ulong GetFileIdHint(Object obj)
        {
            try
            {
                return GetFileIdHintMethod?.Invoke(null, new object[] { obj }) is ulong hint ? hint : 0UL;
            }
            catch (Exception)
            {
                return 0UL;
            }
        }

        private static ulong GetOrGenerateFileIdHint(Object obj)
        {
            try
            {
                return GetOrGenerateFileIdHintMethod?.Invoke(null, new object[] { obj }) is ulong hint ? hint : 0UL;
            }
            catch (Exception)
            {
                return 0UL;
            }
        }

        private static Dictionary<ulong, Object> BuildFileIdLookup(GameObject root)
        {
            var lookup = new Dictionary<ulong, Object>();
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform == null) continue;
                var gameObject = transform.gameObject;
                lookup[GetOrGenerateFileIdHint(gameObject)] = gameObject;
                foreach (var component in gameObject.GetComponents<Component>())
                {
                    if (component == null) continue;
                    lookup[GetOrGenerateFileIdHint(component)] = component;
                }
            }

            return lookup;
        }

        private static Component? GetCoupledComponent(Component component)
        {
            try
            {
                return GetCoupledComponentMethod?.Invoke(component, null) as Component;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryGetRemovedComponentDependencies(Component assetComponent,
            GameObject instanceGameObject, out List<Component> dependencies)
        {
            dependencies = new List<Component>();
            if (GetRemovedComponentDependenciesMethod == null || assetComponent == null ||
                instanceGameObject == null)
                return false;
            var operationType = ReflectionUtils.FindType("UnityEditor.PrefabUtility+OverrideOperation");
            if (operationType == null) return false;
            try
            {
                var operation = Enum.Parse(operationType, "Apply");
                var result = GetRemovedComponentDependenciesMethod.Invoke(null,
                    new object[] { assetComponent, instanceGameObject, operation });
                if (result is IEnumerable enumerable)
                {
                    foreach (var item in enumerable)
                        if (item is Component dependency && dependency != null) dependencies.Add(dependency);
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static byte[]? ReadFileContentBinary(string assetPath)
        {
            if (ReadFileContentBinaryMethod == null || string.IsNullOrEmpty(assetPath)) return null;
            try
            {
                var arguments = new object?[] { assetPath, null, null };
                return ReadFileContentBinaryMethod.Invoke(null, arguments) is bool ok && ok
                    ? arguments[1] as byte[]
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void RegisterFileChangeUndo(string assetPath, byte[]? before)
        {
            if (before == null || RegisterFileChangeUndoMethod == null) return;
            var after = ReadFileContentBinary(assetPath);
            if (after == null) return;
            try
            {
                var guid = AssetDatabase.GUIDFromAssetPath(assetPath);
                RegisterFileChangeUndoMethod.Invoke(null, new object[] { guid, before, after });
            }
            catch (Exception)
            {
                // Undo registration is best effort; the apply itself already succeeded.
            }
        }

        private static void InvokeRemoveRemovedComponentOverride(GameObject instanceGameObject,
            Component assetComponent)
        {
            try
            {
                RemoveRemovedComponentOverrideMethod?.Invoke(null, new object[] { instanceGameObject, assetComponent });
            }
            catch (Exception)
            {
                // The invalid-override cleanup after saving still removes stale entries.
            }
        }

        private static void InvokeCleanup(MethodInfo? method, Object handle)
        {
            if (method == null || handle == null) return;
            try
            {
                method.Invoke(null, new object[] { handle });
            }
            catch (Exception)
            {
                // Cleanup failure only leaves the scene override list slightly stale until refresh.
            }
        }
    }
}
