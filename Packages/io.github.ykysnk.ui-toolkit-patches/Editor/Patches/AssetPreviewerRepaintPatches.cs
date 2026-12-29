#if UITP_ASSET_PREVIEWER
using System;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using JetBrains.Annotations;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Fixes Asset Previewer's hover preview forcing Unity's IMGUI Project window to repaint every editor update
    ///     while the cursor rests over an item. Unity's Project window costs ~9 ms per repaint in a large project, so
    ///     the idle loop burns roughly half a core. The preview still follows mouse movement and hides on leave; only
    ///     repeated repaints while the mouse position is unchanged are skipped.
    /// </summary>
    internal sealed class AssetPreviewerRepaintPatches : Patch<AssetPreviewerRepaintPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.asset-previewer-repaint";
        public override string DisplayName => "UI Toolkit Patches / Asset Previewer repaint loop";
        public override bool Enabled => UiToolkitPatchesPreferences.FixAssetPreviewerRepaintLoop;

        protected override void Execute(Harmony harmony)
        {
        }

        private sealed class SkipIdleRepaintLoop : PatchMethod<SkipIdleRepaintLoop>
        {
            private const string TargetTypeName = "GekikaraStore.AssetPreviewer.AssetPreviewer";

            private static readonly Type? TargetType = ReflectionUtils.FindType(TargetTypeName);
            private static readonly FieldAccess HoveringField =
                TargetType != null ? Reflect.For(TargetType).Field("_isHovering") : default;
            private static readonly FieldAccess ProjectWindowField =
                TargetType != null ? Reflect.For(TargetType).Field("_projectWindow") : default;
            private static readonly Func<Vector2>? GetMousePosition =
                ReflectionWrapper.TryGetDelegate<Func<Vector2>>(typeof(UnityEditor.Editor), "GetCurrentMousePosition");

            private static Vector2 _lastMousePosition;
            private static bool _hasMousePosition;

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnEditorUpdate");
            }

            public override string QualifiedName =>
                $"{AssetPreviewerRepaintPatches.Instance.QualifiedName}.skip-idle-loop";

            public override string DisplayName => "UI Toolkit Patches / Asset Previewer update";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.FixAssetPreviewerRepaintLoop && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.FixAssetPreviewerRepaintLoop) return true;
                if (GetMousePosition == null || !HoveringField.Exists) return true;

                Vector2 mouse;
                try
                {
                    mouse = GetMousePosition();
                }
                catch (Exception)
                {
                    return true;
                }

                var moved = !_hasMousePosition || mouse != _lastMousePosition;
                if (moved)
                {
                    _hasMousePosition = true;
                    _lastMousePosition = mouse;
                }

                if (!HoveringField.TryGet<bool>(out var hovering)) return true;

                // Cursor is resting on a Project item: the preview is already visible; skip the update that would
                // request another Project window repaint and leave the preview intact until the mouse moves.
                if (hovering && !moved) return false;

                if (moved && !hovering && ProjectWindowField.TryGet<EditorWindow>(out var projectWindow) &&
                    projectWindow != null && ReferenceEquals(EditorWindow.mouseOverWindow, projectWindow))
                {
                    // One repaint lets OnProjectWindowItemGUI detect the item under the moved cursor and show its preview.
                    EditorApplication.RepaintProjectWindow();
                }

                return true;
            }
        }
    }
}
#endif
