using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.utils;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Starts an editor-side UniTask loop after the editor has finished loading and UniTask's player loop is ready,
    ///     and restarts it after play mode clears the player loop when domain reload is disabled.
    /// </summary>
    internal sealed class EditorAsyncLoop
    {
        private readonly Func<CancellationToken, UniTaskVoid> _loop;
        private CancellationTokenSource? _cts;
        private bool _requested;

        internal EditorAsyncLoop(Func<CancellationToken, UniTaskVoid> loop)
        {
            _loop = loop ?? throw new ArgumentNullException(nameof(loop));
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        internal bool IsRunning => _cts != null;

        internal void Start()
        {
            _requested = true;
            if (_cts != null) return;
            EditorApplication.delayCall -= StartOnMainThread;
            EditorApplication.delayCall += StartOnMainThread;
        }

        internal void Stop()
        {
            _requested = false;
            Cancel();
            EditorApplication.delayCall -= StartOnMainThread;
        }

        private void StartOnMainThread()
        {
            if (!_requested || _cts != null) return;
            if (!PlayerLoopHelper.IsMainThread)
            {
                EditorApplication.delayCall -= StartOnMainThread;
                EditorApplication.delayCall += StartOnMainThread;
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            try
            {
                _loop(cts.Token).Forget();
            }
            catch (Exception exception)
            {
                _cts = null;
                cts.Dispose();
                Utils.LogWarning(nameof(EditorAsyncLoop), "Could not start an editor async loop: " + exception.Message);
            }
        }

        private void Cancel()
        {
            var cts = _cts;
            _cts = null;
            if (cts == null) return;
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode || !_requested) return;
            // UniTask clears its editor player-loop tasks when entering or leaving play mode. Cancel the old token and
            // start a fresh loop after the transition callbacks have finished.
            Cancel();
            EditorApplication.delayCall -= StartOnMainThread;
            EditorApplication.delayCall += StartOnMainThread;
        }
    }
}
