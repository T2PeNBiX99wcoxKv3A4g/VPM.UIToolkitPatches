using System;
using System.Collections;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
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

        internal static bool ShowGenericMenuAsDropdown(GenericMenu menu, VisualElement anchor)
        {
            var dropdown = BuildDropdownFromGenericMenu(menu);
            if (dropdown == null) return false;
            StyleDropdown(dropdown);
            dropdown.DropDown(anchor.worldBound, anchor, false);
            return true;
        }

        private static void StyleDropdown(GenericDropdownMenu dropdown)
        {
            var field = typeof(GenericDropdownMenu).GetField("m_MenuContainer",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (field?.GetValue(dropdown) is not VisualElement container) return;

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
