using HarmonyLib;
using io.github.ykysnk.UIToolkitPatches.Editor.Patches;
using io.github.ykysnk.utils.Editor.Patches;

[assembly: ExportsPatchLoader(typeof(Loader))]

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    public class Loader : PatchLoader<Loader>
    {
        private static Loader? _active;

        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.patches";
        public override string DisplayName => "UI Toolkit Patches";

        public override void Load(Harmony harmony)
        {
            _active = this;
            Run(StateMachineInspectorPatches.Instance);
            Run(PrefabOverridesPatches.Instance);
            Run(EditorUtilityPatches.Instance);
            Run(ArmatureLockThrottlePatches.Instance);
            Run(NdmfPropertyMonitorThrottlePatches.Instance);
            Run(AdvancedObjectPickerPatches.Instance);
            Run(AssetPreviewerRepaintPatches.Instance);
            Run(UnitySearchPatches.Instance);
            Run(ProjectBrowserRewritePatches.Instance);
            Run(LilEditorToolboxSuffixPatches.Instance);
            Run(LilEditorToolboxHierarchyPatches.Instance);
            Run(LilEditorToolboxProjectBackgroundPatches.Instance);
            Run(LilEditorToolboxSearchBadgePatches.Instance);
        }

        public override void Unload(Harmony harmony)
        {
            if (ReferenceEquals(_active, this)) _active = null;
        }

        internal static void SyncPatches() => _active?.Sync();
    }
}
