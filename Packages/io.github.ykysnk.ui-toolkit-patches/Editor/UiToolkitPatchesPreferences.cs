using io.github.ykysnk.Localization.Editor;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal static class UiToolkitPatchesPreferences
    {
        private const string OverrideStateMachineInspectorKey =
            "io.github.ykysnk.ui-toolkit-patches.override-state-machine-inspector";

        internal static bool OverrideStateMachineInspector
        {
            get => EditorPrefs.GetBool(OverrideStateMachineInspectorKey, true);
            set => EditorPrefs.SetBool(OverrideStateMachineInspectorKey, value);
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

                    var localization = LocalizationHelper.For(typeof(UiToolkitPatchesPreferences));
                    if (localization.Languages.Count > 0) localization.SelectLanguageGUI();
                },
                keywords = new[]
                {
                    "UI Toolkit Patches", "Animator", "State Machine", "Inspector", "Behaviour", "Override"
                }
            };
        }
    }
}
