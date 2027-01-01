using System;
using System.Collections.Generic;
using System.Linq;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal static class NestedPrefabUnpacker
    {
        private const string UndoName = "Unpack Nested Prefab";
        private static bool _copyWarningLogged;

        internal static bool IsNestedPrefabInstanceRoot(GameObject? gameObject)
        {
            if (gameObject == null || EditorApplication.isPlayingOrWillChangePlaymode) return false;
            if (EditorUtility.IsPersistent(gameObject)) return false;
            if (PrefabUtility.GetPrefabInstanceStatus(gameObject) != PrefabInstanceStatus.Connected) return false;
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject) || PrefabUtility.IsPartOfPrefabAsset(gameObject))
                return false;
            return PrefabUtility.IsAnyPrefabInstanceRoot(gameObject) &&
                   !PrefabUtility.IsOutermostPrefabInstanceRoot(gameObject);
        }

        internal static bool HasNestedPrefabInstanceRoot(GameObject[]? gameObjects)
        {
            if (gameObjects == null) return false;
            foreach (var gameObject in gameObjects)
                if (IsNestedPrefabInstanceRoot(gameObject))
                    return true;
            return false;
        }

        internal static void Unpack(GameObject target, PrefabUnpackMode mode, InteractionMode interactionMode)
        {
            if (!IsNestedPrefabInstanceRoot(target)) return;

            var userAction = interactionMode == InteractionMode.UserAction;
            var undoGroup = -1;
            if (userAction)
            {
                Undo.IncrementCurrentGroup();
                undoGroup = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName(UndoName);
            }

            GameObject? fresh = null;
            try
            {
                fresh = RebuildAndUnpack(target, mode, userAction);
                if (userAction)
                {
                    Undo.RegisterCreatedObjectUndo(fresh, UndoName);
                    Undo.DestroyObjectImmediate(target);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(target);
                }
            }
            catch (Exception exception)
            {
                if (fresh != null) UnityEngine.Object.DestroyImmediate(fresh);
                throw new InvalidOperationException("Failed to unpack nested prefab instance: " + exception.Message,
                    exception);
            }
            finally
            {
                if (userAction && undoGroup >= 0) Undo.CollapseUndoOperations(undoGroup);
            }
        }

        private static GameObject RebuildAndUnpack(GameObject target, PrefabUnpackMode mode, bool userAction)
        {
            var source = ResolveSourcePrefabRoot(target);
            if (source == null)
                throw new InvalidOperationException("The source prefab asset for '" + target.name + "' was not found.");

            var scene = target.scene;
            if (!scene.IsValid()) throw new InvalidOperationException("The target prefab instance is not in a scene.");

            var parent = target.transform.parent;
            if (parent == null)
                throw new InvalidOperationException("The target prefab instance has no parent to unpack into.");

            var siblingIndex = target.transform.GetSiblingIndex();
            var fresh = (GameObject)PrefabUtility.InstantiatePrefab(source, scene);
            if (fresh.transform.parent != null) fresh.transform.SetParent(null, false);

            try
            {
                var freshObjects = new List<UnityEngine.Object>();
                var freshGameObjects = new List<GameObject>();
                var freshBySource = new Dictionary<UnityEngine.Object, UnityEngine.Object>();
                var freshByPath = new Dictionary<string, GameObject>();
                var freshRootTransform = fresh.transform;
                foreach (var transform in fresh.GetComponentsInChildren<Transform>(true))
                {
                    var go = transform.gameObject;
                    freshGameObjects.Add(go);
                    freshByPath[RelativeKey(transform, freshRootTransform)] = go;
                    RegisterFreshObject(freshBySource, freshObjects, go);
                    foreach (var component in go.GetComponents<Component>())
                        if (component != null)
                            RegisterFreshObject(freshBySource, freshObjects, component);
                }

                var targetGameObjects = target.GetComponentsInChildren<Transform>(true)
                    .Select(t => t.gameObject).ToList();
                var oldToNew = new Dictionary<UnityEngine.Object, UnityEngine.Object>();
                var matchedFresh = new HashSet<UnityEngine.Object>();

                foreach (var go in targetGameObjects)
                {
                    var key = SourceKey(go);
                    if (key != null && freshBySource.TryGetValue(key, out var mappedGo))
                    {
                        oldToNew[go] = mappedGo;
                        matchedFresh.Add(mappedGo);
                    }

                    foreach (var component in go.GetComponents<Component>())
                    {
                        if (component == null) continue;
                        var componentKey = SourceKey(component);
                        if (componentKey != null && freshBySource.TryGetValue(componentKey, out var mappedComponent))
                        {
                            oldToNew[component] = mappedComponent;
                            matchedFresh.Add(mappedComponent);
                        }
                    }
                }

                var targetRootTransform = target.transform;
                foreach (var go in targetGameObjects)
                {
                    if (oldToNew.ContainsKey(go)) continue;
                    if (!freshByPath.TryGetValue(RelativeKey(go.transform, targetRootTransform), out var mappedGo)) continue;
                    if (matchedFresh.Contains(mappedGo)) continue;

                    oldToNew[go] = mappedGo;
                    matchedFresh.Add(mappedGo);
                    if (!oldToNew.ContainsKey(go.transform))
                    {
                        oldToNew[go.transform] = mappedGo.transform;
                        matchedFresh.Add(mappedGo.transform);
                    }

                    var targetComponents = go.GetComponents<Component>();
                    var freshComponents = mappedGo.GetComponents<Component>();
                    foreach (var targetComponent in targetComponents)
                    {
                        if (targetComponent == null || oldToNew.ContainsKey(targetComponent)) continue;
                        var match = freshComponents.FirstOrDefault(c => c != null &&
                                                                       c.GetType() == targetComponent.GetType() &&
                                                                       !matchedFresh.Contains(c));
                        if (match == null) continue;
                        oldToNew[targetComponent] = match;
                        matchedFresh.Add(match);
                    }
                }

                if (!oldToNew.ContainsKey(target) || oldToNew[target] is not GameObject freshRoot)
                    throw new InvalidOperationException("Could not match the nested prefab instance to its source prefab.");

                PrefabUtility.UnpackPrefabInstance(freshRoot, mode, InteractionMode.AutomatedAction);

                RemoveUnmatchedFreshObjects(freshRoot, freshGameObjects, freshObjects, matchedFresh);
                CloneAddedTargetObjects(targetGameObjects, oldToNew, out var addedClones);
                AddMissingComponents(targetGameObjects, oldToNew, addedClones);
                CopyTargetState(targetGameObjects, oldToNew, addedClones);
                ApplySiblingOrder(targetGameObjects, oldToNew);
                RemapReferencesInHierarchy(freshRoot, oldToNew, false);
                freshRoot.transform.SetParent(parent, false);
                freshRoot.transform.SetSiblingIndex(siblingIndex);
                RemapExternalReferences(target, freshRoot, oldToNew, userAction);
                return freshRoot;
            }
            catch
            {
                if (fresh != null) UnityEngine.Object.DestroyImmediate(fresh);
                throw;
            }
        }

        private static GameObject? ResolveSourcePrefabRoot(GameObject target)
        {
            if (Reflect.For(typeof(PrefabUtility))
                    .Method("GetOriginalSourceOrVariantRoot", target)
                    .TryInvoke(out var result) && result is GameObject variantRoot)
                return variantRoot;
            return PrefabUtility.GetCorrespondingObjectFromOriginalSource(target);
        }

        private static UnityEngine.Object? SourceKey(UnityEngine.Object obj)
        {
            var key = PrefabUtility.GetCorrespondingObjectFromOriginalSource(obj);
            return key != null ? key : PrefabUtility.GetCorrespondingObjectFromSource(obj);
        }

        private static void RegisterFreshObject(Dictionary<UnityEngine.Object, UnityEngine.Object> freshBySource,
            List<UnityEngine.Object> freshObjects, UnityEngine.Object obj)
        {
            freshObjects.Add(obj);
            var key = SourceKey(obj);
            if (key != null && !freshBySource.ContainsKey(key)) freshBySource[key] = obj;
        }

        private static string RelativeKey(Transform transform, Transform root)
        {
            if (transform == root) return string.Empty;
            var parts = new List<string>();
            for (var current = transform; current != null && current != root; current = current.parent)
            {
                var index = 0;
                if (current.parent != null)
                {
                    for (var i = 0; i < current.parent.childCount; i++)
                    {
                        var sibling = current.parent.GetChild(i);
                        if (sibling == current) break;
                        if (sibling.name == current.name) index++;
                    }
                }

                parts.Add(current.name + "#" + index);
            }

            parts.Reverse();
            return string.Join("/", parts);
        }

        private static void RemoveUnmatchedFreshObjects(GameObject freshRoot, List<GameObject> freshGameObjects,
            List<UnityEngine.Object> freshObjects, HashSet<UnityEngine.Object> matchedFresh)
        {
            foreach (var go in freshGameObjects)
            {
                if (go == null || go == freshRoot || matchedFresh.Contains(go)) continue;
                var parent = go.transform.parent;
                var ancestorUnmatched = false;
                while (parent != null)
                {
                    if (parent.gameObject != freshRoot && !matchedFresh.Contains(parent.gameObject))
                    {
                        ancestorUnmatched = true;
                        break;
                    }

                    parent = parent.parent;
                }

                if (!ancestorUnmatched) UnityEngine.Object.DestroyImmediate(go);
            }

            foreach (var obj in freshObjects)
            {
                if (obj == null || obj is GameObject || obj is Transform) continue;
                var component = (Component)obj;
                if (component == null || matchedFresh.Contains(component)) continue;
                UnityEngine.Object.DestroyImmediate(component);
            }
        }

        private static void CloneAddedTargetObjects(List<GameObject> targetGameObjects,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, out HashSet<GameObject> addedClones)
        {
            addedClones = new HashSet<GameObject>();
            foreach (var oldGo in targetGameObjects)
            {
                if (addedClones.Contains(oldGo) || oldToNew.ContainsKey(oldGo)) continue;
                var oldParent = oldGo.transform.parent;
                if (oldParent == null || !oldToNew.TryGetValue(oldParent.gameObject, out var newParentObj) ||
                    newParentObj is not GameObject newParent) continue;

                var clone = UnityEngine.Object.Instantiate(oldGo, newParent.transform, false);
                clone.name = oldGo.name;
                MapCloneTree(oldGo, clone, oldToNew, addedClones);
            }
        }

        private static void MapCloneTree(GameObject oldRoot, GameObject newRoot,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, HashSet<GameObject> addedClones)
        {
            oldToNew[oldRoot] = newRoot;
            addedClones.Add(oldRoot);
            var oldComponents = oldRoot.GetComponents<Component>();
            var newComponents = newRoot.GetComponents<Component>();
            for (var i = 0; i < oldComponents.Length && i < newComponents.Length; i++)
                if (oldComponents[i] != null && newComponents[i] != null)
                    oldToNew[oldComponents[i]] = newComponents[i];

            for (var i = 0; i < oldRoot.transform.childCount && i < newRoot.transform.childCount; i++)
                MapCloneTree(oldRoot.transform.GetChild(i).gameObject, newRoot.transform.GetChild(i).gameObject,
                    oldToNew, addedClones);
        }

        private static void AddMissingComponents(List<GameObject> targetGameObjects,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, HashSet<GameObject> addedClones)
        {
            foreach (var oldGo in targetGameObjects)
            {
                if (addedClones.Contains(oldGo) || !oldToNew.TryGetValue(oldGo, out var newGoObj) ||
                    newGoObj is not GameObject newGo) continue;
                foreach (var oldComponent in oldGo.GetComponents<Component>())
                {
                    if (oldComponent == null || oldToNew.ContainsKey(oldComponent)) continue;
                    var type = oldComponent.GetType();
                    if (typeof(Transform).IsAssignableFrom(type)) continue;
                    try
                    {
                        var added = newGo.AddComponent(type);
                        if (added != null) oldToNew[oldComponent] = added;
                    }
                    catch (Exception exception)
                    {
                        WarnCopyFailure(type + ": " + exception.Message);
                    }
                }
            }
        }

        private static void CopyTargetState(List<GameObject> targetGameObjects,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, HashSet<GameObject> addedClones)
        {
            foreach (var oldGo in targetGameObjects)
            {
                if (addedClones.Contains(oldGo) || !oldToNew.TryGetValue(oldGo, out var newGoObj) ||
                    newGoObj is not GameObject newGo) continue;
                newGo.name = oldGo.name;
                newGo.SetActive(oldGo.activeSelf);
                newGo.layer = oldGo.layer;
                newGo.tag = oldGo.tag;
                GameObjectUtility.SetStaticEditorFlags(newGo, GameObjectUtility.GetStaticEditorFlags(oldGo));

                foreach (var oldComponent in oldGo.GetComponents<Component>())
                {
                    if (oldComponent == null || !oldToNew.TryGetValue(oldComponent, out var newComponentObj) ||
                        newComponentObj is not Component newComponent) continue;
                    try
                    {
                        EditorUtility.CopySerialized(oldComponent, newComponent);
                    }
                    catch (Exception exception)
                    {
                        WarnCopyFailure(oldComponent.GetType() + ": " + exception.Message);
                    }
                }
            }
        }

        private static void ApplySiblingOrder(List<GameObject> targetGameObjects,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew)
        {
            foreach (var oldGo in targetGameObjects)
            {
                if (!oldToNew.TryGetValue(oldGo, out var newGoObj) || newGoObj is not GameObject newGo) continue;
                var oldTransform = oldGo.transform;
                var newTransform = newGo.transform;
                for (var i = 0; i < oldTransform.childCount; i++)
                {
                    var oldChild = oldTransform.GetChild(i).gameObject;
                    if (oldToNew.TryGetValue(oldChild, out var newChildObj) &&
                        newChildObj is GameObject newChild && newChild.transform.parent == newTransform)
                        newChild.transform.SetSiblingIndex(i);
                }
            }
        }

        private static void RemapReferencesInHierarchy(GameObject root,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, bool recordUndo)
        {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                foreach (var component in transform.gameObject.GetComponents<Component>())
                {
                    if (component == null || component is Transform) continue;
                    RemapComponentReferences(component, oldToNew, recordUndo);
                }
        }

        private static void RemapExternalReferences(GameObject oldTarget, GameObject newRoot,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, bool recordUndo)
        {
            var oldTransform = oldTarget.transform;
            var newTransform = newRoot.transform;
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !scene.IsValid()) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var component in root.GetComponentsInChildren<Component>(true))
                    {
                        if (component == null || component is Transform) continue;
                        if (component.transform.IsChildOf(oldTransform) || component.transform.IsChildOf(newTransform))
                            continue;
                        RemapComponentReferences(component, oldToNew, recordUndo);
                    }
                }
            }
        }

        private static void RemapComponentReferences(Component component,
            Dictionary<UnityEngine.Object, UnityEngine.Object> oldToNew, bool recordUndo)
        {
            try
            {
                var serialized = new SerializedObject(component);
                var iterator = serialized.GetIterator();
                var changed = false;
                while (iterator.Next(true))
                {
                    if (iterator.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var value = iterator.objectReferenceValue;
                    if (value == null || !oldToNew.TryGetValue(value, out var replacement) || replacement == null)
                        continue;
                    iterator.objectReferenceValue = replacement;
                    changed = true;
                }

                if (!changed) return;
                if (recordUndo) serialized.ApplyModifiedProperties();
                else serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            catch (Exception exception)
            {
                WarnCopyFailure(component.GetType() + ": " + exception.Message);
            }
        }

        private static void WarnCopyFailure(string message)
        {
            if (_copyWarningLogged) return;
            _copyWarningLogged = true;
            Utils.LogWarning(nameof(NestedPrefabUnpacker),
                "Some values could not be copied while unpacking nested prefab: " + message);
        }
    }
}
