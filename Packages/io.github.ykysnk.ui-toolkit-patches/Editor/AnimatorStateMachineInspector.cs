using System;
using System.Threading;
using Cysharp.Threading.Tasks;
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
    ///     Builds the UI Toolkit view that replaces Unity's IMGUI state machine inspector. Behaviours with a UI Toolkit
    ///     inspector render it directly; other behaviours stay in their own IMGUI editors, hosted in an
    ///     <see cref="IMGUIContainer" />, so their inspectors keep working unchanged.
    /// </summary>
    internal static class AnimatorStateMachineInspector
    {
        private const string InspectorTypeName = "UnityEditor.Graphs.AnimationStateMachine.StateMachineInspector";
        private const string InternalEditorUtilityTypeName = "UnityEditorInternal.InternalEditorUtility";
        private const string UxmlGuid = "f9442918e00d4fb394294cb59334e3cb";

        internal static VisualElement? Create(InspectorEditor inspector)
        {
            var inspectorType = ReflectionUtils.FindType(InspectorTypeName);
            if (inspectorType == null || inspector.GetType() != inspectorType) return null;
            if (inspector.targets.Length != 1 || inspector.target is not AnimatorStateMachine stateMachine) return null;

            var inspectorAccess = Reflect.For(inspector);
            if (!inspectorAccess.Field("m_BehavioursEditor").TryGet<object>(out var behavioursEditor) ||
                behavioursEditor == null)
                return null;

            var behavioursAccess = Reflect.For(behavioursEditor);
            if (!behavioursAccess.Property("effectiveBehaviours").TryGet<StateMachineBehaviour[]>(out var behaviours) ||
                behaviours == null)
                return null;

            var behavioursField = behavioursAccess.Field("m_BehavioursEditor");
            if (!behavioursField.TryGet<InspectorEditor[]>(out var editors) || editors == null) return null;

            var addBehaviourButton = behavioursAccess.Method("AddBehaviourButton");
            var utilityType = ReflectionUtils.FindType(InternalEditorUtilityTypeName);

            var root = EditorUiAssets.InstantiateByGuid(UxmlGuid);
            if (root == null) return null;
            root.name = "uitk-patches-state-machine-inspector";

            if (inspectorAccess.Method("ShouldShowTransitionEditor").TryInvoke<bool>(out var showTransition) &&
                showTransition &&
                inspectorAccess.Field("m_TransitionEditor").TryGet<object>(out var transitionEditor) &&
                transitionEditor != null)
            {
                var transitionOnGUI = Reflect.For(transitionEditor).Method("OnInspectorGUI");
                if (transitionOnGUI.Exists)
                {
                    var transitionHost = new IMGUIContainer(() => transitionOnGUI.TryInvoke(out _));
                    transitionHost.AddToClassList("uitk-patches-animator-transition");
                    root.Add(transitionHost);
                }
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
            addButton.AddToClassList("uitk-patches-animator-add");
            root.Add(addButton);

            CancellationTokenSource? refreshLoopCts = null;
            Rebuild();
            StartRefreshLoop();
            root.RegisterCallback<AttachToPanelEvent>(_ => StartRefreshLoop());
            root.RegisterCallback<DetachFromPanelEvent>(_ => StopRefreshLoop());
            return root;

            void StartRefreshLoop()
            {
                if (refreshLoopCts != null) return;
                var cts = new CancellationTokenSource();
                refreshLoopCts = cts;
                RefreshLoopAsync(cts.Token).Forget();
            }

            void StopRefreshLoop()
            {
                var cts = refreshLoopCts;
                refreshLoopCts = null;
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

            async UniTaskVoid RefreshLoopAsync(CancellationToken cancellationToken)
            {
                try
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        await UniTask.Delay(50, DelayType.Realtime, cancellationToken: cancellationToken);
                        if (inspector == null) return;
                        Refresh();
                    }
                }
                catch (OperationCanceledException)
                {
                    // The inspector view was detached.
                }
            }

            void Rebuild()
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
                            image.AddToClassList("uitk-patches-animator-behaviour__icon");
                            input.Insert(1, image);
                        }

                        var headerInput = toggle?.Q<VisualElement>(className: "unity-foldout__input");
                        var headerLabel = headerInput?.Q<Label>(className: "unity-toggle__text");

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
                                    iconElement.AddToClassList("uitk-patches-animator-behaviour__preset-icon");
                                    presetButton.Add(iconElement);
                                }
                                else
                                {
                                    presetButton.text = "P";
                                }

                                headerInput.Add(presetButton);
                            }

                            var moreButton = CreateHeaderButton("\u22EE", "More", () => OpenMenu(behaviour));
                            moreButton.AddToClassList("uitk-patches-animator-behaviour__button--more");
                            if (!EditorGUIUtility.isProSkin)
                                moreButton.AddToClassList("uitk-patches-animator-behaviour__button--more-light");
                            headerInput.Add(moreButton);
                        }

                        if (behaviour != null && toggle != null)
                        {
                            var menuTarget = behaviour;
                            toggle.AddManipulator(new ContextualMenuManipulator(evt =>
                            {
                                StateMachineBehaviourContextMenu.Append(evt.menu, menuTarget, stateMachine,
                                    RefreshAfterAction);
                            }));
                        }
                    }

                    var view = CreateInspectorView(editor);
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
                    (!behavioursAccess.Method("IsEditorsValid", new object?[] { current })
                         .TryInvoke<bool>(out var valid) ||
                     valid))
                    return;

                behavioursAccess.Method("BuildEditorList", new object?[] { current }).TryInvoke(out _);
                Rebuild();
            }

            void RefreshAfterAction()
            {
                Refresh(true);
                if (inspector != null) inspector.Repaint();
            }

            void OpenMenu(StateMachineBehaviour behaviour)
            {
                var menu = new GenericMenu();
                StateMachineBehaviourContextMenu.Append(menu, behaviour, stateMachine, RefreshAfterAction);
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
                if (editor == null || editor.target == null) return;

                try
                {
                    editor.OnInspectorGUI();
                }
                catch (Exception) when (editor == null || editor.target == null)
                {
                    // The behaviour was removed while this container was still being drawn; the next refresh
                    // rebuilds the list without it.
                }
            })
            {
                name = "uitk-patches-legacy-behaviour"
            };
            host.AddToClassList("uitk-patches-animator-legacy-editor");
            parent.Add(host);
        }
    }
}
