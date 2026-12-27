using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Trial replacement of the Project window content with a UI Toolkit view. The native
    ///     <c>UnityEditor.ProjectBrowser</c> window stays alive as the host so window layout, focus, and the Project tab keep
    ///     working; only its IMGUI <c>OnGUI</c> is skipped while the view is attached. Falls back to the native OnGUI when
    ///     the view cannot be created.
    /// </summary>
    internal sealed class ProjectBrowserRewritePatches : Patch<ProjectBrowserRewritePatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.project-browser-rewrite";
        public override string DisplayName => "UI Toolkit Patches / Project Browser rewrite";

        public override bool Enabled => UiToolkitPatchesPreferences.RewriteProjectBrowser;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class SkipNativeProjectBrowserOnGui : PatchMethod<SkipNativeProjectBrowserOnGui>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.skip-native-ongui";

            public override string DisplayName => "UI Toolkit Patches / Project Browser OnGUI";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (__instance == null) return true;
                return !ProjectBrowserRewriteView.EnsureAttached(__instance);
            }
        }
    }
}
