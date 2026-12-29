#if UITP_LIL_EDITOR_TOOLBOX
using System.Collections.Generic;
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
    ///     Optional fast path for lilEditorToolbox's Hierarchy PolygonCounter. The original calls
    ///     <c>GetComponentsInChildren&lt;SkinnedMeshRenderer&gt;</c> and <c>GetComponentsInChildren&lt;MeshFilter&gt;</c>
    ///     for every visible Hierarchy row and allocates <c>sharedMesh.triangles</c> arrays on every repaint; a single
    ///     root row walks the entire descendant tree and each child row walks its subtree again. The replacement walks
    ///     active children directly, caches subtree index counts for the current editor frame and reads
    ///     <c>Mesh.GetIndexCount</c> instead of allocating triangle arrays. Active child handling matches Unity's
    ///     default <c>GetComponentsInChildren</c> behavior (the queried object itself is included; inactive child
    ///     objects and their subtrees are skipped).
    /// </summary>
    internal sealed class LilEditorToolboxHierarchyPatches : Patch<LilEditorToolboxHierarchyPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.lil-editor-toolbox-hierarchy";
        public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox hierarchy";
        public override bool Enabled => UiToolkitPatchesPreferences.OptimizeLilEditorToolboxPolygonCounter;

        protected override void Execute(Harmony harmony)
        {
        }

        [UsedImplicitly]
        private sealed class FastHierarchyPolygonCounter : PatchMethod<FastHierarchyPolygonCounter>
        {
            private const string TargetTypeName = "jp.lilxyzw.editortoolbox.PolygonCounter";
            private const string SettingsTypeName = "jp.lilxyzw.editortoolbox.EditorToolboxSettings";
            private const float Width = 56f;

            private static readonly Dictionary<Transform, long> SubtreeIndexCounts = new();
            private static readonly Dictionary<int, long> MeshIndexCounts = new();
            private static bool _eventsHooked;
            private static int _cacheFrame = -1;

            private static MethodInfo? FindTarget()
            {
                var type = ReflectionUtils.FindType(TargetTypeName);
                return type == null ? null : ReflectionUtils.FindMethod(type, "OnGUI");
            }

            public override string QualifiedName =>
                $"{LilEditorToolboxHierarchyPatches.Instance.QualifiedName}.fast-polygon-counter";

            public override string DisplayName => "UI Toolkit Patches / lilEditorToolbox polygon counter";

            public override MethodInfo? TargetMethod => FindTarget();

            public override bool Enabled =>
                UiToolkitPatchesPreferences.OptimizeLilEditorToolboxPolygonCounter && FindTarget() != null;

            [UsedImplicitly]
            private static bool Prefix(ref Rect currentRect, GameObject gameObject)
            {
                if (!UiToolkitPatchesPreferences.OptimizeLilEditorToolboxPolygonCounter) return true;
                if (gameObject == null) return true;

                var settingsType = ReflectionUtils.FindType(SettingsTypeName);
                if (settingsType == null) return true;
                if (!Reflect.For(settingsType).Property("instance").TryGet<object>(out var settings) ||
                    settings == null) return true;
                if (!Reflect.For(settings!).Field("hierarchyIncludeChildObjectPolygons")
                        .TryGet<bool>(out var includeChildren)) return true;

                RefreshCacheIfNeeded();

                var indexCount = includeChildren
                    ? GetSubtreeIndexCount(gameObject.transform)
                    : GetOwnIndexCount(gameObject);
                if (indexCount > 0)
                {
                    currentRect.x -= Width;
                    currentRect.width = Width;
                    EditorGUI.LabelField(currentRect, "\u25B3" + (indexCount / 3));
                }

                return false;
            }

            private static void RefreshCacheIfNeeded()
            {
                if (!_eventsHooked)
                {
                    _eventsHooked = true;
                    EditorApplication.hierarchyChanged += ClearCache;
                    EditorApplication.projectChanged += ClearCache;
                    Undo.undoRedoPerformed += ClearCache;
                    ObjectChangeEvents.changesPublished += OnObjectChanges;
                }

                // In play mode and animation preview, scripts can change active states or meshes without
                // ObjectChangeEvents, so keep that state fresh every editor frame. In edit mode the event
                // subscriptions invalidate the cache whenever the hierarchy or an object changes.
                if (!EditorApplication.isPlayingOrWillChangePlaymode && !AnimationMode.InAnimationMode()) return;

                var frame = Time.frameCount;
                if (frame == _cacheFrame) return;
                _cacheFrame = frame;
                ClearCache();
            }

            private static void OnObjectChanges(ref ObjectChangeEventStream stream) => ClearCache();

            private static void ClearCache()
            {
                SubtreeIndexCounts.Clear();
                MeshIndexCounts.Clear();
            }

            private static long GetSubtreeIndexCount(Transform transform)
            {
                if (SubtreeIndexCounts.TryGetValue(transform, out var cached)) return cached;

                var total = GetOwnIndexCount(transform.gameObject);
                var childCount = transform.childCount;
                for (var index = 0; index < childCount; index++)
                {
                    var child = transform.GetChild(index);
                    if (!child.gameObject.activeSelf) continue;
                    total += GetSubtreeIndexCount(child);
                }

                SubtreeIndexCounts[transform] = total;
                return total;
            }

            private static long GetOwnIndexCount(GameObject gameObject)
            {
                long total = 0;
                if (gameObject.TryGetComponent<SkinnedMeshRenderer>(out var skinnedMeshRenderer) &&
                    skinnedMeshRenderer.sharedMesh != null)
                    total += GetMeshIndexCount(skinnedMeshRenderer.sharedMesh);
                if (gameObject.TryGetComponent<MeshFilter>(out var meshFilter) &&
                    meshFilter.sharedMesh != null)
                    total += GetMeshIndexCount(meshFilter.sharedMesh);
                return total;
            }

            private static long GetMeshIndexCount(Mesh mesh)
            {
                var instanceId = mesh.GetInstanceID();
                if (MeshIndexCounts.TryGetValue(instanceId, out var cached)) return cached;

                long total = 0;
                var subMeshCount = mesh.subMeshCount;
                for (var index = 0; index < subMeshCount; index++)
                    total += mesh.GetIndexCount(index);
                MeshIndexCounts[instanceId] = total;
                return total;
            }
        }
    }
}
#endif
