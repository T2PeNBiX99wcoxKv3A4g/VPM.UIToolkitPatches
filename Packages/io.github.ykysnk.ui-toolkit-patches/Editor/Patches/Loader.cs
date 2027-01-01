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
            Run(ContextMenuPatches.Instance);
            Run(NestedPrefabUnpackPatches.Instance);
#if UITP_MODULAR_AVATAR
            Run(ArmatureLockThrottlePatches.Instance);
#endif
#if UITP_NDMF
            Run(NdmfPropertyMonitorThrottlePatches.Instance);
#endif
            Run(AdvancedObjectPickerPatches.Instance);
#if UITP_ASSET_PREVIEWER
            Run(AssetPreviewerRepaintPatches.Instance);
#endif
            Run(UnitySearchPatches.Instance);
            Run(ProjectBrowserRewritePatches.Instance);
            Run(ConsoleRewritePatches.Instance);
#if UITP_LIL_EDITOR_TOOLBOX
            Run(LilEditorToolboxHierarchyPatches.Instance);
            Run(LilEditorToolboxProjectPatches.Instance);
#endif
#if UITP_MOCHIE_SHADERS
            Run(MochieShaderUpgraderPatches.Instance);
#endif
        }

        public override void Unload(Harmony harmony)
        {
            if (ReferenceEquals(_active, this)) _active = null;
        }

        internal static void SyncPatches() => _active?.Sync();
    }
}
