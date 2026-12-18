using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Implements "Save changes in PlayMode" for behaviours edited while the editor is in play or pause mode:
    ///     the serialized values are kept and written back after returning to edit mode.
    /// </summary>
    internal static class PlayModeStateSaver
    {
        private const string SessionKey = "io.github.ykysnk.ui-toolkit-patches.play-mode-saves";

        [Serializable]
        private class SavedEntry
        {
            public int instanceId;
            public string typeName = string.Empty;
            public string json = string.Empty;
        }

        [Serializable]
        private class SavedList
        {
            public List<SavedEntry> entries = new();
        }

        private static List<SavedEntry>? _entries;

        internal static bool CanSave => EditorApplication.isPlaying || EditorApplication.isPaused;

        private static List<SavedEntry> Entries
        {
            get
            {
                if (_entries != null) return _entries;

                var stored = SessionState.GetString(SessionKey, string.Empty);
                if (!string.IsNullOrEmpty(stored))
                {
                    try
                    {
                        _entries = JsonUtility.FromJson<SavedList>(stored)?.entries;
                    }
                    catch (Exception)
                    {
                        _entries = null;
                    }
                }

                return _entries ??= new List<SavedEntry>();
            }
        }

        [InitializeOnLoadMethod]
        private static void Init()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        internal static void Save(Object target)
        {
            if (target == null) return;

            var json = EditorJsonUtility.ToJson(target, true);
            if (string.IsNullOrEmpty(json)) return;

            var type = target.GetType();
            var typeName = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
            var instanceId = target.GetInstanceID();
            var entries = Entries;
            var entry = entries.Find(x => x.instanceId == instanceId && x.typeName == typeName);
            if (entry == null)
            {
                entry = new SavedEntry { instanceId = instanceId, typeName = typeName };
                entries.Add(entry);
            }

            entry.json = json;
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SavedList { entries = entries }));
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            ApplySavedChanges();
        }

        internal static void ApplySavedChanges()
        {
            var entries = Entries;
            if (entries.Count == 0) return;

            var changed = false;
            foreach (var entry in entries)
            {
                if (string.IsNullOrEmpty(entry.json)) continue;

                var target = EditorUtility.InstanceIDToObject(entry.instanceId);
                if (target == null) continue;

                Undo.RecordObject(target, "Save changes in PlayMode");
                EditorJsonUtility.FromJsonOverwrite(entry.json, target);
                EditorUtility.SetDirty(target);
                changed = true;
            }

            entries.Clear();
            SessionState.SetString(SessionKey, string.Empty);
            _entries = null;
            if (changed) AssetDatabase.SaveAssets();
        }
    }
}
