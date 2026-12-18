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

        internal static readonly Type? WindowStylesType = ReflectionUtils.FindType(WindowStylesTypeName);
        internal static readonly Type? ComparisonViewStylesType = ReflectionUtils.FindType(ComparisonViewStylesTypeName);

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
            dropdown.DropDown(anchor.worldBound, anchor, false);
            return true;
        }

        internal static void LogWarningOnce(ref bool logged, string message)
        {
            if (logged) return;
            logged = true;
            Utils.LogWarning(nameof(PrefabOverridesView), message);
        }
    }
}
