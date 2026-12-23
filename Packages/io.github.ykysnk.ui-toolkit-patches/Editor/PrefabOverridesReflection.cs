using System;
using System.Collections;
using System.Collections.Generic;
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
    internal static class PrefabOverridesReflection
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
        private static StyleSheet? _dropdownStyleSheet;
        private static bool _dropdownStyleWarningLogged;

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

        internal static void ShowPopupWindowWithoutFocus(Rect activatorRect, PopupWindowContent content,
            params string[] locations)
        {
            var popupType = ReflectionUtils.FindType(PopupWindowWithoutFocusTypeName);
            var locationType = ReflectionUtils.FindType(PopupLocationTypeName);
            if (popupType == null || locationType == null) return;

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

        internal static List<ApplyTargetGroup> CollectApplyTargetGroups(
            IEnumerable<PrefabOverride> modifications)
        {
            var result = new List<ApplyTargetGroup>();
            var byPath = new Dictionary<string, ApplyTargetGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var modification in modifications)
            {
                if (modification == null) continue;
                foreach (var target in CollectApplyTargets(modification))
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

            var options = new string[items.Count];
            var enabled = new bool[items.Count];
            var separators = new bool[items.Count];
            var selected = new List<int>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null) continue;
                var itemAccess = Reflect.For(item);
                itemAccess.Field("content").TryGet<GUIContent>(out var content);
                options[i] = content?.text ?? string.Empty;
                separators[i] = itemAccess.Field("separator").TryGet<bool>(out var separator) && separator;
                var hasFunction = itemAccess.Field("func").TryGet<Delegate>(out var func) && func != null;
                var hasFunctionWithData =
                    itemAccess.Field("func2").TryGet<Delegate>(out var func2) && func2 != null;
                enabled[i] = !separators[i] && (hasFunction || hasFunctionWithData);
                if (itemAccess.Field("on").TryGet<bool>(out var on) && on) selected.Add(i);
            }

            var screenRect = localRect;
            if (window != null)
            {
                var windowPosition = window.position;
                screenRect.x += windowPosition.x;
                screenRect.y += windowPosition.y;
            }

            var displayMethod = GetDisplayCustomMenuMethod();
            if (displayMethod != null)
            {
                try
                {
                    EditorUtility.SelectMenuItemFunction callback = (userData, menuOptions, index) =>
                    {
                        if (index < 0 || index >= items.Count) return;
                        try
                        {
                            var catchMethod = GetCatchMenuMethod();
                            catchMethod?.Invoke(menu, new object[] { userData, menuOptions, index });
                        }
                        catch (Exception e)
                        {
                            Utils.LogWarning(nameof(PrefabOverridesReflection),
                                $"Failed to invoke prefab menu item: {e.InnerException?.Message ?? e.Message}");
                        }
                    };

                    displayMethod.Invoke(null, new object[]
                    {
                        screenRect, options, enabled, separators, selected.ToArray(), callback, null, true,
                        menu.allowDuplicateNames, false
                    });
                    ResetMouseDown();
                    return true;
                }
                catch (Exception e)
                {
                    Utils.LogWarning(nameof(PrefabOverridesReflection),
                        $"Failed to show standalone menu: {e.InnerException?.Message ?? e.Message}");
                }
            }

            if (fallbackTarget == null) return false;
            var dropdown = BuildDropdownFromGenericMenu(menu);
            if (dropdown == null) return false;
            StyleDropdown(dropdown);
            dropdown.DropDown(localRect, fallbackTarget, false);
            return true;
        }

        private static MethodInfo? GetDisplayCustomMenuMethod()
        {
            return typeof(EditorUtility).GetMethod("Internal_DisplayCustomMenu",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        }

        private static MethodInfo? GetCatchMenuMethod()
        {
            return typeof(GenericMenu).GetMethod("CatchMenu",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }

        private static void ResetMouseDown()
        {
            try
            {
                typeof(EditorUtility).GetMethod("ResetMouseDown",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    ?.Invoke(null, null);
            }
            catch (Exception)
            {
                // Only resets IMGUI mouse state after the native menu closes.
            }
        }

        private static List<ApplyTarget> CollectApplyTargets(PrefabOverride modification)
        {
            var result = new List<ApplyTarget>();
            var menu = new GenericMenu();
            var callback = new GenericMenu.MenuFunction2(_ => { });
            if (!Reflect.For(modification).Method("HandleApplyMenuItems", menu, callback).TryInvoke(out _))
                return result;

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

                result.Add(new ApplyTarget(content.text ?? assetPath, assetPath));
            }

            return result;
        }

        internal static bool ApplyOverridesToPath(IReadOnlyList<PrefabOverride> modifications, string? assetPath)
        {
            if (modifications.Count == 0 || string.IsNullOrEmpty(assetPath)) return false;
            if (!PromptAndCheckoutPrefabIfNeeded(assetPath!)) return false;

            var applied = false;
            foreach (var modification in modifications)
            {
                if (modification == null) continue;
                try
                {
                    modification.Apply(assetPath!);
                    applied = true;
                }
                catch (Exception e)
                {
                    Utils.LogWarning(nameof(PrefabOverridesReflection),
                        $"Failed to apply prefab override to '{assetPath}': {e.Message}");
                }
            }

            if (applied) ForceRebuildInspectors();
            return applied;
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

        internal static VisualElement CreatePopupBorder()
        {
            var color = EditorGUIUtility.isProSkin
                ? new Color(0.66f, 0.66f, 0.66f, 0.75f)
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
