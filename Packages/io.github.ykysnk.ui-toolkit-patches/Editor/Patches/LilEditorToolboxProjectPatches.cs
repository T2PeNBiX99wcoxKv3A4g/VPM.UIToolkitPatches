#if UITP_LIL_EDITOR_TOOLBOX
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     While the rewritten UI Toolkit Project Browser is active, each built-in lilEditorToolbox Project Extension
    ///     component is skipped. The projectWindowItemOnGUI/projectWindowItemInstanceOnGUI event chain itself is left
    ///     intact so custom IProjectExtensionComponent implementations and other editor extensions still receive their
    ///     callbacks. UI Toolkit Patches draws its own equivalent decorations in the rewritten Project Browser.
    /// </summary>
    internal sealed class LilEditorToolboxProjectPatches : Patch<LilEditorToolboxProjectPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.lil-editor-toolbox-project";
        public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox project extensions";
        public override bool Enabled => UiToolkitPatchesPreferences.RewriteProjectBrowser;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class SkipAssetMarkerToolbarButton : PatchMethod<SkipAssetMarkerToolbarButton>
        {
            private const string TargetTypeName = "jp.lilxyzw.editortoolbox.AssetMarkerData+AssetMarkerButton";

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "UpdateButton");
            }

            public override string QualifiedName =>
                $"{LilEditorToolboxProjectPatches.Instance.QualifiedName}.skip-asset-marker-toolbar-button";

            public override string DisplayName =>
                "UI Toolkit Patches / lilEditorToolbox asset marker toolbar button";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                LilEditorToolboxProjectData.SyncAssetMarkerToolbar(true);
                return false;
            }
        }

        private static class ProjectComponentSkipPatch
        {
            [UsedImplicitly]
            private static bool Prefix()
            {
                return !UiToolkitPatchesPreferences.RewriteProjectBrowser;
            }
        }

        private abstract class SkipProjectComponent<T> : PatchMethod<T> where T : PatchMethod<T>, new()
        {
            protected abstract string ComponentName { get; }
            private const string NamespacePrefix = "jp.lilxyzw.editortoolbox.";

            private MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(NamespacePrefix + ComponentName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{LilEditorToolboxProjectPatches.Instance.QualifiedName}.skip-{ComponentName}";

            public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox " + ComponentName;

            public override MethodInfo? TargetMethod => FindTarget();

            // A Prefix declared on this generic base class resolves to an open generic method through reflection,
            // which Harmony cannot unpatch. Share one closed non-generic prefix instead.
            public override MethodInfo? TargetPrefix =>
                ReflectionUtils.FindMethod(typeof(ProjectComponentSkipPatch), "Prefix");

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && FindTarget() != null;
        }

        [UsedImplicitly]
        private sealed class SkipOverlayFileInFolder : SkipProjectComponent<SkipOverlayFileInFolder>
        {
            protected override string ComponentName => "OverlayFileInFolder";
        }

        [UsedImplicitly]
        private sealed class SkipIconOverlay : SkipProjectComponent<SkipIconOverlay>
        {
            protected override string ComponentName => "IconOverlay";
        }

        [UsedImplicitly]
        private sealed class SkipAlternatingProjectBackground : SkipProjectComponent<SkipAlternatingProjectBackground>
        {
            protected override string ComponentName => "AlternatingProjectBackground";
        }

        [UsedImplicitly]
        private sealed class SkipUnitypackageHilighter : SkipProjectComponent<SkipUnitypackageHilighter>
        {
            protected override string ComponentName => "UnitypackageHilighter";
        }

        [UsedImplicitly]
        private sealed class SkipExtensionDrawer : SkipProjectComponent<SkipExtensionDrawer>
        {
            protected override string ComponentName => "ExtensionDrawer";
        }

        [UsedImplicitly]
        private sealed class SkipPrefabInfo : SkipProjectComponent<SkipPrefabInfo>
        {
            protected override string ComponentName => "PrefabInfo";
        }

        [UsedImplicitly]
        private sealed class SkipMaterialVariant : SkipProjectComponent<SkipMaterialVariant>
        {
            protected override string ComponentName => "MaterialVariant";
        }

        [UsedImplicitly]
        private sealed class SkipMaterialQueue : SkipProjectComponent<SkipMaterialQueue>
        {
            protected override string ComponentName => "MaterialQueue";
        }

        [UsedImplicitly]
        private sealed class SkipMaterialShader : SkipProjectComponent<SkipMaterialShader>
        {
            protected override string ComponentName => "MaterialShader";
        }

        [UsedImplicitly]
        private sealed class SkipProjectLine : SkipProjectComponent<SkipProjectLine>
        {
            protected override string ComponentName => "ProjectLine";
        }

        [UsedImplicitly]
        private sealed class SkipAssetMarker : SkipProjectComponent<SkipAssetMarker>
        {
            protected override string ComponentName => "AssetMarker";
        }
    }
}
#endif
