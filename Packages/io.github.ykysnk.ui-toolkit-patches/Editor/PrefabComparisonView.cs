using System;
using System.Collections.Generic;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using InspectorEditor = UnityEditor.Editor;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal sealed class PrefabComparisonViewRegistry
    {
        private static readonly Dictionary<PopupWindowContent, PrefabComparisonView> Views = new();

        internal static bool TryGet(PopupWindowContent content, out PrefabComparisonView view) =>
            Views.TryGetValue(content, out view!);

        internal static void Add(PopupWindowContent content, PrefabComparisonView view) => Views[content] = view;

        internal static PrefabComparisonView? Remove(PopupWindowContent content)
        {
            if (!Views.TryGetValue(content, out var view)) return null;
            Views.Remove(content);
            return view;
        }
    }

    /// <summary>
    ///     UI Toolkit view of Unity's Prefab Override comparison popup. Component editors that provide a UI Toolkit
    ///     inspector are rendered with UI Toolkit; IMGUI-only editors are hosted in an
    ///     <see cref="IMGUIContainer" /> with Unity's comparison view state set.
    /// </summary>
    internal sealed class PrefabComparisonView : IDisposable
    {
        private const string StyleSheetPath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/Styles/PrefabOverrides.uss";
        private const string PreviewWidthPrefsKey =
            "io.github.ykysnk.ui-toolkit-patches.prefab-comparison-width";
        private const string PreviewSingleWidthRatioPrefsKey =
            "io.github.ykysnk.ui-toolkit-patches.prefab-comparison-single-width-ratio";
        // Small enough that the unmeasured IMGUI container never flashes as a tall panel; DrawEditor replaces
        // this with the measured height on its first pass.
        private const float InitialPreviewHeight = 1f;
        private const float MaxVisiblePreviewHeight = 760f;
        // The native popup content adds 25px (header) + 1px (border) to m_PreviewSize.y in GetWindowSize().
        // Our header is taller, so compensate the preview height to keep the body viewport exact.
        private const float HeaderHeight = 36f;
        private const float NativeWindowChromeHeight = 26f;
        private const float PreviewHeightOffset = HeaderHeight - NativeWindowChromeHeight;
        private const float DefaultPreviewWidth = 960f;
        private const float MinPreviewWidth = 520f;
        private const float MinSinglePreviewWidth = 320f;
        private const float MaxPreviewWidth = 1600f;
        private const float DefaultSingleWidthRatio = 0.5f;
        private const float ResizeHandleWidth = 6f;

        private static StyleSheet? _styleSheet;
        private static bool _styleWarningLogged;

        private readonly PopupWindowContent _content;
        private readonly List<EditorState> _editorStates = new();

        private VisualElement? _root;
        private VisualElement? _contentRow;
        private VisualElement? _activeResizeHandle;
        private float _savedPreviewWidth = DefaultPreviewWidth;
        private float _singleWidthRatio = DefaultSingleWidthRatio;
        private float _previewWidth = DefaultPreviewWidth;
        private bool _isSingleSided;
        private float _appliedHeight = -1f;
        private bool _heightRefreshScheduled;
        private bool _manualWindowGeometry;
        private bool _resizing;
        private int _resizePointerId = -1;
        private bool _resizeFromLeftEdge;
        private float _resizeStartScreenX;
        private float _resizeStartWidth;
        private float _resizeStartWindowLeft;
        private float _resizeStartWindowRight;
        private float _resizeStartWindowTop;
        private bool _disposed;

        private PrefabComparisonView(PopupWindowContent content)
        {
            _content = content;
        }

        internal static void Show(PopupWindowContent content)
        {
            if (PrefabComparisonViewRegistry.TryGet(content, out var existing))
            {
                existing.EnsureView();
                return;
            }

            var view = new PrefabComparisonView(content);
            PrefabComparisonViewRegistry.Add(content, view);
            view.EnsureView();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_resizing) EndResize();
            _editorStates.Clear();
            if (_root != null)
            {
                _root.RemoveFromHierarchy();
                _root = null;
            }

            _contentRow = null;
            _activeResizeHandle = null;
        }

        private void EnsureView()
        {
            if (_root != null) return;
            var window = _content.editorWindow;
            if (window == null)
                throw new InvalidOperationException("The Prefab Override comparison popup window is not available.");

            _savedPreviewWidth = Mathf.Clamp(
                EditorPrefs.GetFloat(PreviewWidthPrefsKey, DefaultPreviewWidth),
                MinPreviewWidth, MaxPreviewWidth);
            _singleWidthRatio = Mathf.Clamp(
                EditorPrefs.GetFloat(PreviewSingleWidthRatioPrefsKey, DefaultSingleWidthRatio),
                0.25f, 1f);
            var modification = PrefabOverridesReflection.Field<PrefabOverride>(_content, "m_Modification");
            var source = PrefabOverridesReflection.Field<Object>(_content, "m_Source");
            var instance = PrefabOverridesReflection.Field<Object>(_content, "m_Instance");
            _isSingleSided = modification == null || source == null || instance == null;
            _previewWidth = _isSingleSided
                ? _savedPreviewWidth * _singleWidthRatio
                : _savedPreviewWidth;
            _previewWidth = Mathf.Round(ClampPreviewWidth(_previewWidth));

            _root = new VisualElement { name = "uitk-patches-prefab-comparison" };
            _root.AddToClassList("uitk-patches-prefab-comparison");
            _root.style.position = Position.Absolute;
            _root.style.left = 0f;
            _root.style.top = 0f;
            _root.style.right = 0f;
            _root.style.bottom = 0f;
            _root.style.backgroundColor = EditorGUIUtility.isProSkin
                ? new Color(0.2196f, 0.2196f, 0.2196f, 1f)
                : new Color(0.7608f, 0.7608f, 0.7608f, 1f);
            ApplyStyles(_root);
            Build();
            _root.Add(PrefabOverridesReflection.CreatePopupBorder());
            AddResizeHandle(leftEdge: true);
            AddResizeHandle(leftEdge: false);
            window.rootVisualElement.Add(_root);
            foreach (var child in _root.Children())
            {
                if (child.ClassListContains("uitk-patches-prefab-comparison__header") ||
                    child.ClassListContains("uitk-patches-prefab-comparison__body"))
                    PrefabOverridesReflection.PlayEnterTransition(child);
            }

            SetPreviewWidthField(_previewWidth);
            ScheduleWindowRepaint();
        }

        private void Build()
        {
            var modification = PrefabOverridesReflection.Field<PrefabOverride>(_content, "m_Modification");
            if (modification == null)
            {
                var emptyHeader = CreateHeader();
                var noOverrides = PrefabOverridesReflection.ComparisonStyleContent("noModificationsContent",
                    "No Overrides");
                emptyHeader.Add(CreateHeaderLabel(noOverrides.text));
                _root!.Add(emptyHeader);
                _appliedHeight = PreviewHeightOffset;
                SetPreviewHeight(PreviewHeightOffset);
                return;
            }

            var source = PrefabOverridesReflection.Field<Object>(_content, "m_Source");
            var instance = PrefabOverridesReflection.Field<Object>(_content, "m_Instance");
            var sourceEditor = PrefabOverridesReflection.Field<InspectorEditor>(_content, "m_SourceEditor");
            var instanceEditor = PrefabOverridesReflection.Field<InspectorEditor>(_content, "m_InstanceEditor");
            var unappliable = PrefabOverridesReflection.Field<bool>(_content, "m_Unappliable");

            var header = CreateHeader();
            _root!.Add(header);

            var twoSides = source != null && instance != null;
            if (twoSides)
            {
                var sourceContent = PrefabOverridesReflection.ComparisonStyleContent("sourceContent",
                    "Prefab Source");
                var instanceContent = PrefabOverridesReflection.ComparisonStyleContent("instanceContent", "Override");

                var leftHeader = CreateHeaderCell(sourceContent.text);
                leftHeader.AddToClassList("uitk-patches-prefab-comparison__header-cell--source");
                var rightHeader = CreateHeaderCell(instanceContent.text);
                rightHeader.AddToClassList("uitk-patches-prefab-comparison__header-cell--right");
                rightHeader.AddToClassList("uitk-patches-prefab-comparison__header-cell--override");
                AddHeaderButtons(rightHeader, modification, unappliable);
                header.Add(leftHeader);
                header.Add(rightHeader);
            }
            else
            {
                var singleContent = source != null
                    ? PrefabOverridesReflection.ComparisonStyleContent("removedContent", "Removed")
                    : PrefabOverridesReflection.ComparisonStyleContent("addedContent", "Added");
                var singleHeader = CreateHeaderCell(singleContent.text);
                singleHeader.AddToClassList(source != null
                    ? "uitk-patches-prefab-comparison__header-cell--source"
                    : "uitk-patches-prefab-comparison__header-cell--override");
                AddHeaderButtons(singleHeader, modification, unappliable);
                header.Add(singleHeader);
            }

            var scroll = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Auto
            };
            scroll.AddToClassList("uitk-patches-prefab-comparison__body");
            _root.Add(scroll);

            _contentRow = new VisualElement { name = "uitk-patches-prefab-comparison-content" };
            _contentRow.AddToClassList("uitk-patches-prefab-comparison__content");
            _contentRow.RegisterCallback<GeometryChangedEvent>(OnContentGeometryChanged);
            scroll.Add(_contentRow);

            if (twoSides)
            {
                AddEditorSide(sourceEditor, disabled: true, "Original", true);
                AddEditorSide(instanceEditor, disabled: false, "Modified", false);
            }
            else
            {
                var editor = source != null ? sourceEditor : instanceEditor;
                AddEditorSide(editor, disabled: source != null, "Modified", false);
            }
        }

        private static VisualElement CreateHeader()
        {
            var header = new VisualElement { name = "uitk-patches-prefab-comparison-header" };
            header.AddToClassList("uitk-patches-prefab-comparison__header");
            return header;
        }

        private static VisualElement CreateHeaderCell(string? text)
        {
            var cell = new VisualElement { name = "uitk-patches-prefab-comparison-header-cell" };
            cell.AddToClassList("uitk-patches-prefab-comparison__header-cell");
            var label = CreateHeaderLabel(text);
            cell.Add(label);
            return cell;
        }

        private static Label CreateHeaderLabel(string? text)
        {
            var label = new Label(text ?? string.Empty);
            label.AddToClassList("uitk-patches-prefab-comparison__header-label");
            label.style.flexGrow = 1f;
            return label;
        }

        private void AddHeaderButtons(VisualElement cell, PrefabOverride modification, bool unappliable)
        {
            var revertContent = PrefabOverridesReflection.ComparisonStyleContent("revertContent", "Revert");
            var applyContent = PrefabOverridesReflection.ComparisonStyleContent("applyContent", "Apply");

            var revertButton = new Button(() => Revert(modification))
            {
                text = revertContent.text ?? "Revert"
            };
            revertButton.tooltip = Localized("label.prefab_comparison.revert:tooltip",
                "Revert overrides on this object.");
            revertButton.AddToClassList("uitk-patches-prefab-comparison__header-button");
            revertButton.AddToClassList("uitk-patches-prefab-comparison__header-button--revert");
            cell.Add(revertButton);

            Button? applyButton = null;
            applyButton = new Button(() =>
            {
                if (applyButton != null) ShowApplyMenu(modification, applyButton);
            })
            {
                text = (applyContent.text ?? "Apply") + " \u25BE"
            };
            applyButton.tooltip = Localized("label.prefab_comparison.apply:tooltip",
                "Apply overrides on this object.");
            applyButton.AddToClassList("uitk-patches-prefab-comparison__header-button");
            applyButton.AddToClassList("uitk-patches-prefab-comparison__header-button--apply");
            applyButton.SetEnabled(!unappliable);
            cell.Add(applyButton);
        }

        private void ShowApplyMenu(PrefabOverride modification, VisualElement anchor)
        {
            var menu = new GenericMenu();
            var callback = new GenericMenu.MenuFunction2(assetPathObject => ApplyToAsset(assetPathObject));
            if (!Reflect.For(modification).Method("HandleApplyMenuItems", menu, callback).TryInvoke(out _)) return;
            PrefabOverridesReflection.FilterApplyMenu(menu, modification);
            PrefabOverridesReflection.ShowGenericMenu(menu, _content.editorWindow, anchor.worldBound, anchor);
        }

        private void ApplyToAsset(object? assetPathObject)
        {
            Reflect.For(_content).Method("Apply", assetPathObject).TryInvoke(out _);
        }

        private static string Localized(string key, string fallback)
        {
            var text = key.S();
            return string.IsNullOrEmpty(text) || text == key ? fallback : text;
        }

        private void Revert(PrefabOverride modification)
        {
            modification.Revert();
            Reflect.For(_content).Method("UpdateAndClose").TryInvoke(out _);
        }

        private void AddEditorSide(InspectorEditor? editor, bool disabled, string comparisonModeName,
            bool hasRightBorder)
        {
            var side = new VisualElement { name = "uitk-patches-prefab-comparison-side" };
            side.AddToClassList("uitk-patches-prefab-comparison__editor");
            if (hasRightBorder) side.AddToClassList("uitk-patches-prefab-comparison__editor--right-border");

            var body = CreateUiToolkitBody(editor);
            if (body == null)
            {
                var state = new EditorState
                {
                    Editor = editor,
                    Disabled = disabled,
                    ComparisonModeName = comparisonModeName
                };
                var container = new IMGUIContainer(() => DrawEditor(state));
                container.AddToClassList("uitk-patches-prefab-comparison__legacy-editor");
                container.style.height = InitialPreviewHeight;
                state.Container = container;
                _editorStates.Add(state);
                body = container;
            }

            // Every component uses the same UI Toolkit foldout header. IMGUI-only editors keep their body in an
            // IMGUIContainer below that header instead of drawing their own native InspectorTitlebar.
            side.Add(CreateUiToolkitComponent(editor, body, disabled));
            _contentRow!.Add(side);
        }

        private static VisualElement? CreateUiToolkitBody(InspectorEditor? editor)
        {
            if (editor == null || editor.target is GameObject) return null;

            if (editor is IEmbeddedInspector embedded)
            {
                try
                {
                    var embeddedView = embedded.CreateEmbeddedInspectorGUI();
                    if (embeddedView != null) return embeddedView;
                }
                catch (Exception e)
                {
                    Utils.LogWarning(nameof(PrefabComparisonView),
                        $"UI Toolkit component view failed, falling back to IMGUI: {e.Message}");
                }
            }

            if (editor.GetType().FullName == "UnityEditor.GenericInspector") return null;
            var createMethod = ReflectionUtils.FindMethod(editor.GetType(), "CreateInspectorGUI");
            if (createMethod == null || createMethod.DeclaringType == typeof(InspectorEditor)) return null;

            var inspectorElement = new InspectorElement(editor);
            // Some IMGUI editors override CreateInspectorGUI only to wrap OnInspectorGUI in an IMGUIContainer.
            // Hosting that through InspectorElement adds its margins and leaves EditorGUIUtility in the narrow,
            // non-wide state, which makes fixed-width IMGUI layouts overlap. Draw those editors through the
            // same direct IMGUI path Unity's own comparison popup uses.
            if (IsImGuiBackedCustomInspector(editor, inspectorElement)) return null;
            return inspectorElement;
        }

        private static bool IsImGuiBackedCustomInspector(InspectorEditor editor, VisualElement inspectorElement)
        {
            foreach (var child in inspectorElement.Children())
            {
                if (child is not IMGUIContainer container ||
                    !container.ClassListContains("unity-inspector-element__custom-inspector-container"))
                    continue;

                var handler = container.onGUIHandler;
                var declaringType = handler?.Method.DeclaringType;
                if (handler != null && declaringType != null &&
                    handler.Method.Name == "OnInspectorGUI" &&
                    declaringType.IsAssignableFrom(editor.GetType()))
                    return true;
            }

            return false;
        }

        private static VisualElement CreateUiToolkitComponent(InspectorEditor? editor, VisualElement body,
            bool disabled)
        {
            var component = new VisualElement { name = "uitk-patches-prefab-comparison-component" };
            component.AddToClassList("uitk-patches-prefab-comparison__component");

            var target = editor != null ? editor.target : null;
            var title = target != null ? ObjectNames.GetInspectorTitle(target) : "(Missing)";
            var foldout = new Foldout { text = title, value = true };
            foldout.AddToClassList("uitk-patches-prefab-comparison__component-header");

            if (target != null)
            {
                var icon = EditorGUIUtility.ObjectContent(target, target.GetType()).image as Texture2D;
                var toggle = foldout.Q<Toggle>();
                var headerInput = toggle?.Q<VisualElement>(className: "unity-foldout__input");
                if (icon != null && headerInput != null)
                {
                    var image = new Image
                    {
                        image = icon,
                        scaleMode = ScaleMode.ScaleToFit,
                        pickingMode = PickingMode.Ignore
                    };
                    image.style.width = 16f;
                    image.style.height = 16f;
                    image.style.marginLeft = 2f;
                    image.style.marginRight = 5f;
                    image.style.alignSelf = Align.Center;
                    headerInput.Insert(1, image);
                }

                var headerLabel = headerInput?.Q<Label>(className: "unity-toggle__text");
                if (headerLabel != null) headerLabel.style.flexGrow = 1f;
            }

            // The native comparison popup draws a decorative foldout title bar whose content cannot be
            // collapsed. Keep the Foldout visuals but disable its toggle interaction.
            var headerToggle = foldout.Q<Toggle>();
            if (headerToggle != null)
            {
                headerToggle.focusable = false;
                DisablePointerPicking(headerToggle);
            }

            var bodyContainer = new VisualElement { name = "uitk-patches-prefab-comparison-component-body" };
            bodyContainer.AddToClassList("uitk-patches-prefab-comparison__component-body");
            bodyContainer.Add(body);
            foldout.Add(bodyContainer);
            component.Add(foldout);
            if (disabled) component.SetEnabled(false);
            return component;
        }

        private static void DisablePointerPicking(VisualElement element)
        {
            element.pickingMode = PickingMode.Ignore;
            foreach (var child in element.Children()) DisablePointerPicking(child);
        }

        private void DrawEditor(EditorState state)
        {
            if (_disposed) return;
            var container = state.Container;
            if (container == null) return;

            var width = container.resolvedStyle.width;
            if (float.IsNaN(width) || width <= 0f) width = container.layout.width;
            if (float.IsNaN(width) || width <= 0f)
            {
                var windowWidth = _content.editorWindow != null ? _content.editorWindow.position.width : 600f;
                width = _editorStates.Count > 1 ? windowWidth * 0.5f : windowWidth;
            }

            ResetGuiState();
            EditorGUIUtility.wideMode = true;
            EditorGUIUtility.labelWidth = 120f;
            SetComparisonViewMode(state.ComparisonModeName);
            SetLeftMarginCoord(1f);

            // During layout the area has no height so an inspector control that expands to the available height (the
            // blend shape list patched by Editor Patcher) measures its real content instead of filling a placeholder
            // area. Drawing uses the measured height, the same height the native comparison popup gives its area.
            var areaHeight = Event.current != null && Event.current.type == EventType.Layout
                ? 0f
                : Mathf.Max(state.MeasuredHeight, 0f);
            GUILayout.BeginArea(new Rect(1f, 0f, Mathf.Max(width - 1f, 1f), areaHeight));
            var rect = EditorGUILayout.BeginVertical();
            var editor = state.Editor;
            using (new EditorGUI.DisabledScope(state.Disabled))
            {
                if (editor == null)
                {
                    GUI.enabled = true;
                    GUILayout.Label("None - this should not happen.");
                }
                else
                {
                    EditorGUI.BeginChangeCheck();
                    if (editor.target is GameObject)
                    {
                        editor.DrawHeader();
                    }
                    else
                    {
                        EditorGUIUtility.hierarchyMode = true;
                        EditorGUILayout.BeginVertical(EditorStyles.inspectorDefaultMargins);
                        editor.OnInspectorGUI();
                        EditorGUILayout.Space();
                        EditorGUILayout.EndVertical();
                    }

                    if (EditorGUI.EndChangeCheck())
                    {
                        Reflect.For(_content).Field("m_OwnerNeedsRefresh").Set(true);
                    }
                }
            }

            EditorGUILayout.EndVertical();
            GUILayout.EndArea();

            var measured = rect.height;
            if (measured > 0f && Mathf.Abs(measured - state.MeasuredHeight) > 0.01f)
            {
                state.MeasuredHeight = measured;
                if (state.Container != null) state.Container.style.height = measured;
            }

            if (!state.HasMeasured && measured > 0f)
                state.HasMeasured = true;
        }

        private void OnContentGeometryChanged(GeometryChangedEvent _)
        {
            UpdatePreviewHeightFromContent();
        }

        private void UpdatePreviewHeightFromContent()
        {
            if (_disposed || _contentRow == null) return;

            // An unmeasured IMGUIContainer still has its placeholder height. Do not resize the popup for that
            // intermediate layout; the geometry change after measurement carries the real height.
            for (var i = 0; i < _editorStates.Count; i++)
            {
                var state = _editorStates[i];
                if (state.Container != null && !state.HasMeasured) return;
            }

            var contentHeight = _contentRow.resolvedStyle.height;
            if (float.IsNaN(contentHeight) || contentHeight <= 0f) contentHeight = _contentRow.layout.height;
            if (float.IsNaN(contentHeight) || contentHeight <= 0f) return;

            var bodyHeight = Mathf.Min(contentHeight, GetMaxVisiblePreviewHeight());
            var previewHeight = bodyHeight + PreviewHeightOffset;
            if (Mathf.Abs(previewHeight - _appliedHeight) < 0.5f) return;

            _appliedHeight = previewHeight;
            SetPreviewHeight(previewHeight);
            ScheduleWindowRepaint();
        }

        private static float GetMaxVisiblePreviewHeight()
        {
            var screenHeight = Screen.currentResolution.height / Mathf.Max(EditorGUIUtility.pixelsPerPoint, 0.01f);
            return Mathf.Clamp(screenHeight - 160f, 240f, MaxVisiblePreviewHeight);
        }

        private void ScheduleWindowRepaint()
        {
            if (_heightRefreshScheduled || _root == null) return;
            _heightRefreshScheduled = true;
            _root.schedule.Execute(() =>
            {
                _heightRefreshScheduled = false;
                if (_disposed) return;
                var window = _content.editorWindow;
                if (window == null) return;
                if (_manualWindowGeometry)
                {
                    var position = window.position;
                    SyncManualWindowGeometry(window, position.x, position.y);
                }

                window.Repaint();
            });
        }

        private void SetPreviewHeight(float height)
        {
            var access = Reflect.For(_content).Field("m_PreviewSize");
            if (!access.TryGet<Vector2>(out var size)) return;
            if (size.y == height) return;
            size.y = height;
            access.Set(size);
        }

        private void AddResizeHandle(bool leftEdge)
        {
            if (_root == null) return;
            var handle = new VisualElement
            {
                name = leftEdge
                    ? "uitk-patches-prefab-comparison-resize-left"
                    : "uitk-patches-prefab-comparison-resize-right",
                pickingMode = PickingMode.Position
            };
            handle.AddToClassList("uitk-patches-prefab-comparison__resize-handle");
            handle.AddToClassList(leftEdge
                ? "uitk-patches-prefab-comparison__resize-handle--left"
                : "uitk-patches-prefab-comparison__resize-handle--right");
            handle.style.position = Position.Absolute;
            handle.style.top = 0f;
            handle.style.bottom = 0f;
            if (leftEdge) handle.style.left = 0f;
            else handle.style.right = 0f;
            handle.style.width = ResizeHandleWidth;

            var grip = new VisualElement { pickingMode = PickingMode.Ignore };
            grip.AddToClassList("uitk-patches-prefab-comparison__resize-grip");
            handle.Add(grip);

            handle.RegisterCallback<PointerDownEvent>(evt => OnResizePointerDown(evt, handle, leftEdge));
            handle.RegisterCallback<PointerMoveEvent>(OnResizePointerMove);
            handle.RegisterCallback<PointerUpEvent>(OnResizePointerUp);
            handle.RegisterCallback<PointerCancelEvent>(_ => EndResize());
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => EndResize());
            _root.Add(handle);
        }

        private void OnResizePointerDown(PointerDownEvent evt, VisualElement handle, bool leftEdge)
        {
            if (evt.button != 0 || _resizing) return;
            var window = _content.editorWindow;
            if (window == null) return;

            _resizing = true;
            _resizePointerId = evt.pointerId;
            _resizeFromLeftEdge = leftEdge;
            _activeResizeHandle = handle;
            _resizeStartWidth = _previewWidth;
            _resizeStartScreenX = window.position.x + evt.position.x;
            _resizeStartWindowLeft = window.position.x;
            _resizeStartWindowRight = window.position.xMax;
            _resizeStartWindowTop = window.position.y;
            _manualWindowGeometry = true;

            handle.CapturePointer(evt.pointerId);
            handle.AddToClassList("uitk-patches-prefab-comparison__resize-handle--active");
            evt.StopPropagation();
        }

        private void OnResizePointerMove(PointerMoveEvent evt)
        {
            if (!_resizing || evt.pointerId != _resizePointerId) return;
            var window = _content.editorWindow;
            if (window == null)
            {
                EndResize();
                return;
            }

            var screenX = window.position.x + evt.position.x;
            var delta = screenX - _resizeStartScreenX;
            var newWidth = _resizeFromLeftEdge ? _resizeStartWidth - delta : _resizeStartWidth + delta;
            newWidth = Mathf.Round(ClampPreviewWidth(newWidth));
            if (Mathf.Abs(newWidth - _previewWidth) >= 0.01f)
            {
                _previewWidth = newWidth;
                SetPreviewWidthField(newWidth);
                var newLeft = _resizeFromLeftEdge ? _resizeStartWindowRight - newWidth : _resizeStartWindowLeft;
                SyncManualWindowGeometry(window, newLeft, _resizeStartWindowTop);
            }

            evt.StopPropagation();
        }

        private void OnResizePointerUp(PointerUpEvent evt)
        {
            if (!_resizing || evt.pointerId != _resizePointerId) return;
            EndResize();
            evt.StopPropagation();
        }

        private void EndResize()
        {
            if (!_resizing) return;
            _resizing = false;
            var handle = _activeResizeHandle;
            _activeResizeHandle = null;
            if (handle != null)
            {
                handle.RemoveFromClassList("uitk-patches-prefab-comparison__resize-handle--active");
                if (_resizePointerId >= 0 && handle.HasPointerCapture(_resizePointerId))
                    handle.ReleasePointer(_resizePointerId);
            }

            _resizePointerId = -1;
            if (_isSingleSided)
            {
                _singleWidthRatio = Mathf.Clamp(_previewWidth / Mathf.Max(_savedPreviewWidth, 1f), 0.25f, 1f);
                EditorPrefs.SetFloat(PreviewSingleWidthRatioPrefsKey, _singleWidthRatio);
            }
            else
            {
                _savedPreviewWidth = _previewWidth;
                EditorPrefs.SetFloat(PreviewWidthPrefsKey, _previewWidth);
            }
        }

        private float ClampPreviewWidth(float width)
        {
            if (_isSingleSided)
            {
                var max = Mathf.Max(MinSinglePreviewWidth, _savedPreviewWidth);
                return Mathf.Clamp(width, MinSinglePreviewWidth, max);
            }

            return Mathf.Clamp(width, MinPreviewWidth, MaxPreviewWidth);
        }

        private void SetPreviewWidthField(float width)
        {
            var access = Reflect.For(_content).Field("m_PreviewSize");
            if (!access.TryGet<Vector2>(out var size)) return;
            var roundedWidth = Mathf.Max(1f, Mathf.Round(width));
            if (size.x == roundedWidth) return;
            size.x = roundedWidth;
            access.Set(size);
        }

        private void SyncManualWindowGeometry(EditorWindow window, float left, float top)
        {
            var size = _content.GetWindowSize();
            if (float.IsNaN(size.x) || float.IsNaN(size.y) || size.x <= 0f || size.y <= 0f) return;
            window.maxSize = size;
            window.minSize = size;
            window.position = new Rect(left, top, size.x, size.y);
            SetLastWantedSize(window, size);
        }

        private static void SetLastWantedSize(EditorWindow window, Vector2 size)
        {
            Reflect.For(window).Field("m_LastWantedSize").Set(size);
        }

        private static void ResetGuiState()
        {
            Reflect.For(typeof(EditorGUIUtility)).Method("ResetGUIState").TryInvoke(out _);
        }

        private static void SetComparisonViewMode(string modeName)
        {
            var modeType = ReflectionUtils.FindType("UnityEditor.EditorGUIUtility+ComparisonViewMode");
            if (modeType == null) return;
            var mode = Enum.Parse(modeType, modeName);
            Reflect.For(typeof(EditorGUIUtility)).Property("comparisonViewMode").Set(mode);
        }

        private static void SetLeftMarginCoord(float value)
        {
            Reflect.For(typeof(EditorGUIUtility)).Property("leftMarginCoord").Set(value);
        }

        private static void ApplyStyles(VisualElement root)
        {
            if (_styleSheet == null && !_styleWarningLogged)
            {
                _styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (_styleSheet == null)
                {
                    _styleWarningLogged = true;
                    Utils.LogWarning(nameof(PrefabComparisonView),
                        $"stylesheet not found at {StyleSheetPath}");
                }
            }

            if (_styleSheet != null) root.styleSheets.Add(_styleSheet);
        }

        private sealed class EditorState
        {
            internal InspectorEditor? Editor;
            internal bool Disabled;
            internal string ComparisonModeName = "Modified";
            internal IMGUIContainer? Container;
            internal float MeasuredHeight;
            internal bool HasMeasured;
        }
    }
}
