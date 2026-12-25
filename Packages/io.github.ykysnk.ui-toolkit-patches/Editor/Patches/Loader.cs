using HarmonyLib;
using io.github.ykysnk.UIToolkitPatches.Editor.Patches;
using io.github.ykysnk.utils.Editor.Patches;

[assembly: ExportsPatchLoader(typeof(Loader))]

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    public class Loader : PatchLoader<Loader>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.patches";
        public override string DisplayName => "UI Toolkit Patches";

        public override void Load(Harmony harmony)
        {
            Run(StateMachineInspectorPatches.Instance);
            Run(PrefabOverridesPatches.Instance);
            Run(EditorUtilityPatches.Instance);
        }
    }
}
