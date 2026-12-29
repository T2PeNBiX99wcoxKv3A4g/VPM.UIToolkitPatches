using System;
using System.Runtime.InteropServices;
using System.Threading;
using Cysharp.Threading.Tasks;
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
        private const double PressureCheckIntervalSeconds = 5.0;
        private const double PressureCooldownSeconds = 30.0;
        private const long PressureGrowthBytes = 256L * 1048576L;
        private const long LowYieldThresholdBytes = 16L * 1048576L;
        private const int MaxLowYieldBackoffShift = 2;
        private const int MaxEffectiveIntervalSeconds = 3600;

        private static double _nextCleanupAt;
        private static double _nextPressureCheckAt;
        private static double _lastCleanupAt = -1000.0;
        private static long _lastAllocatedAfterCleanup = -1;
        private static bool _trimFailureLogged;
        private static bool _subscribed;
        private static EditorAsyncLoop? _loop;
        private static int _lowYieldCleanupCount;

        static EditorMemoryMaintenance()
        {
            _lastAllocatedAfterCleanup = Profiler.GetTotalAllocatedMemoryLong();
            ApplyPreference();
        }

        internal static void ApplyPreference()
        {
            var shouldSubscribe = UiToolkitPatchesPreferences.AutoCleanupUnusedAssets;
            if (shouldSubscribe == _subscribed)
            {
                ResetTimer();
                return;
            }

            _subscribed = shouldSubscribe;
            if (shouldSubscribe)
            {
                ResetTimer();
                StartLoop();
            }
            else
            {
                StopLoop();
                _nextCleanupAt = 0;
                _nextPressureCheckAt = 0;
            }
        }

        private static void StartLoop()
        {
            _loop ??= new EditorAsyncLoop(RunLoopAsync);
            _loop.Start();
        }

        private static void StopLoop() => _loop?.Stop();

        private static async UniTaskVoid RunLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    await UniTask.Delay(250, DelayType.Realtime, cancellationToken: cancellationToken);
                    if (cancellationToken.IsCancellationRequested) return;
                    try
                    {
                        OnEditorUpdate();
                    }
                    catch (Exception exception)
                    {
                        Utils.LogWarning(nameof(EditorMemoryMaintenance),
                            "Memory maintenance update failed: " + exception.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The automatic cleanup loop was disabled.
            }
        }

        internal static void ResetTimer()
        {
            _nextCleanupAt = 0;
            _nextPressureCheckAt = 0;
            _lowYieldCleanupCount = 0;
            _lastAllocatedAfterCleanup = Profiler.GetTotalAllocatedMemoryLong();
        }

        private static int GetEffectiveIntervalSeconds()
        {
            var interval = UiToolkitPatchesPreferences.AutoCleanupIntervalSeconds;
            if (_lowYieldCleanupCount <= 0) return interval;
            var factor = 1 << Mathf.Min(_lowYieldCleanupCount, MaxLowYieldBackoffShift);
            return Mathf.Min(interval * factor, MaxEffectiveIntervalSeconds);
        }

        private static void OnEditorUpdate()
        {
            if (!UiToolkitPatchesPreferences.AutoCleanupUnusedAssets)
            {
                _nextCleanupAt = 0;
                _nextPressureCheckAt = 0;
                return;
            }

            var now = EditorApplication.timeSinceStartup;
            if (_nextCleanupAt <= 0)
                _nextCleanupAt = now + GetEffectiveIntervalSeconds();
            if (_nextPressureCheckAt <= 0)
                _nextPressureCheckAt = now;

            if (now >= _nextPressureCheckAt)
            {
                _nextPressureCheckAt = now + PressureCheckIntervalSeconds;
                var thresholdBytes = (long)UiToolkitPatchesPreferences.AutoCleanupMemoryThresholdMB * 1048576L;
                var allocated = Profiler.GetTotalAllocatedMemoryLong();
                if (_lastAllocatedAfterCleanup < 0) _lastAllocatedAfterCleanup = allocated;
                if (allocated >= thresholdBytes && allocated - _lastAllocatedAfterCleanup >= PressureGrowthBytes &&
                    now - _lastCleanupAt >= PressureCooldownSeconds && !IsBusy())
                {
                    _nextCleanupAt = now + GetEffectiveIntervalSeconds();
                    CleanupNow(false);
                    return;
                }
            }

            if (now < _nextCleanupAt) return;

            if (IsBusy())
            {
                _nextCleanupAt = now + 5.0;
                return;
            }

            _nextCleanupAt = now + GetEffectiveIntervalSeconds();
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
            var workingSetBefore = GetWorkingSetBytes();

            // UnloadUnusedAssetsImmediate already releases unreferenced native assets; a full managed GC is
            // reserved for the explicit menu/preferences action because it can stall a large editor for ~1s.
            if (collectManaged)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            EditorUtility.UnloadUnusedAssetsImmediate(true);

            if (UiToolkitPatchesPreferences.TrimWorkingSetAfterCleanup)
                TrimWorkingSet(log);

            _lastCleanupAt = EditorApplication.timeSinceStartup;
            _lastAllocatedAfterCleanup = Profiler.GetTotalAllocatedMemoryLong();

            // UnloadUnusedAssetsImmediate scans the whole loaded object set on the main thread (~350 ms in a large
            // project even when it releases almost nothing), so automatic cleanup backs off when it frees little
            // memory.
            if (log || allocatedBefore - _lastAllocatedAfterCleanup >= LowYieldThresholdBytes)
            {
                _lowYieldCleanupCount = 0;
            }
            else if (_lowYieldCleanupCount < MaxLowYieldBackoffShift)
            {
                _lowYieldCleanupCount++;
            }

            if (!log) return;

            var allocatedAfter = Profiler.GetTotalAllocatedMemoryLong();
            var reservedAfter = Profiler.GetTotalReservedMemoryLong();
            var managedAfter = Profiler.GetMonoUsedSizeLong();
            var workingSetAfter = GetWorkingSetBytes();
            Utils.Log(nameof(EditorMemoryMaintenance),
                $"Editor memory cleanup: allocated {ToMB(allocatedBefore)} -> {ToMB(allocatedAfter)}, " +
                $"reserved {ToMB(reservedBefore)} -> {ToMB(reservedAfter)}, " +
                $"managed {ToMB(managedBefore)} -> {ToMB(managedAfter)}, " +
                $"working set {ToMB(workingSetBefore)} -> {ToMB(workingSetAfter)}.");
        }

        private static long GetWorkingSetBytes()
        {
            try
            {
                return System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr minWorkingSetSize,
            IntPtr maxWorkingSetSize);

        private static void TrimWorkingSet(bool log)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) return;

            try
            {
                SetProcessWorkingSetSize(new IntPtr(-1), new IntPtr(-1), new IntPtr(-1));
            }
            catch (Exception exception)
            {
                if (!_trimFailureLogged)
                {
                    _trimFailureLogged = true;
                    Utils.LogWarning(nameof(EditorMemoryMaintenance),
                        $"Could not trim the editor working set: {exception.Message}");
                }
            }
        }

        private static string ToMB(long bytes) => $"{bytes / 1048576L} MB";
    }
}
