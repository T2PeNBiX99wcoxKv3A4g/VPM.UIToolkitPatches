using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Reflection glue for Unity's internal Prefab Overrides windows. The UI Toolkit views mirror the internal data
    ///     of these Unity windows instead of recreating the override rules, so they stay in sync with the editor.
    /// </summary>
    internal static partial class PrefabOverridesReflection
    {
        internal const string PrefabOverridesWindowTypeName = "UnityEditor.PrefabOverridesWindow";
        internal const string PrefabOverridesTreeViewTypeName = "UnityEditor.PrefabOverridesTreeView";
        internal const string ComparisonViewPopupTypeName = "UnityEditor.PrefabOverridesTreeView+ComparisonViewPopup";
        internal const string WindowStylesTypeName = "UnityEditor.PrefabOverridesWindow+Styles";
        internal const string ComparisonViewStylesTypeName =
            "UnityEditor.PrefabOverridesTreeView+ComparisonViewPopup+Styles";
        internal const string UnusedOverridesViewPopupTypeName = "UnityEditor.UnusedOverridesViewPopup";
        internal const string PopupWindowWithoutFocusTypeName = "UnityEditor.PopupWindowWithoutFocus";
        internal const string PopupLocationTypeName = "UnityEditor.PopupLocation";
        private const string StyleSheetPath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/Styles/PrefabOverrides.uss";

        internal static readonly Type? WindowStylesType = ReflectionUtils.FindType(WindowStylesTypeName);
        internal static readonly Type? ComparisonViewStylesType = ReflectionUtils.FindType(ComparisonViewStylesTypeName);
        private static readonly MethodInfo? IsObjectOverrideAllDefaultMethod =
            typeof(PrefabUtility).GetMethod("IsObjectOverrideAllDefaultOverridesComparedToOriginalSource",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo? HasApplicableObjectOverridesForTargetMethod =
            typeof(PrefabUtility).GetMethod("HasApplicableObjectOverridesForTarget",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo? L10nTrMethod = FindL10nTrMethod();
        private static readonly Func<UnityEngine.Object, bool>? IsObjectOverrideAllDefault =
            IsObjectOverrideAllDefaultMethod != null
                ? Delegate.CreateDelegate(typeof(Func<UnityEngine.Object, bool>),
                    IsObjectOverrideAllDefaultMethod) as Func<UnityEngine.Object, bool>
                : null;
        private static readonly Func<UnityEngine.Object, UnityEngine.Object, bool, bool>?
            HasApplicableObjectOverridesForTarget =
                HasApplicableObjectOverridesForTargetMethod != null
                    ? Delegate.CreateDelegate(
                        typeof(Func<UnityEngine.Object, UnityEngine.Object, bool, bool>),
                        HasApplicableObjectOverridesForTargetMethod) as
                        Func<UnityEngine.Object, UnityEngine.Object, bool, bool>
                    : null;
        private static readonly Func<string, string>? L10nTr =
            L10nTrMethod != null
                ? Delegate.CreateDelegate(typeof(Func<string, string>), L10nTrMethod) as Func<string, string>
                : null;
        private static StyleSheet? _dropdownStyleSheet;
        private static bool _dropdownStyleWarningLogged;

        private static MethodInfo? FindL10nTrMethod()
        {
            var type = ReflectionUtils.FindType("UnityEditor.L10n");
            return type?.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "Tr" && m.GetParameters().Length == 1 &&
                                     m.GetParameters()[0].ParameterType == typeof(string));
        }

        internal static GUIContent StyleContent(Type? stylesType, string fieldName, string fallback)
        {
            if (stylesType != null &&
                Reflect.For(stylesType).Field(fieldName).TryGet<GUIContent>(out var content) &&
                content != null)
                return content;
            return new GUIContent(fallback);
        }

        internal static GUIContent WindowStyleContent(string fieldName, string fallback) =>
            StyleContent(WindowStylesType, fieldName, fallback);

        internal static GUIContent ComparisonStyleContent(string fieldName, string fallback) =>
            StyleContent(ComparisonViewStylesType, fieldName, fallback);

        internal static T Field<T>(object target, string name)
        {
            return Reflect.For(target).Field(name).TryGet<T>(out var value) ? (T)value! : default!;
        }

        internal static T Property<T>(object target, string name)
        {
            return Reflect.For(target).Property(name).TryGet<T>(out var value) ? (T)value! : default!;
        }

        internal static bool TryCreatePopup(Type? type, out PopupWindowContent? popup, params object?[] args)
        {
            popup = null;
            if (type == null) return false;
            popup = Activator.CreateInstance(type,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic, null, args, null) as PopupWindowContent;
            return popup != null;
        }

        internal static bool IsPopupWindowWithoutFocusVisible()
        {
            var type = ReflectionUtils.FindType(PopupWindowWithoutFocusTypeName);
            return type != null && Reflect.For(type).Method("IsVisible").TryInvoke<bool>(out var visible) && visible;
        }

        internal static void HidePopupWindowWithoutFocus()
        {
            var type = ReflectionUtils.FindType(PopupWindowWithoutFocusTypeName);
            if (type != null) Reflect.For(type).Method("Hide").TryInvoke(out _);
        }

        internal static void ShowPopupWindowWithoutFocus(EditorWindow? ownerWindow, Rect windowLocalRect,
            PopupWindowContent content, params string[] locations)
        {
            var popupType = ReflectionUtils.FindType(PopupWindowWithoutFocusTypeName);
            var locationType = ReflectionUtils.FindType(PopupLocationTypeName);
            if (popupType == null || locationType == null) return;

            // PopupWindow.Init converts activatorRect with GUIUtility.GUIToScreenRect, which uses the current IMGUI
            // view offset. Calls from UI Toolkit callbacks provide window-local coordinates, so convert them to the
            // screen rect ourselves and then compensate for that IMGUI offset.
            var activatorRect = windowLocalRect;
            if (ownerWindow != null)
            {
                var windowPosition = ownerWindow.position;
                activatorRect.x += windowPosition.x;
                activatorRect.y += windowPosition.y;
            }

            try
            {
                var guiOffset = GUIUtility.GUIToScreenPoint(Vector2.zero);
                activatorRect.x -= guiOffset.x;
                activatorRect.y -= guiOffset.y;
            }
            catch (Exception)
            {
                // If no IMGUI view is active, keep the window-local rect as a best effort.
            }

            var locationArray = Array.CreateInstance(locationType, locations.Length);
            for (var i = 0; i < locations.Length; i++)
                locationArray.SetValue(Enum.Parse(locationType, locations[i]), i);

            Reflect.For(popupType).Method("Show", activatorRect, content, locationArray).TryInvoke(out _);
        }

        internal static GenericDropdownMenu? BuildDropdownFromGenericMenu(GenericMenu menu)
        {
            if (!Reflect.For(menu).Property("menuItems").TryGet<IList>(out var items) || items == null) return null;

            var dropdown = new GenericDropdownMenu();
            foreach (var item in items)
            {
                if (item == null) continue;

                var itemAccess = Reflect.For(item);
                if (itemAccess.Field("separator").TryGet<bool>(out var separator) && separator)
                {
                    dropdown.AddSeparator(string.Empty);
                    continue;
                }

                if (!itemAccess.Field("content").TryGet<GUIContent>(out var content) || content == null) continue;

                var text = content.text ?? string.Empty;
                var isChecked = itemAccess.Field("on").TryGet<bool>(out var on) && on;
                var action = itemAccess.Field("func").TryGet<GenericMenu.MenuFunction>(out var menuFunction)
                    ? menuFunction
                    : null;
                var actionWithData = itemAccess.Field("func2").TryGet<GenericMenu.MenuFunction2>(out var menuFunction2)
                    ? menuFunction2
                    : null;

                if (action == null && actionWithData == null)
                {
                    dropdown.AddDisabledItem(text, isChecked);
                }
                else if (action != null)
                {
                    dropdown.AddItem(text, isChecked, () => action());
                }
                else
                {
                    itemAccess.Field("userData").TryGet<object>(out var userData);
                    var captured = actionWithData!;
                    var data = userData;
                    dropdown.AddItem(text, isChecked, (Action<object>)(_ => captured(data)), data);
                }
            }

            return dropdown;
        }

        internal readonly struct ApplyTarget
        {
            internal readonly string Label;
            internal readonly string AssetPath;

            internal ApplyTarget(string label, string assetPath)
            {
                Label = label;
                AssetPath = assetPath;
            }
        }

        internal sealed class ApplyTargetGroup
        {
            internal readonly string Label;
            internal readonly string AssetPath;
            internal readonly List<PrefabOverride> Modifications = new();

            internal ApplyTargetGroup(string label, string assetPath)
            {
                Label = label;
                AssetPath = assetPath;
            }
        }

        private readonly struct ApplyTargetFormats
        {
            internal readonly string ApplyTo;
            internal readonly string ApplyAsOverride;

            internal ApplyTargetFormats(string applyTo, string applyAsOverride)
            {
                ApplyTo = applyTo;
                ApplyAsOverride = applyAsOverride;
            }
        }

        private static string LocalizeNative(string text)
        {
            try
            {
                return L10nTr?.Invoke(text) ?? text;
            }
            catch (Exception)
            {
                return text;
            }
        }

        internal static List<ApplyTargetGroup> CollectApplyTargetGroups(
            IEnumerable<PrefabOverride> modifications)
        {
            var result = new List<ApplyTargetGroup>();
            var byPath = new Dictionary<string, ApplyTargetGroup>(StringComparer.OrdinalIgnoreCase);
            var rootApplicabilityCache = new Dictionary<GameObject, bool>();
            var formats = new ApplyTargetFormats(
                LocalizeNative("Apply to Prefab '{0}'"),
                LocalizeNative("Apply as Override in Prefab '{0}'"));
            foreach (var modification in modifications)
            {
                if (modification == null) continue;
                foreach (var target in CollectApplyTargets(modification, formats, rootApplicabilityCache))
                {
                    if (!byPath.TryGetValue(target.AssetPath, out var group))
                    {
                        group = new ApplyTargetGroup(target.Label, target.AssetPath);
                        byPath[target.AssetPath] = group;
                        result.Add(group);
                    }

                    if (!group.Modifications.Contains(modification)) group.Modifications.Add(modification);
                }
            }

            return result;
        }

        internal static bool ShowGenericMenu(GenericMenu menu, EditorWindow? window, Rect localRect,
            VisualElement? fallbackTarget = null)
        {
            if (menu == null || menu.GetItemCount() == 0) return false;
            if (!Reflect.For(menu).Property("menuItems").TryGet<IList>(out var items) || items == null ||
                items.Count == 0)
                return false;

            var entries = new List<PrefabOverridesMenuWindow.Item>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null) continue;
                var itemAccess = Reflect.For(item);
                if (itemAccess.Field("separator").TryGet<bool>(out var separator) && separator)
                {
                    entries.Add(new PrefabOverridesMenuWindow.Item(string.Empty, false, true, null));
                    continue;
                }

                itemAccess.Field("content").TryGet<GUIContent>(out var content);
                var text = content?.text ?? string.Empty;
                var action = itemAccess.Field("func")
                    .TryGet<GenericMenu.MenuFunction>(out var menuFunction)
                    ? menuFunction
                    : null;
                var actionWithData = itemAccess.Field("func2")
                    .TryGet<GenericMenu.MenuFunction2>(out var menuFunction2)
                    ? menuFunction2
                    : null;
                Action? invoke = null;
                if (action != null)
                {
                    var captured = action;
                    invoke = () => captured();
                }
                else if (actionWithData != null)
                {
                    itemAccess.Field("userData").TryGet<object>(out var userData);
                    var captured = actionWithData;
                    var data = userData;
                    invoke = () => captured(data);
                }

                entries.Add(new PrefabOverridesMenuWindow.Item(text, invoke != null, false, invoke));
            }

            if (entries.Count == 0) return false;

            var screenRect = localRect;
            if (window != null)
            {
                var windowPosition = window.position;
                screenRect.x += windowPosition.x;
                screenRect.y += windowPosition.y;
            }

            if (PrefabOverridesMenuWindow.Show(screenRect, entries)) return true;

            if (fallbackTarget == null) return false;
            var dropdown = BuildDropdownFromGenericMenu(menu);
            if (dropdown == null) return false;
            StyleDropdown(dropdown);
            dropdown.DropDown(localRect, fallbackTarget, false);
            return true;
        }

        private static List<ApplyTarget> CollectApplyTargets(PrefabOverride modification,
            ApplyTargetFormats formats, Dictionary<GameObject, bool> rootApplicabilityCache)
        {
            if (modification is ObjectOverride objectOverride &&
                TryCollectObjectOverrideApplyTargets(objectOverride, formats, rootApplicabilityCache,
                    out var objectTargets))
                return objectTargets;

            var result = new List<ApplyTarget>();
            var menu = new GenericMenu();
            var callback = new GenericMenu.MenuFunction2(_ => { });
            if (!Reflect.For(modification).Method("HandleApplyMenuItems", menu, callback).TryInvoke(out _))
                return result;

            FilterApplyMenu(menu, modification);
            if (!Reflect.For(menu).Property("menuItems").TryGet<IList>(out var items) || items == null)
                return result;

            foreach (var item in items)
            {
                if (item == null) continue;
                var itemAccess = Reflect.For(item);
                if (itemAccess.Field("separator").TryGet<bool>(out var isSeparator) && isSeparator) continue;
                if (!itemAccess.Field("content").TryGet<GUIContent>(out var content) || content == null) continue;
                if (!itemAccess.Field("func2").TryGet<GenericMenu.MenuFunction2>(out var action) || action == null)
                    continue;
                if (!itemAccess.Field("userData").TryGet<object>(out var userData) ||
                    userData is not string assetPath ||
                    string.IsNullOrEmpty(assetPath))
                    continue;

                if (IsInvalidRemovedObjectApplyTarget(modification, assetPath)) continue;
                result.Add(new ApplyTarget(content.text ?? assetPath, assetPath));
            }

            return result;
        }

        // Fast path for ObjectOverride apply targets: the native implementation builds a GenericMenu and invokes
        // callbacks for every selected override, which is noticeable for thousands of selected objects. This mirrors
        // PrefabOverride.HandleApplyMenuItems's ObjectOverride branch without allocating intermediate menus.
        private static bool TryCollectObjectOverrideApplyTargets(ObjectOverride modification,
            ApplyTargetFormats formats, Dictionary<GameObject, bool> rootApplicabilityCache,
            out List<ApplyTarget> result)
        {
            result = new List<ApplyTarget>();
            if (modification == null || modification.instanceObject == null) return true;
            if (IsObjectOverrideAllDefault == null ||
                HasApplicableObjectOverridesForTarget == null)
                return false;

            var instanceObject = modification.instanceObject;
            bool isAllDefault;
            try
            {
                isAllDefault = IsObjectOverrideAllDefault(instanceObject);
            }
            catch (Exception)
            {
                return false;
            }

            var source = PrefabUtility.GetCorrespondingObjectFromSource(instanceObject);
            if (source == null) return true;

            var targets = new List<UnityEngine.Object>();
            var current = source;
            while (current != null)
            {
                if (isAllDefault)
                {
                    var gameObject = current as GameObject ?? (current as Component)?.gameObject;
                    if (gameObject != null && gameObject.transform.root == gameObject.transform) break;
                }

                targets.Add(current);
                current = PrefabUtility.GetCorrespondingObjectFromSource(current);
            }

            if (targets.Count == 0) return true;
            var instancePersistent = EditorUtility.IsPersistent(instanceObject);
            for (var i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                if (target == null) continue;
                var assetPath = AssetDatabase.GetAssetPath(target);
                var root = target is GameObject gameObject
                    ? gameObject.transform.root.gameObject
                    : target is Component component
                        ? component.transform.root.gameObject
                        : null;
                if (root == null || string.IsNullOrEmpty(assetPath)) continue;
                if (!IsPartOfPrefabApplicable(root, rootApplicabilityCache)) continue;
                if (!instancePersistent)
                {
                    bool applicable;
                    try
                    {
                        applicable = HasApplicableObjectOverridesForTarget(instanceObject, target, false);
                    }
                    catch (Exception)
                    {
                        return false;
                    }

                    if (!applicable) continue;
                }

                var format = i == targets.Count - 1 ? formats.ApplyTo : formats.ApplyAsOverride;
                result.Add(new ApplyTarget(string.Format(format, root.name), assetPath));
            }

            return true;
        }

        private static bool IsPartOfPrefabApplicable(GameObject root,
            Dictionary<GameObject, bool> rootApplicabilityCache)
        {
            if (root == null) return false;
            if (rootApplicabilityCache.TryGetValue(root, out var cached)) return cached;
            var applicable = PrefabUtility.IsPartOfPrefabThatCanBeAppliedTo(root);
            rootApplicabilityCache[root] = applicable;
            return applicable;
        }

        internal static void FilterApplyMenu(GenericMenu menu, PrefabOverride modification)
        {
            if (menu == null || modification is not RemovedGameObject) return;
            if (!Reflect.For(menu).Property("menuItems").TryGet<IList>(out var items) || items == null) return;

            for (var i = items.Count - 1; i >= 0; i--)
            {
                var item = items[i];
                if (item == null) continue;
                var itemAccess = Reflect.For(item);
                if (itemAccess.Field("separator").TryGet<bool>(out var isSeparator) && isSeparator) continue;
                if (!itemAccess.Field("userData").TryGet<object>(out var userData) ||
                    userData is not string assetPath || string.IsNullOrEmpty(assetPath))
                    continue;
                if (IsInvalidRemovedObjectApplyTarget(modification, assetPath)) items.RemoveAt(i);
            }
        }

        internal static UnityEngine.Object? ResolveApplyTargetAssetObject(PrefabOverride modification, string? assetPath)
        {
            if (modification == null || string.IsNullOrEmpty(assetPath)) return null;
            try
            {
                return Reflect.For(modification).Method("FindApplyTargetAssetObject", assetPath)
                    .TryInvoke<UnityEngine.Object>(out var target)
                    ? target
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Removing a nested prefab root can be applied to the prefab that contains it, but a Prefab Variant source
        // chain also produces the nested prefab's own asset root as a target. Applying the removal there always fails
        // because a prefab root cannot be removed from itself, so drop those entries instead of offering them.
        private static bool IsInvalidRemovedObjectApplyTarget(PrefabOverride modification, string assetPath)
        {
            if (modification is not RemovedGameObject || string.IsNullOrEmpty(assetPath)) return false;
            try
            {
                return ResolveApplyTargetAssetObject(modification, assetPath) is GameObject gameObject &&
                       gameObject.transform.root == gameObject.transform;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static readonly HashSet<GameObject> DeferredPrefabSaveRoots = new();
        private static readonly List<GameObject> DeferredPrefabSaveOrder = new();
        private static int _deferredPrefabSaveDepth;

        internal static void BeginDeferredPrefabSaves()
        {
            if (_deferredPrefabSaveDepth++ == 0)
            {
                DeferredPrefabSaveRoots.Clear();
                DeferredPrefabSaveOrder.Clear();
            }
        }

        // While batching property overrides, keep each modified prefab asset in memory and write it once at the end.
        // Returning false skips PrefabUtility.SaveChangesToPrefabFileIfPersistent until the batch is flushed.
        internal static bool ShouldSavePrefabImmediately(SerializedObject? serializedObject)
        {
            if (_deferredPrefabSaveDepth <= 0) return true;
            var targetObject = serializedObject?.targetObject;
            if (targetObject == null || !EditorUtility.IsPersistent(targetObject)) return false;

            var gameObject = targetObject as GameObject ?? (targetObject as Component)?.gameObject;
            if (gameObject != null)
            {
                var root = gameObject.transform.root.gameObject;
                if (root != null && DeferredPrefabSaveRoots.Add(root))
                    DeferredPrefabSaveOrder.Add(root);
            }

            return false;
        }

        internal static void FlushDeferredPrefabSaves()
        {
            if (DeferredPrefabSaveOrder.Count == 0) return;
            var roots = DeferredPrefabSaveOrder.ToArray();
            DeferredPrefabSaveOrder.Clear();
            DeferredPrefabSaveRoots.Clear();
            foreach (var root in roots)
            {
                if (root == null) continue;
                try
                {
                    PrefabUtility.SavePrefabAsset(root);
                }
                catch (Exception e)
                {
                    Utils.LogWarning(nameof(PrefabOverridesReflection),
                        $"Failed to save prefab asset '{root.name}': {e.Message}");
                }
            }
        }

        internal static void EndDeferredPrefabSaves()
        {
            if (_deferredPrefabSaveDepth <= 0) return;
            _deferredPrefabSaveDepth--;
            if (_deferredPrefabSaveDepth == 0) FlushDeferredPrefabSaves();
        }

        internal static bool ApplyOverridesToPath(IReadOnlyList<PrefabOverride> modifications, string? assetPath)
        {
            if (modifications.Count == 0 || string.IsNullOrEmpty(assetPath)) return false;
            if (!PromptAndCheckoutPrefabIfNeeded(assetPath!)) return false;
            if (!UiToolkitPatchesPreferences.OverridePrefabOverridesWindow)
                return ApplyOverridesToPathUnbatched(modifications, assetPath!);
            if (!CanBatchModifications(modifications))
                return ApplyOverridesToPathUnbatched(modifications, assetPath!);

            var applied = false;
            // Batch all override writes for this prefab so Unity imports the changed prefab chain once instead of
            // propagating every containing prefab after each individual override. Property overrides also defer
            // SavePrefabAsset until the end so a large selection of objects writes the prefab file only once.
            AssetDatabase.StartAssetEditing();
            BeginDeferredPrefabSaves();
            try
            {
                // Removals use LoadPrefabContents, so run them after deferred property writes are flushed. Moving
                // them after all other modifications keeps alternating object/removal selections to one property
                // write and one removal write, and avoids stale pre-removal asset objects inside the editing scope.
                var removalBatch = new List<PrefabOverride>();
                var remaining = new List<PrefabOverride>(modifications.Count);
                foreach (var modification in modifications)
                {
                    if (modification == null) continue;
                    if (IsBatchRemoval(modification)) removalBatch.Add(modification);
                    else remaining.Add(modification);
                }

                var addedComponents = new Dictionary<Component, AddedComponent>();
                foreach (var modification in remaining)
                {
                    if (modification is AddedComponent addedComponent &&
                        addedComponent.instanceComponent != null)
                        addedComponents[addedComponent.instanceComponent] = addedComponent;
                }

                var appliedAddedComponents = new HashSet<Component>();

                void ApplyAddedComponentModification(AddedComponent addedComponent)
                {
                    var component = addedComponent.instanceComponent;
                    if (component == null || appliedAddedComponents.Contains(component)) return;
                    if (TryGetAddedComponentDependencies(component, out var dependencies))
                    {
                        foreach (var dependency in dependencies)
                        {
                            if (dependency == null || appliedAddedComponents.Contains(dependency)) continue;
                            if (addedComponents.TryGetValue(dependency, out var dependencyModification))
                                ApplyAddedComponentModification(dependencyModification);
                        }
                    }

                    FlushDeferredPrefabSaves();
                    try
                    {
                        addedComponent.Apply(assetPath!);
                        applied = true;
                        appliedAddedComponents.Add(component);
                    }
                    catch (Exception e)
                    {
                        LogApplyFailure(assetPath!, e);
                    }
                }

                for (var i = 0; i < remaining.Count; i++)
                {
                    var modification = remaining[i];

                    if (modification is ObjectOverride)
                    {
                        try
                        {
                            modification.Apply(assetPath!);
                            applied = true;
                        }
                        catch (Exception e)
                        {
                            LogApplyFailure(assetPath!, e);
                        }

                        continue;
                    }

                    if (modification is AddedComponent addedComponent)
                    {
                        ApplyAddedComponentModification(addedComponent);
                        continue;
                    }

                    if (modification is AddedGameObject addedGameObject)
                    {
                        FlushDeferredPrefabSaves();
                        var parent = addedGameObject.instanceGameObject != null
                            ? addedGameObject.instanceGameObject.transform.parent
                            : null;
                        var end = i + 1;
                        if (parent != null)
                        {
                            while (end < remaining.Count &&
                                   remaining[end] is AddedGameObject next &&
                                   next.instanceGameObject != null &&
                                   next.instanceGameObject.transform.parent == parent)
                                end++;
                        }

                        if (end == i + 1)
                        {
                            try
                            {
                                modification.Apply(assetPath!);
                                applied = true;
                            }
                            catch (Exception e)
                            {
                                LogApplyFailure(assetPath!, e);
                            }
                        }
                        else
                        {
                            var gameObjects = new GameObject[end - i];
                            for (var j = i; j < end; j++)
                                gameObjects[j - i] = ((AddedGameObject)remaining[j]).instanceGameObject;
                            try
                            {
                                PrefabUtility.ApplyAddedGameObjects(gameObjects, assetPath!,
                                    InteractionMode.UserAction);
                                applied = true;
                            }
                            catch (Exception e)
                            {
                                LogApplyFailure(assetPath!, e);
                            }
                        }

                        i = end - 1;
                        continue;
                    }

                    FlushDeferredPrefabSaves();
                    try
                    {
                        modification.Apply(assetPath!);
                        applied = true;
                    }
                    catch (Exception e)
                    {
                        LogApplyFailure(assetPath!, e);
                    }
                }

                if (removalBatch.Count > 0)
                {
                    FlushDeferredPrefabSaves();
                    if (ApplyRemovalBatch(removalBatch, assetPath!)) applied = true;
                    else ApplyModificationsIndividually(removalBatch, assetPath!, ref applied);
                }
            }
            finally
            {
                try
                {
                    EndDeferredPrefabSaves();
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                }
            }

            if (applied) ForceRebuildInspectors();
            return applied;
        }

        private static bool ApplyOverridesToPathUnbatched(
            IReadOnlyList<PrefabOverride> modifications, string assetPath)
        {
            var applied = false;
            ApplyModificationsIndividually(modifications, assetPath, ref applied);
            if (applied) ForceRebuildInspectors();
            return applied;
        }

        private static void ApplyModificationsIndividually(
            IReadOnlyList<PrefabOverride> modifications, string assetPath, ref bool applied)
        {
            foreach (var modification in modifications)
            {
                if (modification == null) continue;
                try
                {
                    modification.Apply(assetPath);
                    applied = true;
                }
                catch (Exception e)
                {
                    LogApplyFailure(assetPath, e);
                }
            }
        }

        private static void LogApplyFailure(string assetPath, Exception e)
        {
            Utils.LogWarning(nameof(PrefabOverridesReflection),
                $"Failed to apply prefab override to '{assetPath}': {e.Message}");
        }

        internal static bool RevertOverrides(IReadOnlyList<PrefabOverride> modifications)
        {
            var reverted = false;
            foreach (var modification in modifications)
            {
                if (modification == null) continue;
                try
                {
                    modification.Revert();
                    reverted = true;
                }
                catch (Exception e)
                {
                    Utils.LogWarning(nameof(PrefabOverridesReflection),
                        $"Failed to revert prefab override: {e.Message}");
                }
            }

            if (reverted) ForceRebuildInspectors();
            return reverted;
        }

        internal static bool PromptAndCheckoutPrefabIfNeeded(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return false;
            try
            {
                MethodInfo? method = null;
                var saveVerbType = typeof(PrefabUtility).GetNestedType("SaveVerb",
                    BindingFlags.Public | BindingFlags.NonPublic);
                if (saveVerbType == null) return true;
                foreach (var candidate in typeof(PrefabUtility).GetMethods(
                             BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (candidate.Name != "PromptAndCheckoutPrefabIfNeeded") continue;
                    var parameters = candidate.GetParameters();
                    if (parameters.Length != 2 ||
                        parameters[0].ParameterType != typeof(string) ||
                        parameters[1].ParameterType != saveVerbType)
                        continue;
                    method = candidate;
                    break;
                }

                if (method == null) return true;
                var saveVerb = Enum.Parse(saveVerbType, "Apply");
                return method.Invoke(null, new object[] { assetPath, saveVerb }) is bool result && result;
            }
            catch (Exception e)
            {
                Utils.LogWarning(nameof(PrefabOverridesReflection),
                    $"Failed to check out prefab '{assetPath}': {e.Message}");
                return false;
            }
        }

        private static void ForceRebuildInspectors()
        {
            try
            {
                Reflect.For(typeof(EditorUtility)).Method("ForceRebuildInspectors").TryInvoke(out _);
            }
            catch (Exception)
            {
                // Refreshing the inspectors is cosmetic; the apply/revert itself already succeeded.
            }
        }

        private static void StyleDropdown(GenericDropdownMenu dropdown)
        {
            if (!Reflect.For(dropdown).Field("m_MenuContainer").TryGet<VisualElement>(out var container) ||
                container == null)
                return;

            container.AddToClassList("uitk-patches-prefab-dropdown");
            if (!EditorGUIUtility.isProSkin)
                container.AddToClassList("uitk-patches-prefab-dropdown--light");

            if (_dropdownStyleSheet == null && !_dropdownStyleWarningLogged)
            {
                _dropdownStyleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (_dropdownStyleSheet == null)
                {
                    _dropdownStyleWarningLogged = true;
                    Utils.LogWarning(nameof(PrefabOverridesReflection),
                        $"stylesheet not found at {StyleSheetPath}");
                }
            }

            if (_dropdownStyleSheet != null && !container.styleSheets.Contains(_dropdownStyleSheet))
                container.styleSheets.Add(_dropdownStyleSheet);
        }

        internal static void PlayEnterTransition(VisualElement? element)
        {
            if (element == null) return;
            element.AddToClassList("uitk-patches-prefab-animated-content");
            element.AddToClassList("uitk-patches-prefab-animated-content--entering");
            element.schedule.Execute(() =>
                    element.RemoveFromClassList("uitk-patches-prefab-animated-content--entering"))
                .StartingIn(16);
        }

        internal static VisualElement CreatePopupBorder()
        {
            var color = EditorGUIUtility.isProSkin
                ? new Color(1f, 1f, 1f, 0.9f)
                : new Color(0.45f, 0.45f, 0.45f, 0.65f);
            var border = new VisualElement { name = "uitk-patches-popup-border", pickingMode = PickingMode.Ignore };
            border.AddToClassList("uitk-patches-popup-border");
            border.style.position = Position.Absolute;
            border.style.left = 0f;
            border.style.top = 0f;
            border.style.right = 0f;
            border.style.bottom = 0f;
            border.style.borderLeftWidth = 1f;
            border.style.borderTopWidth = 1f;
            border.style.borderRightWidth = 1f;
            border.style.borderBottomWidth = 1f;
            border.style.borderLeftColor = color;
            border.style.borderTopColor = color;
            border.style.borderRightColor = color;
            border.style.borderBottomColor = color;
            return border;
        }

        internal static void LogWarningOnce(ref bool logged, string message)
        {
            if (logged) return;
            logged = true;
            Utils.LogWarning(nameof(PrefabOverridesView), message);
        }
    }
}
