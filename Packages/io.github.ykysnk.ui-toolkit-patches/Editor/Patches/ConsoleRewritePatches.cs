using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Trial replacement of the Unity Console window content with a UI Toolkit view. The native
    ///     <c>UnityEditor.ConsoleWindow</c> stays alive as the host so the Console tab and window layout keep working;
    ///     only its IMGUI <c>OnGUI</c> is skipped while the view is attached. Falls back to the native OnGUI when the
    ///     view cannot be created.
    /// </summary>
    internal sealed class ConsoleRewritePatches : Patch<ConsoleRewritePatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.console-rewrite";
        public override string DisplayName => "UI Toolkit Patches / Console rewrite";

        public override bool Enabled => UiToolkitPatchesPreferences.RewriteConsole;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class SkipNativeConsoleOnGui : PatchMethod<SkipNativeConsoleOnGui>
        {
            private const string ConsoleWindowTypeName = "UnityEditor.ConsoleWindow";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ConsoleWindowTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{ConsoleRewritePatches.Instance.QualifiedName}.skip-native-ongui";
            public override string DisplayName => "UI Toolkit Patches / Console OnGUI";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteConsole && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance)
            {
                if (!UiToolkitPatchesPreferences.RewriteConsole) return true;
                if (__instance == null) return true;
                return !ConsoleRewriteView.EnsureAttached(__instance);
            }
        }
    }
}
