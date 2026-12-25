using System;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using UnityEngine.UIElements;
using InspectorEditor = UnityEditor.Editor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Lets UI Toolkit inspectors render inside Unity's Animator state machine inspector. That inspector calls
    ///     <see cref="InspectorEditor.OnInspectorGUI" /> for every behaviour, so the UI Toolkit tree of a behaviour
    ///     editor never gets a chance to run; asking the inspector for its UI Toolkit root instead gives the
    ///     behaviour editor the same host as other UI Toolkit inspectors.
    /// </summary>
    internal class StateMachineInspectorPatches : Patch<StateMachineInspectorPatches>
    {
        public override bool Enabled => UiToolkitPatchesPreferences.OverrideStateMachineInspector;

        protected override void Execute(Harmony harmony)
        {
        }

        private class CreateInspectorGUI : PatchMethod<CreateInspectorGUI>
        {
            private static readonly MethodInfo? Target =
                ReflectionUtils.FindMethod(typeof(InspectorEditor), nameof(InspectorEditor.CreateInspectorGUI));

            public override MethodInfo? TargetMethod => Target;
            public override string PostfixMethod => nameof(Postfix);
            public override bool Enabled => true;

            private static void Postfix(InspectorEditor __instance, ref VisualElement? __result)
            {
                if (__result != null || __instance == null) return;
                if (!UiToolkitPatchesPreferences.OverrideStateMachineInspector) return;

                try
                {
                    var view = AnimatorStateMachineInspector.Create(__instance);
                    if (view != null) __result = view;
                }
                catch (Exception e)
                {
                    LogWarning2($"Falling back to the IMGUI inspector: {e.Message}");
                }
            }
        }
    }
}
