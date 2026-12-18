using System;
using System.Collections.Generic;
using System.Reflection;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UIElements;
using InspectorEditor = UnityEditor.Editor;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Context menu of a state machine behaviour header: script editing, resetting, saving in play mode, ordering,
    ///     removal and copying/pasting the behaviour and its serialized values.
    /// </summary>
    internal static class StateMachineBehaviourContextMenu
    {
        private const string BehaviourEditorTypeName =
            "UnityEditor.Graphs.AnimationStateMachine.StateMachineBehaviourEditor";
        private const string ClipboardJsonKey = "io.github.ykysnk.ui-toolkit-patches.behaviour.json";
        private const string ClipboardTypeKey = "io.github.ykysnk.ui-toolkit-patches.behaviour.type";

        internal readonly struct Entry
        {
            internal readonly string? Label;
            internal readonly bool Enabled;
            internal readonly Action? Action;

            private Entry(string? label, bool enabled, Action? action)
            {
                Label = label;
                Enabled = enabled;
                Action = action;
            }

            internal static Entry Separator => new(null, false, null);

            internal static Entry Item(string label, bool enabled, Action? action) =>
                new(label, enabled, action);
        }

        internal static void Append(DropdownMenu menu, StateMachineBehaviour behaviour,
            AnimatorStateMachine stateMachine, Action changed)
        {
            foreach (var entry in Build(behaviour, stateMachine, changed))
            {
                if (entry.Label == null)
                {
                    menu.AppendSeparator();
                    continue;
                }

                menu.AppendAction(entry.Label, _ => entry.Action?.Invoke(),
                    entry.Enabled && entry.Action != null
                        ? DropdownMenuAction.Status.Normal
                        : DropdownMenuAction.Status.Disabled);
            }
        }

        internal static void Append(GenericMenu menu, StateMachineBehaviour behaviour,
            AnimatorStateMachine stateMachine, Action changed)
        {
            foreach (var entry in Build(behaviour, stateMachine, changed))
            {
                if (entry.Label == null)
                {
                    menu.AddSeparator(string.Empty);
                    continue;
                }

                if (entry.Enabled && entry.Action != null)
                {
                    var action = entry.Action;
                    menu.AddItem(new GUIContent(entry.Label), false, () => action());
                }
                else
                {
                    menu.AddDisabledItem(new GUIContent(entry.Label));
                }
            }
        }

        internal static IEnumerable<Entry> Build(StateMachineBehaviour behaviour,
            AnimatorStateMachine stateMachine, Action changed)
        {
            var script = GetScript(behaviour);
            var canModify = CanModify(behaviour);
            var copiedType = GetCopiedType();
            var hasClipboard = copiedType != null && !string.IsNullOrEmpty(GetClipboardJson());
            var canPasteAsNew = hasClipboard && stateMachine != null &&
                                !Application.isPlaying && CanAddStateMachineBehaviours();
            var canPasteValues = hasClipboard && behaviour != null && copiedType == behaviour.GetType();

            yield return Entry.Item(Label("Edit Script", "label.animator_behaviour.edit_script"), script != null,
                script != null ? () => AssetDatabase.OpenAsset(script) : null);
            yield return Entry.Item(Label("Reset", "label.animator_behaviour.reset"), behaviour != null,
                behaviour != null ? AfterChange(() => Reset(behaviour), changed) : null);
            yield return Entry.Separator;
            yield return Entry.Item(Label("Save changes in PlayMode",
                    "label.animator_behaviour.save_changes_in_play_mode"),
                behaviour != null && PlayModeStateSaver.CanSave,
                behaviour != null && PlayModeStateSaver.CanSave
                    ? () => PlayModeStateSaver.Save(behaviour)
                    : null);
            yield return Entry.Item(Label("Remove", "label.animator_behaviour.remove"), canModify,
                canModify ? AfterChange(() => RunCommand("Remove", behaviour), changed) : null);
            yield return Entry.Item(Label("Move Up", "label.animator_behaviour.move_up"), canModify,
                canModify ? AfterChange(() => RunCommand("MoveUp", behaviour), changed) : null);
            yield return Entry.Item(Label("Move Down", "label.animator_behaviour.move_down"), canModify,
                canModify ? AfterChange(() => RunCommand("MoveDown", behaviour), changed) : null);
            yield return Entry.Item(Label("Copy", "label.animator_behaviour.copy"), script != null,
                script != null ? () => Copy(behaviour) : null);
            yield return Entry.Item(Label("Paste Behaviour As New",
                    "label.animator_behaviour.paste_behaviour_as_new"),
                canPasteAsNew,
                canPasteAsNew ? AfterChange(() => PasteAsNew(stateMachine), changed) : null);
            yield return Entry.Item(Label("Paste Behaviour Values",
                    "label.animator_behaviour.paste_behaviour_values"),
                canPasteValues,
                canPasteValues ? AfterChange(() => PasteValues(behaviour), changed) : null);
        }

        private static string Label(string unityText, string localizationKey)
        {
            var unity = EditorGUIUtility.TrTextContent(unityText).text;
            return !string.IsNullOrEmpty(unity) && unity != unityText ? unity : localizationKey.S();
        }

        private static Action AfterChange(Action action, Action changed) => () =>
        {
            action();
            changed();
        };

        private static MonoScript? GetScript(StateMachineBehaviour? behaviour)
        {
            if (behaviour == null) return null;
            var script = MonoScript.FromScriptableObject(behaviour);
            return script != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(script)) ? script : null;
        }

        private static bool CanModify(StateMachineBehaviour? behaviour)
        {
            if (behaviour == null) return false;
            if (Application.isPlaying) return false;

            var editorType = ReflectionUtils.FindType(BehaviourEditorTypeName);
            if (editorType == null) return false;
            return Reflect.For(editorType)
                       .Method("ValidateMenucommand", new MenuCommand(behaviour))
                       .TryInvoke<bool>(out var valid) && valid;
        }

        private static bool CanAddStateMachineBehaviours()
        {
            return Reflect.For(typeof(AnimatorController))
                       .Method("CanAddStateMachineBehaviours")
                       .TryInvoke<bool>(out var canAdd) && canAdd;
        }

        private static void Reset(StateMachineBehaviour behaviour)
        {
            Unsupported.SmartReset(behaviour);
        }

        private static void RunCommand(string method, StateMachineBehaviour behaviour)
        {
            var editorType = ReflectionUtils.FindType(BehaviourEditorTypeName);
            if (editorType == null) return;

            Reflect.For(editorType).Method(method, new MenuCommand(behaviour)).TryInvoke(out _);
        }

        private static void Copy(StateMachineBehaviour behaviour)
        {
            var type = behaviour.GetType();
            SessionState.SetString(ClipboardTypeKey, type.AssemblyQualifiedName ?? type.FullName ?? type.Name);
            SessionState.SetString(ClipboardJsonKey, EditorJsonUtility.ToJson(behaviour, true));
        }

        private static string GetClipboardJson() => SessionState.GetString(ClipboardJsonKey, string.Empty);

        private static Type? GetCopiedType()
        {
            var typeName = SessionState.GetString(ClipboardTypeKey, string.Empty);
            if (string.IsNullOrEmpty(typeName)) return null;

            var type = Type.GetType(typeName, false);
            return type != null && typeof(StateMachineBehaviour).IsAssignableFrom(type) && !type.IsAbstract
                ? type
                : null;
        }

        private static void PasteAsNew(AnimatorStateMachine? stateMachine)
        {
            if (stateMachine == null) return;

            var type = GetCopiedType();
            var json = GetClipboardJson();
            if (type == null || string.IsNullOrEmpty(json)) return;

            var controller = GetController(stateMachine);
            if (controller != null)
                Undo.RegisterCompleteObjectUndo(controller, "Paste Behaviour As New");

            var created = stateMachine.AddStateMachineBehaviour(type);
            if (created == null) return;

            EditorJsonUtility.FromJsonOverwrite(json, created);
            EditorUtility.SetDirty(created);
            if (controller != null) EditorUtility.SetDirty(controller);
        }

        private static void PasteValues(StateMachineBehaviour? target)
        {
            if (target == null) return;

            var type = GetCopiedType();
            var json = GetClipboardJson();
            if (type == null || type != target.GetType() || string.IsNullOrEmpty(json)) return;

            var controller = GetController(target);
            Undo.RecordObject(target, "Paste Behaviour Values");
            if (controller != null) Undo.RecordObject(controller, "Paste Behaviour Values");

            EditorJsonUtility.FromJsonOverwrite(json, target);
            EditorUtility.SetDirty(target);
            if (controller != null) EditorUtility.SetDirty(controller);
        }

        private static AnimatorController? GetController(Object target)
        {
            var path = AssetDatabase.GetAssetPath(target);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }
    }
}
