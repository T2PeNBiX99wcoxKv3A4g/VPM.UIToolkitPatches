using System;
using System.Collections.Generic;
using System.Linq;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Presets;
using UnityEngine;
using UnityEngine.UIElements;
using InspectorEditor = UnityEditor.Editor;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Builds the UI Toolkit view that replaces Unity's IMGUI state machine inspector when at least one of its
    ///     behaviours has a UI Toolkit inspector. Other behaviours stay in their own editors, hosted in an
    ///     <see cref="IMGUIContainer" />, so their inspectors keep working unchanged.
    /// </summary>
    internal static class AnimatorStateMachineInspector
    {
        private const string InspectorTypeName = "UnityEditor.Graphs.AnimationStateMachine.StateMachineInspector";
        private const string BehaviourEditorTypeName =
            "UnityEditor.Graphs.AnimationStateMachine.StateMachineBehaviourEditor";
        private const string InternalEditorUtilityTypeName = "UnityEditorInternal.InternalEditorUtility";
        private const string StyleSheetPath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/Styles/AnimatorStateMachineInspector.uss";

        private static StyleSheet? _styleSheet;
        private static bool _styleWarningLogged;

        internal static VisualElement? Create(InspectorEditor inspector)
        {
            var inspectorType = ReflectionUtils.FindType(InspectorTypeName);
            if (inspectorType == null || inspector.GetType() != inspectorType) return null;
            if (inspector.targets.Length != 1 || inspector.target is not AnimatorStateMachine) return null;

            var inspectorAccess = Reflect.For(inspector);
            if (!inspectorAccess.Field("m_BehavioursEditor").TryGet<object>(out var behavioursEditor) ||
                behavioursEditor == null)
                return null;

            var behavioursAccess = Reflect.For(behavioursEditor);
            if (!behavioursAccess.Property("effectiveBehaviours").TryGet<StateMachineBehaviour[]>(out var behaviours) ||
                behaviours == null || behaviours.Length == 0)
                return null;

            var behavioursField = behavioursAccess.Field("m_BehavioursEditor");
            if (!behavioursField.TryGet<InspectorEditor[]>(out var editors) || editors == null) return null;

            var initialViews = new Dictionary<int, VisualElement?>();
            var hasUiToolkitBehaviour = false;
            foreach (var editor in editors)
            {
                if (editor == null) continue;

                var view = CreateInspectorView(editor);
                initialViews[editor.GetInstanceID()] = view;
                if (view != null) hasUiToolkitBehaviour = true;
            }

            if (!hasUiToolkitBehaviour) return null;

            var addBehaviourButton = behavioursAccess.Method("AddBehaviourButton");
            var utilityType = ReflectionUtils.FindType(InternalEditorUtilityTypeName);

            var root = new VisualElement
            {
                name = "uitk-patches-state-machine-inspector"
            };
            root.AddToClassList("uitk-patches-animator-inspector");
            ApplyStyles(root);

            if (inspectorAccess.Method("ShouldShowTransitionEditor").TryInvoke<bool>(out var showTransition) &&
                showTransition &&
                inspectorAccess.Field("m_TransitionEditor").TryGet<object>(out var transitionEditor) &&
                transitionEditor != null)
            {
                var transitionOnGUI = Reflect.For(transitionEditor).Method("OnInspectorGUI");
                if (transitionOnGUI.Exists)
                    root.Add(new IMGUIContainer(() => transitionOnGUI.TryInvoke(out _)));
            }

            var behaviourList = new VisualElement
            {
                name = "uitk-patches-behaviours"
            };
            root.Add(behaviourList);

            var addButton = new IMGUIContainer(() =>
            {
                if (addBehaviourButton.Exists) addBehaviourButton.TryInvoke(out _);
            })
            {
                name = "uitk-patches-add-behaviour"
            };
            root.Add(addButton);

            Rebuild(true);
            root.schedule.Execute(() => Refresh()).Every(50);
            return root;

            void Rebuild(bool useCachedViews = false)
            {
                behaviourList.Clear();
                if (!behavioursField.TryGet<InspectorEditor[]>(out var currentEditors) || currentEditors == null)
                    return;

                foreach (var editor in currentEditors)
                {
                    if (editor == null) continue;

                    var target = editor.target;
                    var foldout = new Foldout
                    {
                        text = target != null ? ObjectNames.GetInspectorTitle(target) : "(Missing)",
                        value = target == null || IsExpanded(target)
                    };
                    foldout.AddToClassList("uitk-patches-animator-behaviour");
                    foldout.contentContainer.AddToClassList("uitk-patches-animator-behaviour__content");
                    // The Foldout constructor creates its toggle before the first layout, so the header exists here.
                    foldout.Q<UnityEngine.UIElements.Toggle>()
                        ?.AddToClassList("uitk-patches-animator-behaviour__header");

                    if (target != null)
                    {
                        var icon = EditorGUIUtility.ObjectContent(target, target.GetType()).image as Texture2D;
                        var toggle = foldout.Q<Toggle>();
                        var input = icon != null
                            ? foldout.Q<VisualElement>(className: "unity-foldout__input")
                            : null;
                        if (icon != null && input != null)
                        {
                            var image = new Image
                            {
                                image = icon,
                                scaleMode = ScaleMode.ScaleToFit
                            };
                            image.style.width = 14f;
                            image.style.height = 14f;
                            image.style.marginLeft = 2f;
                            image.style.marginRight = 5f;
                            image.style.alignSelf = Align.Center;
                            input.Insert(1, image);
                        }

                        var headerInput = toggle?.Q<VisualElement>(className: "unity-foldout__input");
                        var headerLabel = headerInput?.Q<Label>(className: "unity-toggle__text");
                        if (headerLabel != null) headerLabel.style.flexGrow = 1f;

                        var expandedTarget = target;
                        var behaviour = target as StateMachineBehaviour;
                        foldout.RegisterValueChangedCallback(evt => SetExpanded(expandedTarget, evt.newValue));

                        if (behaviour != null && headerInput != null)
                        {
                            if (HasHelp(behaviour))
                            {
                                headerInput.Add(CreateHeaderButton("?", "Help", () => ShowHelp(behaviour)));
                            }

                            if (CanSelectPreset(target))
                            {
                                var presetButton = CreateHeaderButton(string.Empty, "Preset",
                                    () => ShowPresetSelector(target));
                                var presetIcon = EditorGUIUtility.IconContent("Preset.Context").image as Texture2D;
                                if (presetIcon != null)
                                {
                                    var iconElement = new Image
                                    {
                                        image = presetIcon,
                                        scaleMode = ScaleMode.ScaleToFit,
                                        pickingMode = PickingMode.Ignore
                                    };
                                    iconElement.style.width = 14f;
                                    iconElement.style.height = 14f;
                                    iconElement.style.flexShrink = 0f;
                                    presetButton.Add(iconElement);
                                }
                                else
                                {
                                    presetButton.text = "P";
                                }

                                headerInput.Add(presetButton);
                            }

                            headerInput.Add(CreateHeaderButton("\u22EE", "More", () => OpenMenu(behaviour)));
                        }

                        if (behaviour != null && toggle != null)
                        {
                            var menuTarget = behaviour;
                            toggle.AddManipulator(new ContextualMenuManipulator(evt =>
                            {
                                AddMenuItems(evt.menu, menuTarget);
                            }));
                        }
                    }

                    VisualElement? view;
                    if (useCachedViews && initialViews.TryGetValue(editor.GetInstanceID(), out var cachedView))
                        view = cachedView;
                    else
                        view = CreateInspectorView(editor);

                    if (view != null)
                        foldout.Add(view);
                    else
                        AddLegacyEditor(foldout, editor);

                    behaviourList.Add(foldout);
                }
            }

            void Refresh(bool force = false)
            {
                if (inspector == null) return;
                if (!behavioursAccess.Property("effectiveBehaviours")
                        .TryGet<StateMachineBehaviour[]>(out var current) ||
                    current == null)
                    return;
                if (!force &&
                    (!behavioursAccess.Method("IsEditorsValid", current).TryInvoke<bool>(out var valid) || valid))
                    return;

                behavioursAccess.Method("BuildEditorList", current).TryInvoke(out _);
                Rebuild();
            }

            void RunBehaviourCommand(string method, StateMachineBehaviour behaviour)
            {
                var editorType = ReflectionUtils.FindType(BehaviourEditorTypeName);
                if (editorType == null) return;

                Reflect.For(editorType).Method(method, new MenuCommand(behaviour)).TryInvoke(out _);
                Refresh(true);
            }

            void AddMenuItems(DropdownMenu menu, StateMachineBehaviour behaviour)
            {
                menu.AppendAction("Remove", _ => RunBehaviourCommand("Remove", behaviour));
                menu.AppendAction("Move Up", _ => RunBehaviourCommand("MoveUp", behaviour));
                menu.AppendAction("Move Down", _ => RunBehaviourCommand("MoveDown", behaviour));
            }

            void OpenMenu(StateMachineBehaviour behaviour)
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("Remove"), false, () => RunBehaviourCommand("Remove", behaviour));
                menu.AddItem(new GUIContent("Move Up"), false, () => RunBehaviourCommand("MoveUp", behaviour));
                menu.AddItem(new GUIContent("Move Down"), false, () => RunBehaviourCommand("MoveDown", behaviour));
                menu.ShowAsContext();
            }

            bool IsExpanded(Object target)
            {
                if (utilityType == null) return true;
                return Reflect.For(utilityType).Method("GetIsInspectorExpanded", target)
                    .TryInvoke<bool>(out var expanded) && expanded;
            }

            void SetExpanded(Object target, bool expanded)
            {
                if (utilityType == null) return;
                Reflect.For(utilityType).Method("SetIsInspectorExpanded", target, expanded).TryInvoke(out _);
            }
        }

        private static VisualElement? CreateInspectorView(InspectorEditor editor)
        {
            if (editor is IEmbeddedInspector embedded) return embedded.CreateEmbeddedInspectorGUI();
            return editor.CreateInspectorGUI();
        }

        private static void ApplyStyles(VisualElement root)
        {
            if (_styleSheet == null && !_styleWarningLogged)
            {
                _styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (_styleSheet == null)
                {
                    _styleWarningLogged = true;
                    Debug.LogWarning($"{nameof(AnimatorStateMachineInspector)}: stylesheet not found at {StyleSheetPath}");
                }
            }

            if (_styleSheet != null) root.styleSheets.Add(_styleSheet);
        }

        private static Button CreateHeaderButton(string text, string tooltip, Action click)
        {
            var button = new Button(click)
            {
                text = text,
                tooltip = tooltip,
                focusable = false
            };
            button.AddToClassList("uitk-patches-animator-behaviour__button");
            button.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            button.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            return button;
        }

        private static bool HasHelp(StateMachineBehaviour behaviour)
        {
            return Help.HasHelpForObject(behaviour) &&
                   !string.IsNullOrEmpty(Help.GetHelpURLForObject(behaviour));
        }

        private static bool CanSelectPreset(Object target)
        {
            return target != null &&
                   (target.hideFlags & HideFlags.NotEditable) == 0 &&
                   new PresetType(target).IsValid();
        }

        private static void ShowPresetSelector(Object target)
        {
            if (!CanSelectPreset(target)) return;
            PresetSelector.ShowSelector(new[] { target }, null, true);
        }

        private static void ShowHelp(StateMachineBehaviour behaviour)
        {
            Help.ShowHelpForObject(behaviour);
        }

        private static void AddLegacyEditor(VisualElement parent, InspectorEditor editor)
        {
            var host = new IMGUIContainer(() =>
            {
                if (editor == null) return;
                editor.OnInspectorGUI();
            })
            {
                name = "uitk-patches-legacy-behaviour"
            };
            host.style.marginLeft = 0f;
            parent.Add(host);
        }
    }
}
