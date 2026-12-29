using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Caps the editor update loop rate while editing. Once the expensive per-frame callbacks are throttled the
    ///     editor can spin EditorApplication.update at several thousand ticks per second because per-frame work is
    ///     tiny; that drives every other update subscriber (including Burst job scheduling such as Modular Avatar's
    ///     armature lock) far faster than needed. Sleeping the main thread to the configured rate keeps the editor
    ///     responsive at 120 Hz while removing most idle CPU use.
    /// </summary>
    [InitializeOnLoad]
    internal static class EditorUpdateRateLimiter
    {
        private static long _lastTickTimestamp;
        private static bool _subscribed;
        private static EditorAsyncLoop? _loop;
        private static bool _highResolutionTimer;

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint periodMilliseconds);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint periodMilliseconds);

        static EditorUpdateRateLimiter()
        {
            ApplyPreference();
        }

        internal static void ApplyPreference()
        {
            var shouldSubscribe = UiToolkitPatchesPreferences.LimitEditorUpdateRate;
            if (shouldSubscribe == _subscribed)
            {
                Reset();
                return;
            }

            _subscribed = shouldSubscribe;
            if (shouldSubscribe)
            {
                Reset();
                StartLoop();
            }
            else
            {
                StopLoop();
                Reset();
                SetHighResolutionTimer(false);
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
                    await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                    if (cancellationToken.IsCancellationRequested) return;
                    OnEditorUpdate();
                }
            }
            catch (OperationCanceledException)
            {
                // The editor update rate limiter was disabled.
            }
        }

        internal static void Reset() => _lastTickTimestamp = 0;

        private static bool ShouldSkip()
        {
            return !UiToolkitPatchesPreferences.LimitEditorUpdateRate ||
                   EditorApplication.isCompiling || EditorApplication.isUpdating ||
                   EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer;
        }

        private static void OnEditorUpdate()
        {
            if (ShouldSkip())
            {
                SetHighResolutionTimer(false);
                _lastTickTimestamp = 0;
                return;
            }

            SetHighResolutionTimer(true);

            var now = Stopwatch.GetTimestamp();
            if (_lastTickTimestamp != 0)
            {
                var targetSeconds = 1.0 / UiToolkitPatchesPreferences.EditorUpdateRateLimitHz;
                var elapsedSeconds = (now - _lastTickTimestamp) / (double)Stopwatch.Frequency;
                var remainingMs = (targetSeconds - elapsedSeconds) * 1000.0;
                // One coarse sleep per frame instead of a 1 ms sleep loop: with timeBeginPeriod(1) Sleep(ms)
                // lands within a millisecond and avoids ~1000 main-thread wakeups per second.
                var sleepMs = (int)remainingMs;
                if (sleepMs > 0) Thread.Sleep(sleepMs);
            }

            _lastTickTimestamp = Stopwatch.GetTimestamp();
        }

        private static void SetHighResolutionTimer(bool enabled)
        {
            if (enabled == _highResolutionTimer) return;
            if (Application.platform != RuntimePlatform.WindowsEditor) return;

            try
            {
                if (enabled)
                {
                    TimeBeginPeriod(1);
                    _highResolutionTimer = true;
                }
                else
                {
                    TimeEndPeriod(1);
                    _highResolutionTimer = false;
                }
            }
            catch (Exception)
            {
                // Precision sleeps are optional; Thread.Sleep(1) still limits the rate at the default resolution.
                _highResolutionTimer = enabled;
            }
        }
    }
}
