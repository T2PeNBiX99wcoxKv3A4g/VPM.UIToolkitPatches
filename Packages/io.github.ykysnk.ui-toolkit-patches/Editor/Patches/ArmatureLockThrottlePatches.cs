#if UITP_MODULAR_AVATAR
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Optional throttle for Modular Avatar's armature-lock editor loop. The armature lock schedules four Burst
    ///     jobs and completes them on every editor update; on avatars with many merged armatures that is a large
    ///     share of per-frame CPU (and dominates worker threads when the editor update loop is not rate-limited).
    ///     Updating at 30 Hz keeps the locked preview responsive while removing most of that cost.
    /// </summary>
    internal sealed class ArmatureLockThrottlePatches : Patch<ArmatureLockThrottlePatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.armature-lock";
        public override string DisplayName => "UI Toolkit Patches / Armature lock throttle";
        public override bool Enabled => UiToolkitPatchesPreferences.ThrottleModularAvatarArmatureLock;

        protected override void Execute(Harmony harmony)
        {
        }

        private sealed class ThrottleArmatureLockUpdate : PatchMethod<ThrottleArmatureLockUpdate>
        {
            private const string TargetTypeName =
                "nadena.dev.modular-avatar.core.armature_lock.UpdateLoopController";
            private const double MinIntervalSeconds = 1.0 / 30.0;
            private static double _nextAllowedAt;

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "Update");
            }

            public override string QualifiedName =>
                $"{ArmatureLockThrottlePatches.Instance.QualifiedName}.update";

            public override string DisplayName => "UI Toolkit Patches / Armature lock update";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.ThrottleModularAvatarArmatureLock && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.ThrottleModularAvatarArmatureLock) return true;
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode)
                    return false;

                var now = EditorApplication.timeSinceStartup;
                if (now < _nextAllowedAt) return false;
                _nextAllowedAt = now + MinIntervalSeconds;
                return true;
            }
        }
    }
}
#endif
