using io.github.ykysnk.UIToolkitPatches.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal static class UiToolkitPatchesPreferences
    {
        private const string OverrideStateMachineInspectorKey =
            "io.github.ykysnk.ui-toolkit-patches.override-state-machine-inspector";

        private const string OverridePrefabOverridesWindowKey =
            "io.github.ykysnk.ui-toolkit-patches.override-prefab-overrides-window";

        private const string OverrideNativeDialogsKey =
            "io.github.ykysnk.ui-toolkit-patches.override-native-dialogs";

        private const string UseUIToolkitContextMenusKey =
            "io.github.ykysnk.ui-toolkit-patches.use-ui-toolkit-context-menus";

        private const string AutoCleanupUnusedAssetsKey =
            "io.github.ykysnk.ui-toolkit-patches.auto-cleanup-unused-assets";

        private const string AutoCleanupIntervalSecondsKey =
            "io.github.ykysnk.ui-toolkit-patches.auto-cleanup-interval-seconds";

        private const string AutoCleanupMemoryThresholdMBKey =
            "io.github.ykysnk.ui-toolkit-patches.auto-cleanup-memory-threshold-mb";

        private const string TrimWorkingSetAfterCleanupKey =
            "io.github.ykysnk.ui-toolkit-patches.trim-working-set-after-cleanup";

        private const string LimitEditorUpdateRateKey =
            "io.github.ykysnk.ui-toolkit-patches.limit-editor-update-rate";

        private const string EditorUpdateRateLimitHzKey =
            "io.github.ykysnk.ui-toolkit-patches.editor-update-rate-limit-hz";

        private const string ThrottleModularAvatarArmatureLockKey =
            "io.github.ykysnk.ui-toolkit-patches.throttle-modular-avatar-armature-lock";

        private const string ThrottleNdmfPropertyMonitorKey =
            "io.github.ykysnk.ui-toolkit-patches.throttle-ndmf-property-monitor";

        private const string SpeedUpAdvancedObjectPickerKey =
            "io.github.ykysnk.ui-toolkit-patches.speed-up-advanced-object-picker";

        private const string FixAssetPreviewerRepaintLoopKey =
            "io.github.ykysnk.ui-toolkit-patches.fix-asset-previewer-repaint-loop";

        private const string SpeedUpUnitySearchKey =
            "io.github.ykysnk.ui-toolkit-patches.speed-up-unity-search";

        private const string FixUnitySearchFolderScoreKey =
            "io.github.ykysnk.ui-toolkit-patches.fix-unity-search-folder-score";

        private const string RewriteProjectBrowserKey =
            "io.github.ykysnk.ui-toolkit-patches.rewrite-project-browser";

        private const string RewriteConsoleKey =
            "io.github.ykysnk.ui-toolkit-patches.rewrite-console";

        private const string ProjectBrowserShowSuffixKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-show-suffix";

        private const string ProjectBrowserAlternatingBackgroundKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-alternating-background";

        private const string ProjectBrowserHierarchyLinesKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-hierarchy-lines";

        private const string ProjectBrowserFolderContentOverlayKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-folder-content-overlay";

        private const string ProjectBrowserIconOverlayKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-icon-overlay";

        private const string ProjectBrowserAssetMarkerKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-asset-marker";

        private const string ProjectBrowserUnitypackageHighlightKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-unitypackage-highlight";

        private const string ProjectBrowserPrefabInfoKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-prefab-info";

        private const string ProjectBrowserMaterialVariantKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-material-variant";

        private const string ProjectBrowserMaterialQueueKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-material-queue";

        private const string ProjectBrowserMaterialShaderKey =
            "io.github.ykysnk.ui-toolkit-patches.project-browser-material-shader";

        private const string IncreaseAssetImportWorkersKey =
            "io.github.ykysnk.ui-toolkit-patches.increase-asset-import-workers";

        private const string AssetImportWorkerCountKey =
            "io.github.ykysnk.ui-toolkit-patches.asset-import-worker-count";

        private const string OptimizeLilEditorToolboxPolygonCounterKey =
            "io.github.ykysnk.ui-toolkit-patches.optimize-lil-editor-toolbox-polygon-counter";

        private const string OptimizeMochieShaderUpgraderKey =
            "io.github.ykysnk.ui-toolkit-patches.optimize-mochie-shader-upgrader";

        private const int DefaultAutoCleanupIntervalSeconds = 120;
        internal const int MinAutoCleanupIntervalSeconds = 15;
        internal const int MaxAutoCleanupIntervalSeconds = 3600;
        private const int DefaultAutoCleanupMemoryThresholdMB = 2048;
        internal const int MinAutoCleanupMemoryThresholdMB = 256;
        internal const int MaxAutoCleanupMemoryThresholdMB = 16384;
        private const int DefaultEditorUpdateRateLimitHz = 120;
        internal const int MinEditorUpdateRateLimitHz = 15;
        internal const int MaxEditorUpdateRateLimitHz = 240;
        private const int DefaultAssetImportWorkerCount = 8;
        internal const int MinAssetImportWorkerCount = 1;
        internal static int MaxAssetImportWorkerCount => Mathf.Clamp(SystemInfo.processorCount, 1, 64);

        private static bool _autoCleanupUnusedAssets;
        private static int _autoCleanupIntervalSeconds;
        private static int _autoCleanupMemoryThresholdMB;
        private static bool _trimWorkingSetAfterCleanup;
        private static bool _limitEditorUpdateRate;
        private static int _editorUpdateRateLimitHz;
        private static bool _throttleModularAvatarArmatureLock;
        private static bool _throttleNdmfPropertyMonitor;
        private static bool _speedUpAdvancedObjectPicker;
        private static bool _fixAssetPreviewerRepaintLoop;
        private static bool _speedUpUnitySearch;
        private static bool _fixUnitySearchFolderScore;
        private static bool _rewriteProjectBrowser;
        private static bool _rewriteConsole;
        private static bool _projectBrowserShowSuffix;
        private static bool _projectBrowserAlternatingBackground;
        private static bool _projectBrowserHierarchyLines;
        private static bool _projectBrowserFolderContentOverlay;
        private static bool _projectBrowserIconOverlay;
        private static bool _projectBrowserAssetMarker;
        private static bool _projectBrowserUnitypackageHighlight;
        private static bool _projectBrowserPrefabInfo;
        private static bool _projectBrowserMaterialVariant;
        private static bool _projectBrowserMaterialQueue;
        private static bool _projectBrowserMaterialShader;
        private static bool _increaseAssetImportWorkers;
        private static int _assetImportWorkerCount;
        private static bool _optimizeLilEditorToolboxPolygonCounter;
        private static bool _optimizeMochieShaderUpgrader;

        static UiToolkitPatchesPreferences()
        {
            ReloadHotPreferences();
        }

        internal static void ReloadHotPreferences()
        {
            _autoCleanupUnusedAssets = EditorPrefs.GetBool(AutoCleanupUnusedAssetsKey, false);
            _autoCleanupIntervalSeconds = Mathf.Clamp(
                EditorPrefs.GetInt(AutoCleanupIntervalSecondsKey, DefaultAutoCleanupIntervalSeconds),
                MinAutoCleanupIntervalSeconds, MaxAutoCleanupIntervalSeconds);
            _autoCleanupMemoryThresholdMB = Mathf.Clamp(
                EditorPrefs.GetInt(AutoCleanupMemoryThresholdMBKey, DefaultAutoCleanupMemoryThresholdMB),
                MinAutoCleanupMemoryThresholdMB, MaxAutoCleanupMemoryThresholdMB);
            _trimWorkingSetAfterCleanup = EditorPrefs.GetBool(TrimWorkingSetAfterCleanupKey, false);
            _limitEditorUpdateRate = EditorPrefs.GetBool(LimitEditorUpdateRateKey, false);
            _editorUpdateRateLimitHz = Mathf.Clamp(
                EditorPrefs.GetInt(EditorUpdateRateLimitHzKey, DefaultEditorUpdateRateLimitHz),
                MinEditorUpdateRateLimitHz, MaxEditorUpdateRateLimitHz);
            _throttleModularAvatarArmatureLock =
                EditorPrefs.GetBool(ThrottleModularAvatarArmatureLockKey, false);
            _throttleNdmfPropertyMonitor =
                EditorPrefs.GetBool(ThrottleNdmfPropertyMonitorKey, false);
            _speedUpAdvancedObjectPicker =
                EditorPrefs.GetBool(SpeedUpAdvancedObjectPickerKey, false);
            _fixAssetPreviewerRepaintLoop =
                EditorPrefs.GetBool(FixAssetPreviewerRepaintLoopKey, false);
            _speedUpUnitySearch =
                EditorPrefs.GetBool(SpeedUpUnitySearchKey, false);
            _fixUnitySearchFolderScore =
                EditorPrefs.GetBool(FixUnitySearchFolderScoreKey, false);
            _rewriteProjectBrowser =
                EditorPrefs.GetBool(RewriteProjectBrowserKey, false);
            _rewriteConsole =
                EditorPrefs.GetBool(RewriteConsoleKey, false);
            _projectBrowserShowSuffix =
                EditorPrefs.GetBool(ProjectBrowserShowSuffixKey, true);
            _projectBrowserAlternatingBackground =
                EditorPrefs.GetBool(ProjectBrowserAlternatingBackgroundKey, true);
            _projectBrowserHierarchyLines =
                EditorPrefs.GetBool(ProjectBrowserHierarchyLinesKey, true);
            _projectBrowserFolderContentOverlay =
                EditorPrefs.GetBool(ProjectBrowserFolderContentOverlayKey, true);
            _projectBrowserIconOverlay =
                EditorPrefs.GetBool(ProjectBrowserIconOverlayKey, true);
            _projectBrowserAssetMarker =
                EditorPrefs.GetBool(ProjectBrowserAssetMarkerKey, true);
            _projectBrowserUnitypackageHighlight =
                EditorPrefs.GetBool(ProjectBrowserUnitypackageHighlightKey, true);
            _projectBrowserPrefabInfo =
                EditorPrefs.GetBool(ProjectBrowserPrefabInfoKey, true);
            _projectBrowserMaterialVariant =
                EditorPrefs.GetBool(ProjectBrowserMaterialVariantKey, true);
            _projectBrowserMaterialQueue =
                EditorPrefs.GetBool(ProjectBrowserMaterialQueueKey, true);
            _projectBrowserMaterialShader =
                EditorPrefs.GetBool(ProjectBrowserMaterialShaderKey, true);
            _increaseAssetImportWorkers =
                EditorPrefs.GetBool(IncreaseAssetImportWorkersKey, false);
            _assetImportWorkerCount = Mathf.Clamp(
                EditorPrefs.GetInt(AssetImportWorkerCountKey, DefaultAssetImportWorkerCount),
                MinAssetImportWorkerCount, MaxAssetImportWorkerCount);
            _optimizeLilEditorToolboxPolygonCounter =
                EditorPrefs.GetBool(OptimizeLilEditorToolboxPolygonCounterKey, false);
            _optimizeMochieShaderUpgrader =
                EditorPrefs.GetBool(OptimizeMochieShaderUpgraderKey, false);
        }

        internal static bool OverrideStateMachineInspector
        {
            get => EditorPrefs.GetBool(OverrideStateMachineInspectorKey, true);
            set
            {
                if (EditorPrefs.GetBool(OverrideStateMachineInspectorKey, true) == value) return;
                EditorPrefs.SetBool(OverrideStateMachineInspectorKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool OverridePrefabOverridesWindow
        {
            get => EditorPrefs.GetBool(OverridePrefabOverridesWindowKey, true);
            set
            {
                if (EditorPrefs.GetBool(OverridePrefabOverridesWindowKey, true) == value) return;
                EditorPrefs.SetBool(OverridePrefabOverridesWindowKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool OverrideNativeDialogs
        {
            get => EditorPrefs.GetBool(OverrideNativeDialogsKey, false);
            set
            {
                if (EditorPrefs.GetBool(OverrideNativeDialogsKey, false) == value) return;
                EditorPrefs.SetBool(OverrideNativeDialogsKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool UseUIToolkitContextMenus
        {
            get => EditorPrefs.GetBool(UseUIToolkitContextMenusKey, false);
            set
            {
                if (EditorPrefs.GetBool(UseUIToolkitContextMenusKey, false) == value) return;
                EditorPrefs.SetBool(UseUIToolkitContextMenusKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool AutoCleanupUnusedAssets
        {
            get => _autoCleanupUnusedAssets;
            set
            {
                if (_autoCleanupUnusedAssets == value) return;
                _autoCleanupUnusedAssets = value;
                EditorPrefs.SetBool(AutoCleanupUnusedAssetsKey, value);
                EditorMemoryMaintenance.ApplyPreference();
            }
        }

        internal static int AutoCleanupIntervalSeconds
        {
            get => _autoCleanupIntervalSeconds;
            set
            {
                value = Mathf.Clamp(value, MinAutoCleanupIntervalSeconds, MaxAutoCleanupIntervalSeconds);
                if (_autoCleanupIntervalSeconds == value) return;
                _autoCleanupIntervalSeconds = value;
                EditorPrefs.SetInt(AutoCleanupIntervalSecondsKey, value);
                EditorMemoryMaintenance.ResetTimer();
            }
        }

        internal static int AutoCleanupMemoryThresholdMB
        {
            get => _autoCleanupMemoryThresholdMB;
            set
            {
                value = Mathf.Clamp(value, MinAutoCleanupMemoryThresholdMB, MaxAutoCleanupMemoryThresholdMB);
                if (_autoCleanupMemoryThresholdMB == value) return;
                _autoCleanupMemoryThresholdMB = value;
                EditorPrefs.SetInt(AutoCleanupMemoryThresholdMBKey, value);
            }
        }

        internal static bool TrimWorkingSetAfterCleanup
        {
            get => _trimWorkingSetAfterCleanup;
            set
            {
                if (_trimWorkingSetAfterCleanup == value) return;
                _trimWorkingSetAfterCleanup = value;
                EditorPrefs.SetBool(TrimWorkingSetAfterCleanupKey, value);
            }
        }

        internal static bool LimitEditorUpdateRate
        {
            get => _limitEditorUpdateRate;
            set
            {
                if (_limitEditorUpdateRate == value) return;
                _limitEditorUpdateRate = value;
                EditorPrefs.SetBool(LimitEditorUpdateRateKey, value);
                EditorUpdateRateLimiter.ApplyPreference();
            }
        }

        internal static int EditorUpdateRateLimitHz
        {
            get => _editorUpdateRateLimitHz;
            set
            {
                value = Mathf.Clamp(value, MinEditorUpdateRateLimitHz, MaxEditorUpdateRateLimitHz);
                if (_editorUpdateRateLimitHz == value) return;
                _editorUpdateRateLimitHz = value;
                EditorPrefs.SetInt(EditorUpdateRateLimitHzKey, value);
                EditorUpdateRateLimiter.Reset();
            }
        }

        internal static bool ThrottleModularAvatarArmatureLock
        {
            get => _throttleModularAvatarArmatureLock;
            set
            {
                if (_throttleModularAvatarArmatureLock == value) return;
                _throttleModularAvatarArmatureLock = value;
                EditorPrefs.SetBool(ThrottleModularAvatarArmatureLockKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool ThrottleNdmfPropertyMonitor
        {
            get => _throttleNdmfPropertyMonitor;
            set
            {
                if (_throttleNdmfPropertyMonitor == value) return;
                _throttleNdmfPropertyMonitor = value;
                EditorPrefs.SetBool(ThrottleNdmfPropertyMonitorKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool SpeedUpAdvancedObjectPicker
        {
            get => _speedUpAdvancedObjectPicker;
            set
            {
                if (_speedUpAdvancedObjectPicker == value) return;
                _speedUpAdvancedObjectPicker = value;
                EditorPrefs.SetBool(SpeedUpAdvancedObjectPickerKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool FixAssetPreviewerRepaintLoop
        {
            get => _fixAssetPreviewerRepaintLoop;
            set
            {
                if (_fixAssetPreviewerRepaintLoop == value) return;
                _fixAssetPreviewerRepaintLoop = value;
                EditorPrefs.SetBool(FixAssetPreviewerRepaintLoopKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool SpeedUpUnitySearch
        {
            get => _speedUpUnitySearch;
            set
            {
                if (_speedUpUnitySearch == value) return;
                _speedUpUnitySearch = value;
                EditorPrefs.SetBool(SpeedUpUnitySearchKey, value);
                Loader.SyncPatches();
                UnitySearchPatches.ReloadDefaultIndex();
            }
        }

        internal static bool FixUnitySearchFolderScore
        {
            get => _fixUnitySearchFolderScore;
            set
            {
                if (_fixUnitySearchFolderScore == value) return;
                _fixUnitySearchFolderScore = value;
                EditorPrefs.SetBool(FixUnitySearchFolderScoreKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool RewriteProjectBrowser
        {
            get => _rewriteProjectBrowser;
            set
            {
                if (_rewriteProjectBrowser == value) return;
                _rewriteProjectBrowser = value;
                EditorPrefs.SetBool(RewriteProjectBrowserKey, value);
                if (!value) ProjectBrowserRewriteView.DisposeAll();
                Loader.SyncPatches();
                LilEditorToolboxProjectData.SyncAssetMarkerToolbar(value);
                EditorApplication.RepaintProjectWindow();
            }
        }

        internal static bool RewriteConsole
        {
            get => _rewriteConsole;
            set
            {
                if (_rewriteConsole == value) return;
                _rewriteConsole = value;
                EditorPrefs.SetBool(RewriteConsoleKey, value);
                if (!value) ConsoleRewriteView.DisposeAll();
                Loader.SyncPatches();
                if (value)
                {
                    var consoleType = ReflectionUtils.FindType("UnityEditor.ConsoleWindow");
                    if (consoleType != null)
                    {
                        foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                        {
                            if (window.GetType() != consoleType) continue;
                            window.Repaint();
                        }
                    }
                }
            }
        }

        internal static bool ProjectBrowserShowSuffix
        {
            get => _projectBrowserShowSuffix;
            set
            {
                if (_projectBrowserShowSuffix == value) return;
                _projectBrowserShowSuffix = value;
                EditorPrefs.SetBool(ProjectBrowserShowSuffixKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserAlternatingBackground
        {
            get => _projectBrowserAlternatingBackground;
            set
            {
                if (_projectBrowserAlternatingBackground == value) return;
                _projectBrowserAlternatingBackground = value;
                EditorPrefs.SetBool(ProjectBrowserAlternatingBackgroundKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserHierarchyLines
        {
            get => _projectBrowserHierarchyLines;
            set
            {
                if (_projectBrowserHierarchyLines == value) return;
                _projectBrowserHierarchyLines = value;
                EditorPrefs.SetBool(ProjectBrowserHierarchyLinesKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserFolderContentOverlay
        {
            get => _projectBrowserFolderContentOverlay;
            set
            {
                if (_projectBrowserFolderContentOverlay == value) return;
                _projectBrowserFolderContentOverlay = value;
                EditorPrefs.SetBool(ProjectBrowserFolderContentOverlayKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserIconOverlay
        {
            get => _projectBrowserIconOverlay;
            set
            {
                if (_projectBrowserIconOverlay == value) return;
                _projectBrowserIconOverlay = value;
                EditorPrefs.SetBool(ProjectBrowserIconOverlayKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserAssetMarker
        {
            get => _projectBrowserAssetMarker;
            set
            {
                if (_projectBrowserAssetMarker == value) return;
                _projectBrowserAssetMarker = value;
                EditorPrefs.SetBool(ProjectBrowserAssetMarkerKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserUnitypackageHighlight
        {
            get => _projectBrowserUnitypackageHighlight;
            set
            {
                if (_projectBrowserUnitypackageHighlight == value) return;
                _projectBrowserUnitypackageHighlight = value;
                EditorPrefs.SetBool(ProjectBrowserUnitypackageHighlightKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserPrefabInfo
        {
            get => _projectBrowserPrefabInfo;
            set
            {
                if (_projectBrowserPrefabInfo == value) return;
                _projectBrowserPrefabInfo = value;
                EditorPrefs.SetBool(ProjectBrowserPrefabInfoKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserMaterialVariant
        {
            get => _projectBrowserMaterialVariant;
            set
            {
                if (_projectBrowserMaterialVariant == value) return;
                _projectBrowserMaterialVariant = value;
                EditorPrefs.SetBool(ProjectBrowserMaterialVariantKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserMaterialQueue
        {
            get => _projectBrowserMaterialQueue;
            set
            {
                if (_projectBrowserMaterialQueue == value) return;
                _projectBrowserMaterialQueue = value;
                EditorPrefs.SetBool(ProjectBrowserMaterialQueueKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool ProjectBrowserMaterialShader
        {
            get => _projectBrowserMaterialShader;
            set
            {
                if (_projectBrowserMaterialShader == value) return;
                _projectBrowserMaterialShader = value;
                EditorPrefs.SetBool(ProjectBrowserMaterialShaderKey, value);
                ProjectBrowserRewriteView.RefreshAll();
            }
        }

        internal static bool IncreaseAssetImportWorkers
        {
            get => _increaseAssetImportWorkers;
            set
            {
                if (_increaseAssetImportWorkers == value) return;
                _increaseAssetImportWorkers = value;
                EditorPrefs.SetBool(IncreaseAssetImportWorkersKey, value);
                AssetImportWorkerSettings.ApplyPreference();
            }
        }

        internal static int AssetImportWorkerCount
        {
            get => _assetImportWorkerCount;
            set
            {
                value = Mathf.Clamp(value, MinAssetImportWorkerCount, MaxAssetImportWorkerCount);
                if (_assetImportWorkerCount == value) return;
                _assetImportWorkerCount = value;
                EditorPrefs.SetInt(AssetImportWorkerCountKey, value);
                if (_increaseAssetImportWorkers) AssetImportWorkerSettings.ApplyPreference();
            }
        }

        internal static bool OptimizeLilEditorToolboxPolygonCounter
        {
            get => _optimizeLilEditorToolboxPolygonCounter;
            set
            {
                if (_optimizeLilEditorToolboxPolygonCounter == value) return;
                _optimizeLilEditorToolboxPolygonCounter = value;
                EditorPrefs.SetBool(OptimizeLilEditorToolboxPolygonCounterKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool OptimizeMochieShaderUpgrader
        {
            get => _optimizeMochieShaderUpgrader;
            set
            {
                if (_optimizeMochieShaderUpgrader == value) return;
                _optimizeMochieShaderUpgrader = value;
                EditorPrefs.SetBool(OptimizeMochieShaderUpgraderKey, value);
                Loader.SyncPatches();
            }
        }

        [SettingsProvider]
        internal static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider("Preferences/UI Toolkit Patches", SettingsScope.User)
            {
                label = "UI Toolkit Patches",
                activateHandler = (_, root) => PreferencesView.Build(root),
                keywords = new[]
                {
                    "UI Toolkit Patches", "Animator", "State Machine", "Inspector", "Behaviour", "Override",
                    "Dialog", "Popup", "Performance", "Memory", "Cleanup", "Armature Lock", "NDMF",
                    "Property Monitor", "Update Loop", "Unity Search", "Search Index", "Project Browser",
                    "Import Workers", "Asset Pipeline", "Polygon Counter", "Hierarchy",
                    "Project Browser", "Folder Overlay", "Hierarchy Lines", "Icon Overlay", "Asset Marker",
                    "Prefab Info", "Material", "Render Queue", "Shader", "Variant", "Unitypackage",
                    "Console", "Log", "Logs", "Stack Trace", "lilEditorToolbox", "Mochie", "Shader Upgrader"
                }
            };
        }
    }
}
