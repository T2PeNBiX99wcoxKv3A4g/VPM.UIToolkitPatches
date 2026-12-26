using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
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

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint periodMilliseconds);

        static EditorUpdateRateLimiter()
        {
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                try
                {
                    TimeBeginPeriod(1);
                }
                catch (System.Exception)
                {
                    // Precision sleeps are optional; Thread.Sleep(1) still limits the rate at the default resolution.
                }
            }

            EnsureSubscribed();
        }

        internal static void Reset() => _lastTickTimestamp = 0;

        private static void EnsureSubscribed()
        {
            if (_subscribed) return;
            _subscribed = true;
            EditorApplication.update += OnEditorUpdate;
        }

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
                _lastTickTimestamp = 0;
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastTickTimestamp != 0)
            {
                var targetSeconds = 1.0 / UiToolkitPatchesPreferences.EditorUpdateRateLimitHz;
                var elapsedSeconds = (now - _lastTickTimestamp) / (double)Stopwatch.Frequency;
                var remainingTicks = (long)((targetSeconds - elapsedSeconds) * Stopwatch.Frequency);
                if (remainingTicks > 0)
                {
                    var targetTimestamp = now + remainingTicks;
                    while (Stopwatch.GetTimestamp() < targetTimestamp)
                    {
                        if (ShouldSkip()) break;
                        // Thread.Sleep(1) yields the CPU; the loop stops as soon as the target is reached.
                        Thread.Sleep(1);
                    }
                }
            }

            _lastTickTimestamp = Stopwatch.GetTimestamp();
        }
    }
}
