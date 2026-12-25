using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Replaces the IMGUI drawing of Unity's Prefab Overrides window and its comparison popup with UI Toolkit views.
    ///     The Unity window objects stay alive and keep their override data, selection and actions; only their OnGUI
    ///     drawing is skipped and a UI Toolkit view mirrors the same state on the popup window.
    /// </summary>
    internal class PrefabOverridesPatches : Patch<PrefabOverridesPatches>
    {
        private static bool _windowFallbackLogged;
        private static bool _comparisonFallbackLogged;
        private static bool _unusedOverridesFallbackLogged;
        private static bool _applyMenuFilterWarningLogged;

        public override bool Enabled => UiToolkitPatchesPreferences.OverridePrefabOverridesWindow;

        protected override void Execute(Harmony harmony)
        {
        }

        private static MethodInfo? FindMethod(Type? type, string name)
        {
            if (type == null) return null;
            return ReflectionUtils.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name) ??
                   ReflectionUtils.FindMethod(type, name);
        }

        private class PrefabOverridesWindowOnGUI : PatchMethod<PrefabOverridesWindowOnGUI>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.PrefabOverridesWindowTypeName), "OnGUI");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static bool Prefix(PopupWindowContent __instance)
            {
                if (!UiToolkitPatchesPreferences.OverridePrefabOverridesWindow) return true;
                if (__instance == null ||
                    __instance.GetType().FullName != PrefabOverridesReflection.PrefabOverridesWindowTypeName)
                    return true;

                if (Event.current != null && Event.current.type == EventType.KeyDown &&
                    Event.current.keyCode == KeyCode.Escape)
                {
                    var window = __instance.editorWindow;
                    if (window != null) window.Close();
                    return false;
                }

                try
                {
                    PrefabOverridesView.Show(__instance);
                    return false;
                }
                catch (Exception e)
                {
                    PrefabOverridesViewRegistry.Remove(__instance)?.Dispose();
                    PrefabOverridesReflection.LogWarningOnce(ref _windowFallbackLogged,
                        $"Falling back to the IMGUI Prefab Overrides window: {e.Message}");
                    return true;
                }
            }
        }

        private class PrefabOverridesWindowRefreshStatus : PatchMethod<PrefabOverridesWindowRefreshStatus>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.PrefabOverridesWindowTypeName), "RefreshStatus");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static void Postfix(PopupWindowContent __instance)
            {
                if (__instance == null) return;
                if (PrefabOverridesViewRegistry.TryGet(__instance, out var view)) view.Refresh();
            }
        }

        private class PrefabOverridesWindowOnClose : PatchMethod<PrefabOverridesWindowOnClose>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.PrefabOverridesWindowTypeName), "OnClose");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static void Postfix(PopupWindowContent __instance)
            {
                if (__instance == null) return;
                PrefabOverridesViewRegistry.Remove(__instance)?.Dispose();
            }
        }

        private class ComparisonViewPopupOnGUI : PatchMethod<ComparisonViewPopupOnGUI>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.ComparisonViewPopupTypeName), "OnGUI");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static bool Prefix(PopupWindowContent __instance)
            {
                if (!UiToolkitPatchesPreferences.OverridePrefabOverridesWindow) return true;
                if (__instance == null ||
                    __instance.GetType().FullName != PrefabOverridesReflection.ComparisonViewPopupTypeName)
                    return true;

                try
                {
                    PrefabComparisonView.Show(__instance);
                    return false;
                }
                catch (Exception e)
                {
                    PrefabComparisonViewRegistry.Remove(__instance)?.Dispose();
                    PrefabOverridesReflection.LogWarningOnce(ref _comparisonFallbackLogged,
                        $"Falling back to the IMGUI Prefab Override comparison popup: {e.Message}");
                    return true;
                }
            }
        }

        private class ComparisonViewPopupOnClose : PatchMethod<ComparisonViewPopupOnClose>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.ComparisonViewPopupTypeName), "OnClose");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static void Postfix(PopupWindowContent __instance)
            {
                if (__instance == null) return;
                PrefabComparisonViewRegistry.Remove(__instance)?.Dispose();
            }
        }

        private class UnusedOverridesViewPopupOnGUI : PatchMethod<UnusedOverridesViewPopupOnGUI>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.UnusedOverridesViewPopupTypeName), "OnGUI");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static bool Prefix(PopupWindowContent __instance)
            {
                if (!UiToolkitPatchesPreferences.OverridePrefabOverridesWindow) return true;
                if (__instance == null ||
                    __instance.GetType().FullName != PrefabOverridesReflection.UnusedOverridesViewPopupTypeName)
                    return true;

                try
                {
                    UnusedOverridesView.Show(__instance);
                    return false;
                }
                catch (Exception e)
                {
                    UnusedOverridesViewRegistry.Remove(__instance)?.Dispose();
                    PrefabOverridesReflection.LogWarningOnce(ref _unusedOverridesFallbackLogged,
                        $"Falling back to the IMGUI unused overrides popup: {e.Message}");
                    return true;
                }
            }
        }

        private class UnusedOverridesViewPopupOnClose : PatchMethod<UnusedOverridesViewPopupOnClose>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(PrefabOverridesReflection.UnusedOverridesViewPopupTypeName), "OnClose");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static void Postfix(PopupWindowContent __instance)
            {
                if (__instance == null) return;
                UnusedOverridesViewRegistry.Remove(__instance)?.Dispose();
            }
        }

        private class PrefabOverrideHandleApplyMenuItems : PatchMethod<PrefabOverrideHandleApplyMenuItems>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType("UnityEditor.SceneManagement.PrefabOverride"), "HandleApplyMenuItems");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static void Postfix(PrefabOverride __instance, GenericMenu __0)
            {
                if (!UiToolkitPatchesPreferences.OverridePrefabOverridesWindow) return;
                if (__instance == null || __0 == null) return;
                try
                {
                    PrefabOverridesReflection.FilterApplyMenu(__0, __instance);
                }
                catch (Exception e)
                {
                    PrefabOverridesReflection.LogWarningOnce(ref _applyMenuFilterWarningLogged,
                        $"Failed to filter prefab apply menu: {e.Message}");
                }
            }
        }

        private class PrefabUtilitySaveChangesToPrefabFile : PatchMethod<PrefabUtilitySaveChangesToPrefabFile>
        {
            private static readonly MethodInfo? Target = FindMethod(
                typeof(PrefabUtility), "SaveChangesToPrefabFileIfPersistent");

            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => true;

            private static bool Prefix(SerializedObject __0)
            {
                try
                {
                    return PrefabOverridesReflection.ShouldSavePrefabImmediately(__0);
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }
    }
}
