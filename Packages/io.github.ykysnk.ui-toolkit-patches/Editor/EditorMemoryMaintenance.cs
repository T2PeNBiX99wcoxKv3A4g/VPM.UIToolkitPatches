using System;
using io.github.ykysnk.utils;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Periodically unloads editor assets that are no longer referenced, plus a manual menu command for the
    ///     same cleanup. Unity keeps every asset it touched (scene dependencies, material previews, asset previews)
    ///     resident until unload/GC runs, which can leave gigabytes of textures and meshes in a large project.
    /// </summary>
    [InitializeOnLoad]
    internal static class EditorMemoryMaintenance
    {
        private static double _nextCleanupAt;

        static EditorMemoryMaintenance()
        {
            EditorApplication.update += OnEditorUpdate;
        }

        internal static void ResetTimer() => _nextCleanupAt = 0;

        private static void OnEditorUpdate()
        {
            if (!UiToolkitPatchesPreferences.AutoCleanupUnusedAssets)
            {
                _nextCleanupAt = 0;
                return;
            }

            var now = EditorApplication.timeSinceStartup;
            if (_nextCleanupAt <= 0)
            {
                _nextCleanupAt = now + UiToolkitPatchesPreferences.AutoCleanupIntervalSeconds;
                return;
            }

            if (now < _nextCleanupAt) return;

            if (IsBusy())
            {
                _nextCleanupAt = now + 5.0;
                return;
            }

            _nextCleanupAt = now + UiToolkitPatchesPreferences.AutoCleanupIntervalSeconds;
            CleanupNow(false);
        }

        private static bool IsBusy() =>
            EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer;

        [MenuItem("Tools/UI Toolkit Patches/Clean Up Editor Memory")]
        private static void CleanupFromMenu() => CleanupNow(true, true);

        internal static void CleanupNow(bool log, bool collectManaged = false)
        {
            if (IsBusy())
            {
                if (log)
                    Utils.LogWarning(nameof(EditorMemoryMaintenance),
                        "Skipped memory cleanup while Unity is busy (compiling, updating, playing or building).");
                return;
            }

            var allocatedBefore = Profiler.GetTotalAllocatedMemoryLong();
            var reservedBefore = Profiler.GetTotalReservedMemoryLong();
            var managedBefore = Profiler.GetMonoUsedSizeLong();

            // UnloadUnusedAssetsImmediate already releases unreferenced native assets; a full managed GC is
            // reserved for the explicit menu/preferences action because it can stall a large editor for ~1s.
            if (collectManaged)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            EditorUtility.UnloadUnusedAssetsImmediate(true);

            if (!log) return;

            var allocatedAfter = Profiler.GetTotalAllocatedMemoryLong();
            var reservedAfter = Profiler.GetTotalReservedMemoryLong();
            var managedAfter = Profiler.GetMonoUsedSizeLong();
            Utils.Log(nameof(EditorMemoryMaintenance),
                $"Editor memory cleanup: allocated {ToMB(allocatedBefore)} -> {ToMB(allocatedAfter)}, " +
                $"reserved {ToMB(reservedBefore)} -> {ToMB(reservedAfter)}, " +
                $"managed {ToMB(managedBefore)} -> {ToMB(managedAfter)}.");
        }

        private static string ToMB(long bytes) => $"{bytes / 1048576L} MB";
    }
}
