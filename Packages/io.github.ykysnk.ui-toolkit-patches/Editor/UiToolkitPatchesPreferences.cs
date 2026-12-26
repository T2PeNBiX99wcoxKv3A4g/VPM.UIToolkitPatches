using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.UIToolkitPatches.Editor.Patches;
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

        private const string AutoCleanupUnusedAssetsKey =
            "io.github.ykysnk.ui-toolkit-patches.auto-cleanup-unused-assets";

        private const string AutoCleanupIntervalSecondsKey =
            "io.github.ykysnk.ui-toolkit-patches.auto-cleanup-interval-seconds";

        private const string AutoCleanupMemoryThresholdMBKey =
            "io.github.ykysnk.ui-toolkit-patches.auto-cleanup-memory-threshold-mb";

        private const string TrimWorkingSetAfterCleanupKey =
            "io.github.ykysnk.ui-toolkit-patches.trim-working-set-after-cleanup";

        private const string ThrottleYgdrAnimatorPollingKey =
            "io.github.ykysnk.ui-toolkit-patches.throttle-ygdr-animator-polling";

        private const string ThrottleIconGeneratorTickKey =
            "io.github.ykysnk.ui-toolkit-patches.throttle-icon-generator-tick";

        private const string LimitEditorUpdateRateKey =
            "io.github.ykysnk.ui-toolkit-patches.limit-editor-update-rate";

        private const string EditorUpdateRateLimitHzKey =
            "io.github.ykysnk.ui-toolkit-patches.editor-update-rate-limit-hz";

        private const int DefaultAutoCleanupIntervalSeconds = 120;
        private const int MinAutoCleanupIntervalSeconds = 15;
        private const int MaxAutoCleanupIntervalSeconds = 3600;
        private const int DefaultAutoCleanupMemoryThresholdMB = 2048;
        private const int MinAutoCleanupMemoryThresholdMB = 256;
        private const int MaxAutoCleanupMemoryThresholdMB = 16384;
        private const int DefaultEditorUpdateRateLimitHz = 120;
        private const int MinEditorUpdateRateLimitHz = 15;
        private const int MaxEditorUpdateRateLimitHz = 240;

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

        internal static bool AutoCleanupUnusedAssets
        {
            get => EditorPrefs.GetBool(AutoCleanupUnusedAssetsKey, true);
            set
            {
                if (EditorPrefs.GetBool(AutoCleanupUnusedAssetsKey, true) == value) return;
                EditorPrefs.SetBool(AutoCleanupUnusedAssetsKey, value);
                EditorMemoryMaintenance.ResetTimer();
            }
        }

        internal static int AutoCleanupIntervalSeconds
        {
            get => Mathf.Clamp(EditorPrefs.GetInt(AutoCleanupIntervalSecondsKey, DefaultAutoCleanupIntervalSeconds),
                MinAutoCleanupIntervalSeconds, MaxAutoCleanupIntervalSeconds);
            set
            {
                value = Mathf.Clamp(value, MinAutoCleanupIntervalSeconds, MaxAutoCleanupIntervalSeconds);
                if (EditorPrefs.GetInt(AutoCleanupIntervalSecondsKey, DefaultAutoCleanupIntervalSeconds) == value)
                    return;
                EditorPrefs.SetInt(AutoCleanupIntervalSecondsKey, value);
                EditorMemoryMaintenance.ResetTimer();
            }
        }

        internal static int AutoCleanupMemoryThresholdMB
        {
            get => Mathf.Clamp(
                EditorPrefs.GetInt(AutoCleanupMemoryThresholdMBKey, DefaultAutoCleanupMemoryThresholdMB),
                MinAutoCleanupMemoryThresholdMB, MaxAutoCleanupMemoryThresholdMB);
            set
            {
                value = Mathf.Clamp(value, MinAutoCleanupMemoryThresholdMB, MaxAutoCleanupMemoryThresholdMB);
                if (EditorPrefs.GetInt(AutoCleanupMemoryThresholdMBKey, DefaultAutoCleanupMemoryThresholdMB) == value)
                    return;
                EditorPrefs.SetInt(AutoCleanupMemoryThresholdMBKey, value);
            }
        }

        internal static bool TrimWorkingSetAfterCleanup
        {
            get => EditorPrefs.GetBool(TrimWorkingSetAfterCleanupKey, false);
            set
            {
                if (EditorPrefs.GetBool(TrimWorkingSetAfterCleanupKey, false) == value) return;
                EditorPrefs.SetBool(TrimWorkingSetAfterCleanupKey, value);
            }
        }

        internal static bool ThrottleYgdrAnimatorPolling
        {
            get => EditorPrefs.GetBool(ThrottleYgdrAnimatorPollingKey, true);
            set
            {
                if (EditorPrefs.GetBool(ThrottleYgdrAnimatorPollingKey, true) == value) return;
                EditorPrefs.SetBool(ThrottleYgdrAnimatorPollingKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool ThrottleIconGeneratorTick
        {
            get => EditorPrefs.GetBool(ThrottleIconGeneratorTickKey, true);
            set
            {
                if (EditorPrefs.GetBool(ThrottleIconGeneratorTickKey, true) == value) return;
                EditorPrefs.SetBool(ThrottleIconGeneratorTickKey, value);
                Loader.SyncPatches();
            }
        }

        internal static bool LimitEditorUpdateRate
        {
            get => EditorPrefs.GetBool(LimitEditorUpdateRateKey, true);
            set
            {
                if (EditorPrefs.GetBool(LimitEditorUpdateRateKey, true) == value) return;
                EditorPrefs.SetBool(LimitEditorUpdateRateKey, value);
                EditorUpdateRateLimiter.Reset();
            }
        }

        internal static int EditorUpdateRateLimitHz
        {
            get => Mathf.Clamp(EditorPrefs.GetInt(EditorUpdateRateLimitHzKey, DefaultEditorUpdateRateLimitHz),
                MinEditorUpdateRateLimitHz, MaxEditorUpdateRateLimitHz);
            set
            {
                value = Mathf.Clamp(value, MinEditorUpdateRateLimitHz, MaxEditorUpdateRateLimitHz);
                if (EditorPrefs.GetInt(EditorUpdateRateLimitHzKey, DefaultEditorUpdateRateLimitHz) == value)
                    return;
                EditorPrefs.SetInt(EditorUpdateRateLimitHzKey, value);
                EditorUpdateRateLimiter.Reset();
            }
        }

        [SettingsProvider]
        internal static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider("Preferences/UI Toolkit Patches", SettingsScope.User)
            {
                label = "UI Toolkit Patches",
                guiHandler = _ =>
                {
                    EditorGUILayout.Space();
                    var label = "label.preferences.override_state_machine_inspector".S();
                    var tooltip = "label.preferences.override_state_machine_inspector:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var value = EditorGUILayout.ToggleLeft(new GUIContent(label, tooltip),
                        OverrideStateMachineInspector);
                    if (EditorGUI.EndChangeCheck()) OverrideStateMachineInspector = value;

                    var overridesLabel = "label.preferences.override_prefab_overrides_window".S();
                    var overridesTooltip = "label.preferences.override_prefab_overrides_window:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var overridesValue = EditorGUILayout.ToggleLeft(new GUIContent(overridesLabel, overridesTooltip),
                        OverridePrefabOverridesWindow);
                    if (EditorGUI.EndChangeCheck()) OverridePrefabOverridesWindow = overridesValue;

                    var dialogsLabel = "label.preferences.override_native_dialogs".S();
                    var dialogsTooltip = "label.preferences.override_native_dialogs:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var dialogsValue = EditorGUILayout.ToggleLeft(new GUIContent(dialogsLabel, dialogsTooltip),
                        OverrideNativeDialogs);
                    if (EditorGUI.EndChangeCheck()) OverrideNativeDialogs = dialogsValue;

                    EditorGUILayout.Space();

                    var cleanupLabel = "label.preferences.auto_cleanup_unused_assets".S();
                    var cleanupTooltip = "label.preferences.auto_cleanup_unused_assets:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var cleanupValue = EditorGUILayout.ToggleLeft(new GUIContent(cleanupLabel, cleanupTooltip),
                        AutoCleanupUnusedAssets);
                    if (EditorGUI.EndChangeCheck()) AutoCleanupUnusedAssets = cleanupValue;

                    using (new EditorGUI.DisabledScope(!AutoCleanupUnusedAssets))
                    {
                        EditorGUI.indentLevel++;
                        EditorGUI.BeginChangeCheck();
                        var intervalLabel = "label.preferences.auto_cleanup_interval".S();
                        var intervalTooltip = "label.preferences.auto_cleanup_interval:tooltip".S();
                        var intervalValue = EditorGUILayout.IntSlider(new GUIContent(intervalLabel, intervalTooltip),
                            AutoCleanupIntervalSeconds, MinAutoCleanupIntervalSeconds, MaxAutoCleanupIntervalSeconds);
                        if (EditorGUI.EndChangeCheck()) AutoCleanupIntervalSeconds = intervalValue;

                        EditorGUI.BeginChangeCheck();
                        var thresholdLabel = "label.preferences.auto_cleanup_threshold".S();
                        var thresholdTooltip = "label.preferences.auto_cleanup_threshold:tooltip".S();
                        var thresholdValue = EditorGUILayout.IntSlider(new GUIContent(thresholdLabel, thresholdTooltip),
                            AutoCleanupMemoryThresholdMB, MinAutoCleanupMemoryThresholdMB,
                            MaxAutoCleanupMemoryThresholdMB);
                        if (EditorGUI.EndChangeCheck()) AutoCleanupMemoryThresholdMB = thresholdValue;
                        EditorGUI.indentLevel--;
                    }

                    var trimLabel = "label.preferences.trim_working_set".S();
                    var trimTooltip = "label.preferences.trim_working_set:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var trimValue = EditorGUILayout.ToggleLeft(new GUIContent(trimLabel, trimTooltip),
                        TrimWorkingSetAfterCleanup);
                    if (EditorGUI.EndChangeCheck()) TrimWorkingSetAfterCleanup = trimValue;

                    var cleanupNowLabel = "label.preferences.cleanup_unused_assets_now".S();
                    var cleanupNowTooltip = "label.preferences.cleanup_unused_assets_now:tooltip".S();
                    if (GUILayout.Button(new GUIContent(cleanupNowLabel, cleanupNowTooltip)))
                        EditorMemoryMaintenance.CleanupNow(true, true);

                    EditorGUILayout.Space();

                    var ygdrLabel = "label.preferences.throttle_ygdr_animator_polling".S();
                    var ygdrTooltip = "label.preferences.throttle_ygdr_animator_polling:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var ygdrValue = EditorGUILayout.ToggleLeft(new GUIContent(ygdrLabel, ygdrTooltip),
                        ThrottleYgdrAnimatorPolling);
                    if (EditorGUI.EndChangeCheck()) ThrottleYgdrAnimatorPolling = ygdrValue;

                    var iconTickLabel = "label.preferences.throttle_icon_generator_tick".S();
                    var iconTickTooltip = "label.preferences.throttle_icon_generator_tick:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var iconTickValue = EditorGUILayout.ToggleLeft(new GUIContent(iconTickLabel, iconTickTooltip),
                        ThrottleIconGeneratorTick);
                    if (EditorGUI.EndChangeCheck()) ThrottleIconGeneratorTick = iconTickValue;

                    var rateLimitLabel = "label.preferences.limit_editor_update_rate".S();
                    var rateLimitTooltip = "label.preferences.limit_editor_update_rate:tooltip".S();
                    EditorGUI.BeginChangeCheck();
                    var rateLimitValue = EditorGUILayout.ToggleLeft(new GUIContent(rateLimitLabel, rateLimitTooltip),
                        LimitEditorUpdateRate);
                    if (EditorGUI.EndChangeCheck()) LimitEditorUpdateRate = rateLimitValue;

                    using (new EditorGUI.DisabledScope(!LimitEditorUpdateRate))
                    {
                        EditorGUI.indentLevel++;
                        EditorGUI.BeginChangeCheck();
                        var rateHzLabel = "label.preferences.editor_update_rate_limit_hz".S();
                        var rateHzTooltip = "label.preferences.editor_update_rate_limit_hz:tooltip".S();
                        var rateHzValue = EditorGUILayout.IntSlider(new GUIContent(rateHzLabel, rateHzTooltip),
                            EditorUpdateRateLimitHz, MinEditorUpdateRateLimitHz, MaxEditorUpdateRateLimitHz);
                        if (EditorGUI.EndChangeCheck()) EditorUpdateRateLimitHz = rateHzValue;
                        EditorGUI.indentLevel--;
                    }

                    var localization = LocalizationHelper.For(typeof(UiToolkitPatchesPreferences));
                    if (localization.Languages.Count > 0) localization.SelectLanguageGUI();
                },
                keywords = new[]
                {
                    "UI Toolkit Patches", "Animator", "State Machine", "Inspector", "Behaviour", "Override",
                    "Dialog", "Popup", "Performance", "Memory", "Cleanup", "YGDR", "Icon Generator",
                    "Update Loop"
                }
            };
        }
    }
}
