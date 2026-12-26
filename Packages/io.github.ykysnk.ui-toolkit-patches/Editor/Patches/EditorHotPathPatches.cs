using System;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Throttles third-party editor update loops that otherwise spend a significant part of every editor frame
    ///     doing polling work even while their windows are idle or unfocused. Each patch only applies when its
    ///     target type is present and its preference is enabled.
    /// </summary>
    internal sealed class EditorHotPathPatches : Patch<EditorHotPathPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.hot-paths";
        public override string DisplayName => "UI Toolkit Patches / Editor hot paths";
        public override bool Enabled => true;

        protected override void Execute(Harmony harmony)
        {
        }

        private static MethodInfo? FindTarget(string typeName, string methodName)
        {
            var type = ReflectionUtils.FindType(typeName);
            return type == null ? null : ReflectionUtils.FindMethod(type, methodName);
        }

        /// <summary>
        ///     YGDR Animator Editor runs reflection and AssetDatabase lookups in PollAnimatorWindow every editor
        ///     update, whether or not its window is focused. Limiting it to 4 Hz removes roughly 10 ms per editor
        ///     frame while keeping the view in sync within a quarter second.
        /// </summary>
        private sealed class ThrottleYgdrAnimatorPolling : PatchMethod<ThrottleYgdrAnimatorPolling>
        {
            private const string TargetTypeName = "YGDR.Editor.Animation.AnimationEditorWindow";
            private const double MinIntervalSeconds = 0.25;
            private static double _nextAllowedAt;

            public override string QualifiedName =>
                $"{EditorHotPathPatches.Instance.QualifiedName}.ygdr-animator-polling";

            public override string DisplayName => "UI Toolkit Patches / YGDR Animator polling";

            public override MethodInfo? TargetMethod => FindTarget(TargetTypeName, "PollAnimatorWindow");

            public override bool Enabled =>
                UiToolkitPatchesPreferences.ThrottleYgdrAnimatorPolling && TargetMethod != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.ThrottleYgdrAnimatorPolling) return true;
                if (EditorApplication.isCompiling || EditorApplication.isUpdating) return false;

                var now = EditorApplication.timeSinceStartup;
                if (now < _nextAllowedAt) return false;
                _nextAllowedAt = now + MinIntervalSeconds;
                return true;
            }
        }

        /// <summary>
        ///     Modular Avatar Extensions' IconGeneratorEditorLogic.Tick walks all tracked icon generators every
        ///     editor frame. Icon refresh intervals are seconds, so running the tick at 10 Hz preserves behavior
        ///     while removing about 3 ms per editor frame.
        /// </summary>
        private sealed class ThrottleIconGeneratorTick : PatchMethod<ThrottleIconGeneratorTick>
        {
            private const string TargetTypeName =
                "io.github.ykysnk.ModularAvatarExtensions.Editor.IconGeneratorEditorLogic";
            private const double MinIntervalSeconds = 0.1;
            private static double _nextAllowedAt;

            public override string QualifiedName =>
                $"{EditorHotPathPatches.Instance.QualifiedName}.icon-generator-tick";

            public override string DisplayName => "UI Toolkit Patches / Icon generator tick";

            public override MethodInfo? TargetMethod => FindTarget(TargetTypeName, "Tick");

            public override bool Enabled =>
                UiToolkitPatchesPreferences.ThrottleIconGeneratorTick && TargetMethod != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.ThrottleIconGeneratorTick) return true;
                if (EditorApplication.isCompiling || EditorApplication.isUpdating) return false;

                var now = EditorApplication.timeSinceStartup;
                if (now < _nextAllowedAt) return false;
                _nextAllowedAt = now + MinIntervalSeconds;
                return true;
            }
        }
    }
}
