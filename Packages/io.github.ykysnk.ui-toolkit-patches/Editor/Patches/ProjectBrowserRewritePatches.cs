using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;
using UnityEditor.ProjectWindowCallback;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Trial replacement of the Project window content with a UI Toolkit view. The native
    ///     <c>UnityEditor.ProjectBrowser</c> window stays alive as the host so window layout, focus, and the Project tab keep
    ///     working; only its IMGUI <c>OnGUI</c> is skipped while the view is attached. Falls back to the native OnGUI when
    ///     the view cannot be created.
    /// </summary>
    internal sealed class ProjectBrowserRewritePatches : Patch<ProjectBrowserRewritePatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.project-browser-rewrite";
        public override string DisplayName => "UI Toolkit Patches / Project Browser rewrite";

        public override bool Enabled => UiToolkitPatchesPreferences.RewriteProjectBrowser;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class RedirectNativeRename : PatchMethod<RedirectNativeRename>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "RenameSelectedAssets");
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.redirect-rename";

            public override string DisplayName => "UI Toolkit Patches / Project Browser rename";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                ProjectBrowserRewriteView.TryBeginInlineRename(EditorWindow.focusedWindow);
                return false;
            }
        }

        [UsedImplicitly]
        private sealed class BeginNameEditingInRewrite : PatchMethod<BeginNameEditingInRewrite>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null
                    ? null
                    : type.GetMethod("BeginPreimportedNameEditing",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.begin-name-editing";

            public override string DisplayName => "UI Toolkit Patches / Project Browser create asset naming";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance, int instanceID, EndNameEditAction endAction,
                string pathName, Texture2D icon, string resourceFile, bool selectAssetBeingCreated)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (!ProjectBrowserRewriteView.TryGetAttachedView(__instance, out var view) || view == null)
                    return true;
                view.BeginCreateAsset(instanceID, endAction, pathName, icon, resourceFile,
                    selectAssetBeingCreated);
                return false;
            }
        }

        [UsedImplicitly]
        private sealed class SkipNativeProjectBrowserOnGui : PatchMethod<SkipNativeProjectBrowserOnGui>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.skip-native-ongui";

            public override string DisplayName => "UI Toolkit Patches / Project Browser OnGUI";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (__instance == null) return true;
                return !ProjectBrowserRewriteView.EnsureAttached(__instance);
            }
        }

        [UsedImplicitly]
        private sealed class FrameObjectInRewrite : PatchMethod<FrameObjectInRewrite>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null
                    ? null
                    : ReflectionUtils.FindMethod(type, "FrameObject", typeof(int), typeof(bool));
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.frame-object";

            public override string DisplayName => "UI Toolkit Patches / Project Browser frame asset";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance, int instanceID, bool ping)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (!ProjectBrowserRewriteView.TryGetAttachedView(__instance, out var view) || view == null)
                    return true;
                view.FrameAsset(instanceID, ping);
                return false;
            }
        }

        [UsedImplicitly]
        private sealed class ShowFolderContentsInRewrite : PatchMethod<ShowFolderContentsInRewrite>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null
                    ? null
                    : ReflectionUtils.FindMethod(type, "ShowFolderContents", typeof(int), typeof(bool));
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.show-folder-contents";

            public override string DisplayName => "UI Toolkit Patches / Project Browser show folder";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance, int folderInstanceID, bool revealAndFrameInFolderTree)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (!ProjectBrowserRewriteView.TryGetAttachedView(__instance, out var view) || view == null)
                    return true;
                if (folderInstanceID != 0) view.ShowFolderContents(folderInstanceID, revealAndFrameInFolderTree);
                return false;
            }
        }

        [UsedImplicitly]
        private sealed class ShowObjectsInListInRewrite : PatchMethod<ShowObjectsInListInRewrite>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null
                    ? null
                    : ReflectionUtils.FindMethod(type, "ShowObjectsInList", typeof(int[]));
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.show-objects-in-list";

            public override string DisplayName => "UI Toolkit Patches / Project Browser show objects";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance, int[] instanceIDs)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (!ProjectBrowserRewriteView.TryGetAttachedView(__instance, out var view) || view == null)
                    return true;
                view.ShowObjectsInList(instanceIDs);
                return false;
            }
        }

        [UsedImplicitly]
        private sealed class SkipNativeOnSelectionChange : PatchMethod<SkipNativeOnSelectionChange>
        {
            private const string ProjectBrowserTypeName = "UnityEditor.ProjectBrowser";

            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(ProjectBrowserTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnSelectionChange");
            }

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.skip-native-on-selection-change";

            public override string DisplayName => "UI Toolkit Patches / Project Browser selection change";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static bool Prefix(EditorWindow __instance)
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return true;
                if (!ProjectBrowserRewriteView.TryGetAttachedView(__instance, out var view) || view == null)
                    return true;
                view.HandleEditorSelectionChanged();
                return false;
            }
        }

        [UsedImplicitly]
        private sealed class FocusProjectWindowInRewrite : PatchMethod<FocusProjectWindowInRewrite>
        {
            private static readonly MethodInfo? Target =
                ReflectionUtils.FindMethod(typeof(EditorUtility), "FocusProjectWindow");

            public override string QualifiedName =>
                $"{ProjectBrowserRewritePatches.Instance.QualifiedName}.focus-project-window";

            public override string DisplayName => "UI Toolkit Patches / Project Browser focus";

            public override MethodInfo? TargetMethod => Target;

            public override bool Enabled =>
                UiToolkitPatchesPreferences.RewriteProjectBrowser && Target != null;

            [UsedImplicitly]
            private static void Postfix()
            {
                if (!UiToolkitPatchesPreferences.RewriteProjectBrowser) return;
                if (ProjectBrowserRewriteView.TryGetAnyAttachedView(EditorWindow.focusedWindow, out var view) &&
                    view != null)
                    view.FocusProjectWindow();
            }
        }
    }
}
