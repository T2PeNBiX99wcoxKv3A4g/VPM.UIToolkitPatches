using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor.Search;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Optional speed-up for Unity's advanced object picker. The picker context asks for the unindexed "adb" (Asset
    ///     Database) provider alongside the indexed "asset" provider; the adb provider walks every matching asset through
    ///     HierarchyProperty.pptrValue, which loads full asset data (including Texture2D pixel data) just to enumerate
    ///     instance IDs. Removing it leaves the indexed Project and Hierarchy providers, making filter-only searches
    ///     such as t:Texture return in milliseconds instead of loading every matching asset.
    /// </summary>
    internal sealed class AdvancedObjectPickerPatches : Patch<AdvancedObjectPickerPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.advanced-object-picker";
        public override string DisplayName => "UI Toolkit Patches / Advanced object picker speed";
        public override bool Enabled => UiToolkitPatchesPreferences.SpeedUpAdvancedObjectPicker;

        protected override void Execute(Harmony harmony)
        {
        }

        private sealed class SkipUnindexedAdbProvider : PatchMethod<SkipUnindexedAdbProvider>
        {
            private const string TargetTypeName = "UnityEditor.Search.DefaultAdvancedObjectSelector";

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "GetObjectSelectorProviders");
            }

            public override string QualifiedName =>
                $"{AdvancedObjectPickerPatches.Instance.QualifiedName}.skip-adb-provider";

            public override string DisplayName => "UI Toolkit Patches / Advanced object picker providers";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.SpeedUpAdvancedObjectPicker && FindTarget() != null;

            [UsedImplicitly]
            private static void Postfix(ref IEnumerable<SearchProvider> __result)
            {
                if (!UiToolkitPatchesPreferences.SpeedUpAdvancedObjectPicker || __result == null) return;
                __result = WithoutUnindexedProvider(__result);
            }

            private static IEnumerable<SearchProvider> WithoutUnindexedProvider(
                IEnumerable<SearchProvider> providers)
            {
                foreach (var provider in providers)
                {
                    if (provider == null || provider.id == "adb") continue;
                    yield return provider;
                }
            }
        }
    }
}
