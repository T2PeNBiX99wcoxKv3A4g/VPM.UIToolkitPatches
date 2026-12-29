#if UITP_MOCHIE_SHADERS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Optional fixes for Mochie Shader Upgrader: prevent the main upgrader source file from retriggering the
    ///     project-wide scan on every package reimport, scan only candidate materials, and report progress with the
    ///     non-modal Unity Progress API instead of blocking EditorUtility progress bars.
    /// </summary>
    internal sealed class MochieShaderUpgraderPatches : Patch<MochieShaderUpgraderPatches>
    {
        private const string ImporterTypeName = "Mochie.ShaderUpgrader.MochieMaterialImporter";
        private const string UpgraderTypeName = "Mochie.ShaderUpgrader.MochieShaderMaterialAutoUpgrade";
        private const string AnimationTypeName = "Mochie.ShaderUpgrader.MochieAnimationClipUpgrader";

        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.mochie-shader-upgrader";
        public override string DisplayName => "UI Toolkit Patches / Mochie Shader Upgrader";

        public override bool Enabled =>
            UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && MochieShaderUpgradeRunner.IsAvailable;

        protected override void Execute(Harmony harmony)
        {
            MochieShaderUpgradeRunner.ResetCaches();
        }

        private static MethodInfo? FindMethod(Type? type, string name)
        {
            if (type == null) return null;
            return ReflectionUtils.GetDeclaredMethods(type).FirstOrDefault(method => method.Name == name) ??
                   ReflectionUtils.FindMethod(type, name);
        }

        private sealed class ExcludeMainUpgradeSource : PatchMethod<ExcludeMainUpgradeSource>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(ImporterTypeName), "IsUpgradeList");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.exclude-main-upgrade-source";
            public override string DisplayName => "UI Toolkit Patches / Mochie upgrade trigger";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix(string __0, ref bool __result)
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                if (string.IsNullOrEmpty(__0)) return true;
                if (!string.Equals(Path.GetFileName(__0), MochieShaderUpgradeRunner.UpgradeListFileName,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
                __result = false;
                return false;
            }
        }

        private sealed class RunProjectUpgradeInBackground : PatchMethod<RunProjectUpgradeInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(ImporterTypeName), "UpgradeProject");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.project-upgrade";
            public override string DisplayName => "UI Toolkit Patches / Mochie project upgrade";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode)
                    return false;
                if (MochieShaderUpgradeRunner.IsRunning) return false;

                MochieShaderUpgradeRunner.RemovePendingUpgradeCallback();
                SessionState.EraseBool(MochieShaderUpgradeRunner.ProjectUpgradeSessionKey);
                MochieShaderUpgradeRunner.StartProjectUpgrade();
                return false;
            }
        }

        private sealed class FindMaterialsInBackground : PatchMethod<FindMaterialsInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(UpgraderTypeName), "FindMaterialsNeedingUpgrade");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.find-materials";
            public override string DisplayName => "UI Toolkit Patches / Mochie material scan";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix(ref List<Material> __result)
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                __result = MochieShaderUpgradeRunner.FindMaterialsNeedingUpgradeSync();
                return false;
            }
        }

        private sealed class UpgradeMaterialsInBackground : PatchMethod<UpgradeMaterialsInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(UpgraderTypeName), "UpgradeMaterials");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.upgrade-materials";
            public override string DisplayName => "UI Toolkit Patches / Mochie material upgrade";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix(IEnumerable<Material> __0)
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                MochieShaderUpgradeRunner.UpgradeMaterialsSync(__0);
                return false;
            }
        }

        private sealed class UpgradeAllMaterialsMenuInBackground : PatchMethod<UpgradeAllMaterialsMenuInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(UpgraderTypeName), "AutoUpgradeAllMaterials");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.upgrade-all-menu";
            public override string DisplayName => "UI Toolkit Patches / Mochie upgrade all menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                MochieShaderUpgradeRunner.StartAutoUpgradeAllMaterials();
                return false;
            }
        }

        private sealed class UpgradeSelectedMaterialsMenuInBackground : PatchMethod<UpgradeSelectedMaterialsMenuInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(UpgraderTypeName), "UpgradeSelectedMaterials");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.upgrade-selected-menu";
            public override string DisplayName => "UI Toolkit Patches / Mochie upgrade selected menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                var selected = Selection.GetFiltered<Material>(SelectionMode.DeepAssets | SelectionMode.Assets);
                if (selected != null && selected.Length > 0)
                {
                    MochieShaderUpgradeRunner.StartUpgradeSelected(selected);
                }
                else
                {
                    EditorUtility.DisplayDialog("Mochie Shader Upgrader",
                        "No materials selected. Please select one or more materials in the Project window.", "OK");
                }

                return false;
            }
        }

        private sealed class FindClipsInBackground : PatchMethod<FindClipsInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(AnimationTypeName), "FindClipsNeedingUpgrade");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.find-clips";
            public override string DisplayName => "UI Toolkit Patches / Mochie clip scan";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix(IEnumerable<string>? __0, ref List<string> __result)
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                __result = MochieShaderUpgradeRunner.FindClipsNeedingUpgradeSync(__0);
                return false;
            }
        }

        private sealed class UpgradeClipsInBackground : PatchMethod<UpgradeClipsInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(AnimationTypeName), "UpgradeClips");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.upgrade-clips";
            public override string DisplayName => "UI Toolkit Patches / Mochie clip upgrade";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix(IEnumerable<string>? __0, ref int __result)
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                __result = MochieShaderUpgradeRunner.UpgradeClipsSync(__0);
                return false;
            }
        }

        private sealed class UpgradeAllClipsMenuInBackground : PatchMethod<UpgradeAllClipsMenuInBackground>
        {
            private static readonly MethodInfo? Target = FindMethod(
                ReflectionUtils.FindType(AnimationTypeName), "UpgradeAllClipsMenu");

            public override string QualifiedName => $"{MochieShaderUpgraderPatches.Instance.QualifiedName}.upgrade-clips-menu";
            public override string DisplayName => "UI Toolkit Patches / Mochie clip menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader && Target != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader) return true;
                MochieShaderUpgradeRunner.StartUpgradeClipsMenu();
                return false;
            }
        }
    }
}
#endif
