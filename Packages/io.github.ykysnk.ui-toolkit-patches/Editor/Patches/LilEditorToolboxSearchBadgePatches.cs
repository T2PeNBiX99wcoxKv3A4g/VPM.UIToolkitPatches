using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     In search results the rewritten Project Browser appends the full asset location after the name. The native
    ///     lilEditorToolbox project extension labels (material queue, shader, variant, prefab info) are positioned right
    ///     after the name, so they overlap that location. This optional context redirects those labels to start after
    ///     the rendered location label while a search result callback is executing.
    /// </summary>
    internal sealed class LilEditorToolboxSearchBadgePatches : Patch<LilEditorToolboxSearchBadgePatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.lil-editor-toolbox-search-badges";
        public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox search badges";
        public override bool Enabled => UiToolkitPatchesPreferences.RewriteProjectBrowser;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class ShiftSearchBadgeAfterLocation : PatchMethod<ShiftSearchBadgeAfterLocation>
        {
            private const string TargetTypeName = "jp.lilxyzw.editortoolbox.GUIHelper";

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "DrawLabel");
            }

            public override string QualifiedName =>
                $"{LilEditorToolboxSearchBadgePatches.Instance.QualifiedName}.shift-search-badge";

            public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox search badge";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && FindTarget() != null;

            [UsedImplicitly]
            private static void Prefix(ref Rect currentRect)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return;
                var locationEndX = SearchResultBadgeLayout.LocationEndX;
                if (locationEndX <= 0f) return;
                if (currentRect.xMin < locationEndX) currentRect.xMin = locationEndX;
            }
        }
    }

    internal static class SearchResultBadgeLayout
    {
        internal static float LocationEndX { get; private set; }

        internal static void SetLocationEndX(float value) => LocationEndX = value;

        internal static void Clear() => LocationEndX = 0f;
    }
}
