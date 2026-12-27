using System.IO;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using JetBrains.Annotations;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Stops lilEditorToolbox's project extension drawer from rendering the file extension while the rewritten
    ///     Project Browser is active. The drawer still advances the shared label rect by the extension width, so
    ///     components that run after it (prefab type, material variant, material queue and shader badges) keep the
    ///     same coordinates they would have with the extension visible. Only lilEditorToolbox's extension drawer is
    ///     patched; other projectWindowItemOnGUI callbacks and lilEditorToolbox components are untouched.
    /// </summary>
    internal sealed class LilEditorToolboxSuffixPatches : Patch<LilEditorToolboxSuffixPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.lil-editor-toolbox-suffix";
        public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox suffix";
        public override bool Enabled => UiToolkitPatchesPreferences.RewriteProjectBrowser;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class SkipExtensionDrawerRendering : PatchMethod<SkipExtensionDrawerRendering>
        {
            private const string TargetTypeName = "jp.lilxyzw.editortoolbox.ExtensionDrawer";
            private const string ProjectExtensionTypeName = "jp.lilxyzw.editortoolbox.ProjectExtension";
            private static readonly FieldAccess IsIconGuiField = CreateField("isIconGUI");
            private static readonly FieldAccess IsSubAssetField = CreateField("isSubAsset");

            private static FieldAccess CreateField(string name)
            {
                var type = ReflectionUtils.FindType(ProjectExtensionTypeName);
                return type == null ? default : Reflect.For(type).Field(name);
            }

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{LilEditorToolboxSuffixPatches.Instance.QualifiedName}.skip-extension-drawer";

            public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox extension drawer";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix(ref Rect currentRect, string guid, string path, string name, string extension,
                Rect fullRect)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (!IsIconGuiField.Exists || !IsSubAssetField.Exists) return true;

                if (IsIconGuiField.TryGet<bool>(out var isIconGui) && isIconGui) return true;
                if (!File.Exists(path)) return true;
                if (IsSubAssetField.TryGet<bool>(out var isSubAsset) && isSubAsset) return true;

                var width = EditorStyles.label.CalcSize(new GUIContent(extension ?? string.Empty)).x;
                currentRect.width = width;
                currentRect.x += width;
                return false;
            }
        }
    }
}
