#if UITP_NDMF
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Optional throttle for NDMF's PropertyMonitor recheck loop. While NDMF preview is active the monitor walks
    ///     every registered object and fires its listeners on each editor update; on a large avatar's preview scene
    ///     that is ~385 objects and around 2 ms per focused frame. Rechecking at 30 Hz keeps preview changes responsive
    ///     while removing most of that steady-state CPU.
    /// </summary>
    internal sealed class NdmfPropertyMonitorThrottlePatches : Patch<NdmfPropertyMonitorThrottlePatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.ndmf-property-monitor";
        public override string DisplayName => "UI Toolkit Patches / NDMF property monitor throttle";
        public override bool Enabled => UiToolkitPatchesPreferences.ThrottleNdmfPropertyMonitor;

        protected override void Execute(Harmony harmony)
        {
        }

        private sealed class ThrottlePropertyMonitorChecks : PatchMethod<ThrottlePropertyMonitorChecks>
        {
            private const string TargetTypeName = "nadena.dev.ndmf.cs.PropertyMonitor";
            private const double MinIntervalSeconds = 1.0 / 30.0;
            private static double _nextAllowedAt;

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "CheckAllObjects");
            }

            public override string QualifiedName =>
                $"{NdmfPropertyMonitorThrottlePatches.Instance.QualifiedName}.check-all-objects";

            public override string DisplayName => "UI Toolkit Patches / NDMF property monitor check";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.ThrottleNdmfPropertyMonitor && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix(ref Task __result)
            {
                if (!UiToolkitPatchesPreferences.ThrottleNdmfPropertyMonitor) return true;

                var now = EditorApplication.timeSinceStartup;
                if (now < _nextAllowedAt)
                {
                    // CheckAllObjectsLoop awaits the returned task and then waits for the next frame; returning a
                    // completed task skips this pass without changing the loop's state machine.
                    __result = Task.CompletedTask;
                    return false;
                }

                _nextAllowedAt = now + MinIntervalSeconds;
                return true;
            }
        }
    }
}
#endif
