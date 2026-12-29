using System;
using System.Collections.Generic;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     UI Toolkit Preferences page for UI Toolkit Patches. The tree lives in Preferences.uxml, labels and tooltips
    ///     are localized through LocalizationHelper, and controls write straight to the cached preferences.
    /// </summary>
    internal static class PreferencesView
    {
        private const string UxmlGuid = "126d0a732c584f608ed5c96d32e87868";

        internal static void Build(VisualElement root)
        {
            var uxmlPath = AssetDatabase.GUIDToAssetPath(UxmlGuid);
            var uxml = string.IsNullOrEmpty(uxmlPath)
                ? null
                : AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(uxmlPath);
            if (uxml == null)
            {
                root.Add(BasicEditor.CreateUxmlImportErrorUI());
                return;
            }

            var tree = uxml.CloneTree();
            tree.AddToClassList("utkp-prefs__root");
            root.Add(tree);

            tree.UILocalize(false);

            var languageSlot = tree.Q<VisualElement>("languageSlot");
            if (languageSlot != null)
            {
                var helper = LocalizationHelper.For(typeof(PreferencesView));
                languageSlot.Add(helper.CreateLanguagePicker());
            }

            BindControls(tree);
        }

        private static void BindControls(VisualElement tree)
        {
            BindToggle(tree, "overrideStateMachineInspector",
                UiToolkitPatchesPreferences.OverrideStateMachineInspector,
                value => UiToolkitPatchesPreferences.OverrideStateMachineInspector = value);
            BindToggle(tree, "overridePrefabOverridesWindow",
                UiToolkitPatchesPreferences.OverridePrefabOverridesWindow,
                value => UiToolkitPatchesPreferences.OverridePrefabOverridesWindow = value);
            BindToggle(tree, "overrideNativeDialogs",
                UiToolkitPatchesPreferences.OverrideNativeDialogs,
                value => UiToolkitPatchesPreferences.OverrideNativeDialogs = value);
            BindToggle(tree, "useUIToolkitContextMenus",
                UiToolkitPatchesPreferences.UseUIToolkitContextMenus,
                value => UiToolkitPatchesPreferences.UseUIToolkitContextMenus = value);

            var cleanupToggle = tree.Q<Toggle>("autoCleanupUnusedAssets")!;
            var cleanupOptions = tree.Q<VisualElement>("cleanupOptions")!;
            void SyncCleanupOptions()
            {
                var enabled = cleanupToggle.value;
                cleanupOptions.SetEnabled(enabled);
                cleanupOptions.EnableInClassList("utkp-subcard--disabled", !enabled);
            }

            cleanupToggle.SetValueWithoutNotify(UiToolkitPatchesPreferences.AutoCleanupUnusedAssets);
            SyncCleanupOptions();
            cleanupToggle.RegisterValueChangedCallback(evt =>
            {
                UiToolkitPatchesPreferences.AutoCleanupUnusedAssets = evt.newValue;
                SyncCleanupOptions();
            });

            BindIntSlider(tree, "autoCleanupInterval",
                UiToolkitPatchesPreferences.MinAutoCleanupIntervalSeconds,
                UiToolkitPatchesPreferences.MaxAutoCleanupIntervalSeconds,
                UiToolkitPatchesPreferences.AutoCleanupIntervalSeconds,
                value => UiToolkitPatchesPreferences.AutoCleanupIntervalSeconds = value);
            BindIntSlider(tree, "autoCleanupThreshold",
                UiToolkitPatchesPreferences.MinAutoCleanupMemoryThresholdMB,
                UiToolkitPatchesPreferences.MaxAutoCleanupMemoryThresholdMB,
                UiToolkitPatchesPreferences.AutoCleanupMemoryThresholdMB,
                value => UiToolkitPatchesPreferences.AutoCleanupMemoryThresholdMB = value);

            BindToggle(tree, "trimWorkingSetAfterCleanup",
                UiToolkitPatchesPreferences.TrimWorkingSetAfterCleanup,
                value => UiToolkitPatchesPreferences.TrimWorkingSetAfterCleanup = value);

            var cleanupNowButton = tree.Q<Button>("cleanupNowButton");
            if (cleanupNowButton != null)
                cleanupNowButton.clicked += () => EditorMemoryMaintenance.CleanupNow(true, true);

            BindToggle(tree, "throttleModularAvatarArmatureLock",
                UiToolkitPatchesPreferences.ThrottleModularAvatarArmatureLock,
                value => UiToolkitPatchesPreferences.ThrottleModularAvatarArmatureLock = value);
            BindToggle(tree, "throttleNdmfPropertyMonitor",
                UiToolkitPatchesPreferences.ThrottleNdmfPropertyMonitor,
                value => UiToolkitPatchesPreferences.ThrottleNdmfPropertyMonitor = value);
            BindToggle(tree, "speedUpAdvancedObjectPicker",
                UiToolkitPatchesPreferences.SpeedUpAdvancedObjectPicker,
                value => UiToolkitPatchesPreferences.SpeedUpAdvancedObjectPicker = value);
            BindToggle(tree, "fixAssetPreviewerRepaintLoop",
                UiToolkitPatchesPreferences.FixAssetPreviewerRepaintLoop,
                value => UiToolkitPatchesPreferences.FixAssetPreviewerRepaintLoop = value);
            BindToggle(tree, "speedUpUnitySearch",
                UiToolkitPatchesPreferences.SpeedUpUnitySearch,
                value => UiToolkitPatchesPreferences.SpeedUpUnitySearch = value);
            BindToggle(tree, "fixUnitySearchFolderScore",
                UiToolkitPatchesPreferences.FixUnitySearchFolderScore,
                value => UiToolkitPatchesPreferences.FixUnitySearchFolderScore = value);
            BindToggle(tree, "rewriteProjectBrowser",
                UiToolkitPatchesPreferences.RewriteProjectBrowser,
                value => UiToolkitPatchesPreferences.RewriteProjectBrowser = value);
            BindToggle(tree, "projectBrowserShowSuffix",
                UiToolkitPatchesPreferences.ProjectBrowserShowSuffix,
                value => UiToolkitPatchesPreferences.ProjectBrowserShowSuffix = value);
            BindToggle(tree, "projectBrowserAlternatingBackground",
                UiToolkitPatchesPreferences.ProjectBrowserAlternatingBackground,
                value => UiToolkitPatchesPreferences.ProjectBrowserAlternatingBackground = value);
            BindToggle(tree, "projectBrowserHierarchyLines",
                UiToolkitPatchesPreferences.ProjectBrowserHierarchyLines,
                value => UiToolkitPatchesPreferences.ProjectBrowserHierarchyLines = value);
            BindToggle(tree, "projectBrowserFolderContentOverlay",
                UiToolkitPatchesPreferences.ProjectBrowserFolderContentOverlay,
                value => UiToolkitPatchesPreferences.ProjectBrowserFolderContentOverlay = value);
            BindToggle(tree, "projectBrowserIconOverlay",
                UiToolkitPatchesPreferences.ProjectBrowserIconOverlay,
                value => UiToolkitPatchesPreferences.ProjectBrowserIconOverlay = value);
            BindToggle(tree, "projectBrowserAssetMarker",
                UiToolkitPatchesPreferences.ProjectBrowserAssetMarker,
                value => UiToolkitPatchesPreferences.ProjectBrowserAssetMarker = value);
            BindToggle(tree, "projectBrowserUnitypackageHighlight",
                UiToolkitPatchesPreferences.ProjectBrowserUnitypackageHighlight,
                value => UiToolkitPatchesPreferences.ProjectBrowserUnitypackageHighlight = value);
            BindToggle(tree, "projectBrowserPrefabInfo",
                UiToolkitPatchesPreferences.ProjectBrowserPrefabInfo,
                value => UiToolkitPatchesPreferences.ProjectBrowserPrefabInfo = value);
            BindToggle(tree, "projectBrowserMaterialVariant",
                UiToolkitPatchesPreferences.ProjectBrowserMaterialVariant,
                value => UiToolkitPatchesPreferences.ProjectBrowserMaterialVariant = value);
            BindToggle(tree, "projectBrowserMaterialQueue",
                UiToolkitPatchesPreferences.ProjectBrowserMaterialQueue,
                value => UiToolkitPatchesPreferences.ProjectBrowserMaterialQueue = value);
            BindToggle(tree, "projectBrowserMaterialShader",
                UiToolkitPatchesPreferences.ProjectBrowserMaterialShader,
                value => UiToolkitPatchesPreferences.ProjectBrowserMaterialShader = value);
            BindToggle(tree, "rewriteConsole",
                UiToolkitPatchesPreferences.RewriteConsole,
                value => UiToolkitPatchesPreferences.RewriteConsole = value);
            BindConsoleOptions(tree);

            var rateLimitToggle = tree.Q<Toggle>("limitEditorUpdateRate")!;
            var rateLimitOptions = tree.Q<VisualElement>("rateLimitOptions")!;
            void SyncRateLimitOptions()
            {
                var enabled = rateLimitToggle.value;
                rateLimitOptions.SetEnabled(enabled);
                rateLimitOptions.EnableInClassList("utkp-subcard--disabled", !enabled);
            }

            rateLimitToggle.SetValueWithoutNotify(UiToolkitPatchesPreferences.LimitEditorUpdateRate);
            SyncRateLimitOptions();
            rateLimitToggle.RegisterValueChangedCallback(evt =>
            {
                UiToolkitPatchesPreferences.LimitEditorUpdateRate = evt.newValue;
                SyncRateLimitOptions();
            });

            BindIntSlider(tree, "editorUpdateRateLimitHz",
                UiToolkitPatchesPreferences.MinEditorUpdateRateLimitHz,
                UiToolkitPatchesPreferences.MaxEditorUpdateRateLimitHz,
                UiToolkitPatchesPreferences.EditorUpdateRateLimitHz,
                value => UiToolkitPatchesPreferences.EditorUpdateRateLimitHz = value);

            var importWorkerToggle = tree.Q<Toggle>("increaseAssetImportWorkers")!;
            var importWorkerOptions = tree.Q<VisualElement>("importWorkerOptions")!;
            void SyncImportWorkerOptions()
            {
                var enabled = importWorkerToggle.value;
                importWorkerOptions.SetEnabled(enabled);
                importWorkerOptions.EnableInClassList("utkp-subcard--disabled", !enabled);
            }

            importWorkerToggle.SetValueWithoutNotify(UiToolkitPatchesPreferences.IncreaseAssetImportWorkers);
            SyncImportWorkerOptions();
            importWorkerToggle.RegisterValueChangedCallback(evt =>
            {
                UiToolkitPatchesPreferences.IncreaseAssetImportWorkers = evt.newValue;
                SyncImportWorkerOptions();
            });

            BindIntSlider(tree, "assetImportWorkerCount",
                UiToolkitPatchesPreferences.MinAssetImportWorkerCount,
                UiToolkitPatchesPreferences.MaxAssetImportWorkerCount,
                UiToolkitPatchesPreferences.AssetImportWorkerCount,
                value => UiToolkitPatchesPreferences.AssetImportWorkerCount = value);

            BindToggle(tree, "optimizeLilEditorToolboxPolygonCounter",
                UiToolkitPatchesPreferences.OptimizeLilEditorToolboxPolygonCounter,
                value => UiToolkitPatchesPreferences.OptimizeLilEditorToolboxPolygonCounter = value);
            BindToggle(tree, "optimizeMochieShaderUpgrader",
                UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader,
                value => UiToolkitPatchesPreferences.OptimizeMochieShaderUpgrader = value);
        }

        private static void BindConsoleOptions(VisualElement tree)
        {
            var syncToggle = tree.Q<Toggle>("consoleSyncWithUnity");
            var collapseToggle = tree.Q<Toggle>("consoleCollapse");
            var timestampToggle = tree.Q<Toggle>("consoleShowTimestamp");
            var callstackModeField = tree.Q<DropdownField>("consoleCallstackMode");
            var monoToggle = tree.Q<Toggle>("consoleMonospace");
            var maxLinesSlider = tree.Q<SliderInt>("consoleMaxLines");
            var fontSizeSlider = tree.Q<SliderInt>("consoleLogFontSize");
            var clearPlayToggle = tree.Q<Toggle>("consoleClearOnPlay");
            var clearBuildToggle = tree.Q<Toggle>("consoleClearOnBuild");
            var clearRecompileToggle = tree.Q<Toggle>("consoleClearOnRecompile");
            var errorPauseToggle = tree.Q<Toggle>("consoleErrorPause");

            var callstackChoices = new List<string>
            {
                L10n.Tr("None"),
                L10n.Tr("Strip logging callstack"),
                "label.preferences.console_callstack_mode_move_to_end".S()
            };
            if (callstackModeField != null)
            {
                callstackModeField.choices = callstackChoices;
                callstackModeField.SetValueWithoutNotify(callstackChoices[(int)ConsoleRewriteView.ConsoleOptions.CallstackMode]);
            }

            void Refresh()
            {
                syncToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.SyncWithUnity);
                collapseToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.Collapse);
                timestampToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.ShowTimestamp);
                callstackModeField?.SetValueWithoutNotify(
                    callstackChoices[(int)ConsoleRewriteView.ConsoleOptions.CallstackMode]);
                monoToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.Monospace);
                maxLinesSlider?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.MaxLines);
                fontSizeSlider?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.LogFontSize);
                clearPlayToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.ClearOnPlay);
                clearBuildToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.ClearOnBuild);
                clearRecompileToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.ClearOnRecompile);
                errorPauseToggle?.SetValueWithoutNotify(ConsoleRewriteView.ConsoleOptions.ErrorPause);
            }

            Refresh();
            if (syncToggle != null)
            {
                syncToggle.RegisterValueChangedCallback(evt =>
                {
                    ConsoleRewriteView.ConsoleOptions.SyncWithUnity = evt.newValue;
                    Refresh();
                });
            }

            if (collapseToggle != null)
                collapseToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.Collapse = evt.newValue);
            if (timestampToggle != null)
                timestampToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.ShowTimestamp = evt.newValue);
            if (callstackModeField != null)
            {
                callstackModeField.RegisterValueChangedCallback(evt =>
                {
                    var index = callstackChoices.IndexOf(evt.newValue);
                    if (index < 0) return;
                    ConsoleRewriteView.ConsoleOptions.CallstackMode =
                        (ConsoleRewriteView.ConsoleCallstackMode)index;
                });
            }
            if (monoToggle != null)
                monoToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.Monospace = evt.newValue);
            if (maxLinesSlider != null)
                maxLinesSlider.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.MaxLines = Mathf.RoundToInt(evt.newValue));
            if (fontSizeSlider != null)
                fontSizeSlider.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.LogFontSize = Mathf.RoundToInt(evt.newValue));
            if (clearPlayToggle != null)
                clearPlayToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.ClearOnPlay = evt.newValue);
            if (clearBuildToggle != null)
                clearBuildToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.ClearOnBuild = evt.newValue);
            if (clearRecompileToggle != null)
                clearRecompileToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.ClearOnRecompile = evt.newValue);
            if (errorPauseToggle != null)
                errorPauseToggle.RegisterValueChangedCallback(evt =>
                    ConsoleRewriteView.ConsoleOptions.ErrorPause = evt.newValue);
        }

        private static void BindToggle(VisualElement tree, string name, bool initialValue, Action<bool> setter)
        {
            var toggle = tree.Q<Toggle>(name);
            if (toggle == null) return;

            toggle.SetValueWithoutNotify(initialValue);
            toggle.RegisterValueChangedCallback(evt => setter(evt.newValue));
        }

        private static void BindIntSlider(VisualElement tree, string name, int lowValue, int highValue,
            int initialValue, Action<int> setter)
        {
            var slider = tree.Q<SliderInt>(name);
            if (slider == null) return;

            slider.lowValue = lowValue;
            slider.highValue = highValue;
            slider.SetValueWithoutNotify(initialValue);
            slider.RegisterValueChangedCallback(evt => setter(evt.newValue));
        }
    }
}
