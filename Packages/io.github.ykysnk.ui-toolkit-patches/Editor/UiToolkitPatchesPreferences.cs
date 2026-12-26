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

        private const int DefaultAutoCleanupIntervalSeconds = 120;
        private const int MinAutoCleanupIntervalSeconds = 15;
        private const int MaxAutoCleanupIntervalSeconds = 3600;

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
                        EditorGUI.indentLevel--;
                    }

                    var cleanupNowLabel = "label.preferences.cleanup_unused_assets_now".S();
                    var cleanupNowTooltip = "label.preferences.cleanup_unused_assets_now:tooltip".S();
                    if (GUILayout.Button(new GUIContent(cleanupNowLabel, cleanupNowTooltip)))
                        EditorMemoryMaintenance.CleanupNow(true, true);

                    var localization = LocalizationHelper.For(typeof(UiToolkitPatchesPreferences));
                    if (localization.Languages.Count > 0) localization.SelectLanguageGUI();
                },
                keywords = new[]
                {
                    "UI Toolkit Patches", "Animator", "State Machine", "Inspector", "Behaviour", "Override",
                    "Dialog", "Popup", "Performance", "Memory", "Cleanup"
                }
            };
        }
    }
}
