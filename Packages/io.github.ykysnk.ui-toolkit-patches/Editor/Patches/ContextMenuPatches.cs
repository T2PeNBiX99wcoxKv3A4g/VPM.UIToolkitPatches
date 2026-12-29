using System;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    internal sealed class ContextMenuPatches : Patch<ContextMenuPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.context-menus";
        public override string DisplayName => "UI Toolkit Patches / Context Menus";

        public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus;

        protected override void Execute(Harmony harmony) {}

        private static Rect MouseScreenRect()
        {
            var mouse = Event.current != null ? Event.current.mousePosition : Vector2.zero;
            var screen = GUIUtility.GUIToScreenPoint(mouse);
            return new Rect(screen.x, screen.y, 0f, 0f);
        }

        private static Rect GuiRectToScreen(Rect rect)
        {
            var screen = GUIUtility.GUIToScreenPoint(new Vector2(rect.x, rect.y));
            return new Rect(screen.x, screen.y, 0f, 0f);
        }

        private sealed class ShowGenericMenuAsContext : PatchMethod<ShowGenericMenuAsContext>
        {
            private static readonly MethodInfo? Target = ReflectionUtils.FindMethod(typeof(GenericMenu), "ShowAsContext");

            public override string QualifiedName => $"{ContextMenuPatches.Instance.QualifiedName}.show-as-context";
            public override string DisplayName => "UI Toolkit Patches / Context Menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus && Target != null;

            [UsedImplicitly]
            private static bool Prefix(GenericMenu __instance)
            {
                if (!UiToolkitPatchesPreferences.UseUIToolkitContextMenus) return true;
                return !ContextMenuWindow.ShowGenericMenu(__instance, MouseScreenRect());
            }
        }

        private sealed class ShowGenericMenuDropDown : PatchMethod<ShowGenericMenuDropDown>
        {
            private static readonly MethodInfo? Target = ReflectionUtils.FindMethod(typeof(GenericMenu), "DropDown",
                typeof(Rect));

            public override string QualifiedName => $"{ContextMenuPatches.Instance.QualifiedName}.dropdown";
            public override string DisplayName => "UI Toolkit Patches / Dropdown Menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus && Target != null;

            [UsedImplicitly]
            private static bool Prefix(GenericMenu __instance, Rect __0)
            {
                if (!UiToolkitPatchesPreferences.UseUIToolkitContextMenus) return true;
                return !ContextMenuWindow.ShowGenericMenu(__instance, GuiRectToScreen(__0));
            }
        }

        private sealed class ShowGenericMenuDropDownAnchored : PatchMethod<ShowGenericMenuDropDownAnchored>
        {
            private static readonly MethodInfo? Target = ReflectionUtils.FindMethod(typeof(GenericMenu), "DropDown",
                typeof(Rect), typeof(bool));

            public override string QualifiedName => $"{ContextMenuPatches.Instance.QualifiedName}.dropdown-anchored";
            public override string DisplayName => "UI Toolkit Patches / Dropdown Menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus && Target != null;

            [UsedImplicitly]
            private static bool Prefix(GenericMenu __instance, Rect __0)
            {
                if (!UiToolkitPatchesPreferences.UseUIToolkitContextMenus) return true;
                return !ContextMenuWindow.ShowGenericMenu(__instance, GuiRectToScreen(__0));
            }
        }

        private sealed class ShowPopupMenu : PatchMethod<ShowPopupMenu>
        {
            private static readonly MethodInfo? Target = ReflectionUtils.FindMethod(typeof(EditorUtility),
                "DisplayPopupMenu", typeof(Rect), typeof(string), typeof(MenuCommand));

            public override string QualifiedName => $"{ContextMenuPatches.Instance.QualifiedName}.popup-menu";
            public override string DisplayName => "UI Toolkit Patches / Popup Menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus && Target != null;

            [UsedImplicitly]
            private static bool Prefix(Rect __0, string __1, MenuCommand __2)
            {
                if (!UiToolkitPatchesPreferences.UseUIToolkitContextMenus) return true;
                if (string.IsNullOrEmpty(__1)) return true;
                return !ContextMenuWindow.ShowMenuPath(__1, GuiRectToScreen(__0), __2?.context);
            }
        }

        private sealed class ShowInternalPopupMenu : PatchMethod<ShowInternalPopupMenu>
        {
            private static readonly MethodInfo? Target = ReflectionUtils.FindMethod(typeof(EditorUtility),
                "Internal_DisplayPopupMenu", typeof(Rect), typeof(string), typeof(UnityEngine.Object), typeof(int),
                typeof(bool));

            public override string QualifiedName => $"{ContextMenuPatches.Instance.QualifiedName}.internal-popup-menu";
            public override string DisplayName => "UI Toolkit Patches / Internal Popup Menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus && Target != null;

            [UsedImplicitly]
            private static bool Prefix(Rect __0, string __1, UnityEngine.Object __2)
            {
                if (!UiToolkitPatchesPreferences.UseUIToolkitContextMenus) return true;
                if (string.IsNullOrEmpty(__1)) return true;
                var screen = new Rect(__0.x, __0.y, 0f, 0f);
                return !ContextMenuWindow.ShowMenuPath(__1, screen, __2);
            }
        }

        private sealed class ShowInternalCustomMenu : PatchMethod<ShowInternalCustomMenu>
        {
            private static readonly MethodInfo? Target = ReflectionUtils.FindMethod(typeof(EditorUtility),
                "Internal_DisplayCustomMenu", typeof(Rect), typeof(string[]), typeof(bool[]), typeof(bool[]),
                typeof(int[]), typeof(EditorUtility.SelectMenuItemFunction), typeof(object), typeof(bool), typeof(bool),
                typeof(bool));

            public override string QualifiedName => $"{ContextMenuPatches.Instance.QualifiedName}.internal-custom-menu";
            public override string DisplayName => "UI Toolkit Patches / Internal Custom Menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => UiToolkitPatchesPreferences.UseUIToolkitContextMenus && Target != null;

            [UsedImplicitly]
            private static bool Prefix(Rect __0, string[] __1, bool[] __2, bool[] __3, int[] __4,
                EditorUtility.SelectMenuItemFunction __5, object __6)
            {
                if (!UiToolkitPatchesPreferences.UseUIToolkitContextMenus) return true;
                if (__1 == null || __1.Length == 0) return true;
                var screen = new Rect(__0.x, __0.y, 0f, 0f);
                return !ContextMenuWindow.ShowCustomMenu(__1, __2, __3, __4, __5, __6, screen);
            }
        }
    }
}
