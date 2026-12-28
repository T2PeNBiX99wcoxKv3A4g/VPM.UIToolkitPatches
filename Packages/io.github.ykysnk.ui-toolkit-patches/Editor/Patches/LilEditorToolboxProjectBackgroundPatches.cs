using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     The rewritten Project Browser draws alternating row backgrounds itself with UI Toolkit TreeView styles and
    ///     grid row classes. lilEditorToolbox's AlternatingProjectBackground draws on top using the callback rect's
    ///     screen y parity; when the list is scrolled, that parity no longer matches the row index and every row can
    ///     receive the tint (or double-tint). Skip only that background component while the rewrite is active.
    /// </summary>
    internal sealed class LilEditorToolboxProjectBackgroundPatches : Patch<LilEditorToolboxProjectBackgroundPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.lil-editor-toolbox-project-background";
        public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox project background";
        public override bool Enabled => UiToolkitPatchesPreferences.RewriteProjectBrowser;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class SkipAlternatingProjectBackground : PatchMethod<SkipAlternatingProjectBackground>
        {
            private const string TargetTypeName = "jp.lilxyzw.editortoolbox.AlternatingProjectBackground";

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{LilEditorToolboxProjectBackgroundPatches.Instance.QualifiedName}.skip-alternating-background";

            public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox alternating project background";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                return !UiToolkitPatchesPreferences.RewriteProjectBrowser;
            }
        }
    }
}
