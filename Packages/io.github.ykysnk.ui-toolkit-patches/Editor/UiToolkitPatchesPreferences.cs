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

                    var localization = LocalizationHelper.For(typeof(UiToolkitPatchesPreferences));
                    if (localization.Languages.Count > 0) localization.SelectLanguageGUI();
                },
                keywords = new[]
                {
                    "UI Toolkit Patches", "Animator", "State Machine", "Inspector", "Behaviour", "Override",
                    "Dialog", "Popup"
                }
            };
        }
    }
}
