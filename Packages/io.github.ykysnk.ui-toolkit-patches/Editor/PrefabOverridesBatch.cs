using System;
using System.Collections;
using System.Collections.Generic;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal static partial class PrefabOverridesReflection
    {
        private delegate bool ReadFileContentBinaryDelegate(string path, out byte[]? content, out string? error);

        private static readonly ReadFileContentBinaryDelegate? ReadFileContentBinaryFunc =
            CreateReadFileContentBinaryDelegate();

        private static ReadFileContentBinaryDelegate? CreateReadFileContentBinaryDelegate()
        {
            try
            {
                return ReflectionWrapper.GetDelegate<ReadFileContentBinaryDelegate>(typeof(FileUtil),
                    "ReadFileContentBinary", typeof(string), typeof(byte[]).MakeByRefType(),
                    typeof(string).MakeByRefType());
            }
            catch (Exception)
            {
                return null;
            }
        }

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
            if (component == null) return false;
            var operationType = ReflectionUtils.FindType("UnityEditor.PrefabUtility+OverrideOperation");
            if (operationType == null) return false;
            try
            {
                var operation = Enum.Parse(operationType, "Apply");
                var method = Reflect.For(typeof(PrefabUtility))
                    .Method("GetAddedComponentDependencies", component, operation);
                if (!method.Exists) return false;
                if (method.Invoke() is IEnumerable enumerable)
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
                InvokeCleanup("RemoveRemovedGameObjectOverridesWhichAreNull", handle);
            foreach (var handle in cleanedComponentHandles)
                InvokeCleanup("RemoveRemovedComponentOverridesWhichAreInvalid", handle);

            return true;
        }

        private static ulong GetFileIdHint(Object obj)
        {
            try
            {
                return Reflect.For(typeof(Unsupported)).Method("GetFileIDHint", obj)
                    .TryInvoke<ulong>(out var hint) ? hint : 0UL;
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
                return Reflect.For(typeof(Unsupported)).Method("GetOrGenerateFileIDHint", obj)
                    .TryInvoke<ulong>(out var hint) ? hint : 0UL;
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
                return Reflect.For(component).Method("GetCoupledComponent").TryInvoke<Component>(out var coupled)
                    ? coupled
                    : null;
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
            if (assetComponent == null || instanceGameObject == null) return false;
            var operationType = ReflectionUtils.FindType("UnityEditor.PrefabUtility+OverrideOperation");
            if (operationType == null) return false;
            try
            {
                var operation = Enum.Parse(operationType, "Apply");
                var method = Reflect.For(typeof(PrefabUtility))
                    .Method("GetRemovedComponentDependencies", assetComponent, instanceGameObject, operation);
                if (!method.Exists) return false;
                if (method.Invoke() is IEnumerable enumerable)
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
            if (ReadFileContentBinaryFunc == null || string.IsNullOrEmpty(assetPath)) return null;
            try
            {
                return ReadFileContentBinaryFunc(assetPath, out var content, out _) ? content : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void RegisterFileChangeUndo(string assetPath, byte[]? before)
        {
            if (before == null) return;
            var after = ReadFileContentBinary(assetPath);
            if (after == null) return;
            try
            {
                var guid = AssetDatabase.GUIDFromAssetPath(assetPath);
                Reflect.For(typeof(Undo)).Method("RegisterFileChangeUndo", guid, before, after)
                    .TryInvoke(out _);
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
                Reflect.For(typeof(PrefabUtility))
                    .Method("RemoveRemovedComponentOverride", instanceGameObject, assetComponent)
                    .TryInvoke(out _);
            }
            catch (Exception)
            {
                // The invalid-override cleanup after saving still removes stale entries.
            }
        }

        private static void InvokeCleanup(string methodName, Object handle)
        {
            if (string.IsNullOrEmpty(methodName) || handle == null) return;
            try
            {
                Reflect.For(typeof(PrefabUtility)).Method(methodName, handle).TryInvoke(out _);
            }
            catch (Exception)
            {
                // Cleanup failure only leaves the scene override list slightly stale until refresh.
            }
        }
    }
}
