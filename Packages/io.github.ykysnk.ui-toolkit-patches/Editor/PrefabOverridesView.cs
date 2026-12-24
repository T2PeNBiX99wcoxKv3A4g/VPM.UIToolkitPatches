using System;
using System.Collections.Generic;
using System.Linq;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using ImguiTreeView = UnityEditor.IMGUI.Controls.TreeView;
using ImguiTreeViewItem = UnityEditor.IMGUI.Controls.TreeViewItem;
using Object = UnityEngine.Object;
using UitkTreeView = UnityEngine.UIElements.TreeView;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal sealed class PrefabOverridesViewRegistry
    {
        private static readonly Dictionary<PopupWindowContent, PrefabOverridesView> Views = new();

        internal static bool TryGet(PopupWindowContent content, out PrefabOverridesView view) =>
            Views.TryGetValue(content, out view!);

        internal static void Add(PopupWindowContent content, PrefabOverridesView view) => Views[content] = view;

        internal static PrefabOverridesView? Remove(PopupWindowContent content)
        {
            if (!Views.TryGetValue(content, out var view)) return null;
            Views.Remove(content);
            return view;
        }
    }

    /// <summary>
    ///     UI Toolkit view of Unity's Prefab Overrides window. It reads the override tree and status from the native
    ///     window, renders them with UI Toolkit and calls the native actions so applying, reverting and comparing
    ///     overrides behave exactly like Unity's window.
    /// </summary>
    internal sealed class PrefabOverridesView : IDisposable
    {
        private const string StyleSheetPath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/Styles/PrefabOverrides.uss";

        private static StyleSheet? _styleSheet;
        private static bool _styleWarningLogged;

        private readonly PopupWindowContent _content;
        private readonly Dictionary<int, RowItem> _rowsByOurId = new();
        private readonly Dictionary<int, int> _originalToOurId = new();
        private readonly Dictionary<int, RowItem> _rowsByOriginalId = new();
        private readonly HashSet<int> _collapsedOriginalIds = new();
        private List<int> _selectedOriginalIds = new();

        private VisualElement? _root;
        private VisualElement? _contentHost;
        private UitkTreeView? _treeView;
        private VisualElement? _actionRow;
        private bool _suppressSelection;
        private bool _previewCallbackScheduled;
        private bool _refreshCallbackScheduled;
        private int _lastPreviewOriginalId = -1;
        private bool _disposed;

        private PrefabOverridesView(PopupWindowContent content)
        {
            _content = content;
        }

        internal static void Show(PopupWindowContent content)
        {
            if (PrefabOverridesViewRegistry.TryGet(content, out var existing))
            {
                existing.EnsureView();
                return;
            }

            var view = new PrefabOverridesView(content);
            PrefabOverridesViewRegistry.Add(content, view);
            view.EnsureView();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_treeView != null)
            {
                _treeView.selectionChanged -= OnTreeSelectionChanged;
                _treeView = null;
            }

            if (_root != null)
            {
                _root.RemoveFromHierarchy();
                _root = null;
            }

            _contentHost = null;
            _actionRow = null;
            _rowsByOurId.Clear();
            _rowsByOriginalId.Clear();
            _originalToOurId.Clear();
        }

        private void EnsureView()
        {
            if (_root != null) return;

            var window = _content.editorWindow;
            if (window == null)
                throw new InvalidOperationException("The Prefab Overrides popup window is not available.");

            _root = new VisualElement { name = "uitk-patches-prefab-overrides" };
            _root.AddToClassList("uitk-patches-prefab-overrides");
            _root.style.position = Position.Absolute;
            _root.style.left = 0f;
            _root.style.top = 0f;
            _root.style.right = 0f;
            _root.style.bottom = 0f;
            _root.style.backgroundColor = EditorGUIUtility.isProSkin
                ? new Color(0.2196f, 0.2196f, 0.2196f, 1f)
                : new Color(0.7608f, 0.7608f, 0.7608f, 1f);
            ApplyStyles(_root);
            _contentHost = new VisualElement { name = "uitk-patches-prefab-overrides-content" };
            _contentHost.AddToClassList("uitk-patches-prefab-overrides__content");
            _root.Add(_contentHost);
            _root.Add(PrefabOverridesReflection.CreatePopupBorder());
            window.rootVisualElement.Add(_root);
            Refresh();
            PrefabOverridesReflection.PlayEnterTransition(_contentHost);
        }

        internal void Refresh()
        {
            if (_disposed || _root == null || _contentHost == null) return;
            if (_content.editorWindow == null) return;

            CaptureTreeState();
            _contentHost.Clear();
            _treeView = null;
            _actionRow = null;
            _rowsByOurId.Clear();
            _rowsByOriginalId.Clear();
            _originalToOurId.Clear();

            var anyOverrides = PrefabOverridesReflection.Field<bool>(_content, "m_AnyOverrides");
            var hasApplicableOverrides = PrefabOverridesReflection.Field<bool>(_content, "m_HasApplicableOverrides");
            var invalidInstance = PrefabOverridesReflection.Field<bool>(_content, "m_InvalidComponentOnInstance");
            var modelPrefab = PrefabOverridesReflection.Field<bool>(_content, "m_ModelPrefab");
            var immutable = PrefabOverridesReflection.Field<bool>(_content, "m_Immutable");
            var invalidAsset = PrefabOverridesReflection.Field<bool>(_content, "m_InvalidComponentOnAsset");
            var missingTypes = PrefabOverridesReflection.Field<bool>(
                _content, "m_HasManagedReferencesWithMissingTypesOnAsset");
            var unusedOverrides = PrefabOverridesReflection.Field<bool>(_content, "m_UnusedOverridesExist");
            var selectedGameObjects = PrefabOverridesReflection.Field<GameObject[]>(_content, "m_SelectedGameObjects") ??
                                      Array.Empty<GameObject>();
            var multiSelection = selectedGameObjects.Length > 1;
            var originalTree = PrefabOverridesReflection.Field<object>(_content, "m_TreeView");

            BuildHeader(modelPrefab || immutable || invalidInstance);

            var body = new VisualElement { name = "uitk-patches-prefab-overrides-body" };
            body.AddToClassList("uitk-patches-prefab-overrides__body");
            _contentHost.Add(body);

            if (!anyOverrides)
            {
                if (unusedOverrides)
                {
                    body.Add(CreateUnusedOverridesButton());
                    AddSpacer(body, 6f);
                }
                else
                {
                    var noOverrides = PrefabOverridesReflection.WindowStyleContent("noOverridesText", "No overrides");
                    var label = new Label(noOverrides.text ?? string.Empty);
                    label.AddToClassList("uitk-patches-prefab-overrides__empty-label");
                    body.Add(label);
                }

                SyncOriginalTreeSelection();
                return;
            }

            if (multiSelection)
            {
                var notApplicable = invalidAsset || missingTypes || invalidInstance || modelPrefab || immutable;
                var info = notApplicable
                    ? PrefabOverridesReflection.WindowStyleContent("infoMultipleNoApply",
                        "Multiple Prefabs selected. Cannot show overrides.\nApplying is not possible for one or more Prefabs. Select individual Prefabs for details.")
                    : PrefabOverridesReflection.WindowStyleContent("infoMultiple",
                        "Multiple Prefabs selected. Cannot show overrides.");
                AddHelpBox(body, info.text, HelpBoxMessageType.Info);

                if (unusedOverrides)
                {
                    body.Add(CreateUnusedOverridesButton());
                    AddSpacer(body, 6f);
                }
                else
                {
                    AddSpacer(body, 2f);
                }

                AddActionRow();
                UpdateActionRow();
                SyncOriginalTreeSelection();
                return;
            }

            var hasModifications = originalTree != null &&
                                   PrefabOverridesReflection.Property<bool>(originalTree, "hasModifications");
            if (hasModifications && originalTree != null) BuildTree(body, originalTree);

            if (unusedOverrides)
            {
                body.Add(CreateUnusedOverridesButton());
                AddSpacer(body, 6f);
            }

            if (modelPrefab)
            {
                var infoModel = PrefabOverridesReflection.WindowStyleContent("infoModel",
                    "Applying to a Model Prefab is not possible.");
                AddHelpBox(body, infoModel.text, HelpBoxMessageType.Info);
            }

            if (anyOverrides && !multiSelection && !modelPrefab &&
                (invalidInstance || invalidAsset || missingTypes || immutable))
            {
                GUIContent warning;
                if (invalidAsset)
                    warning = PrefabOverridesReflection.WindowStyleContent("warningInvalidAsset",
                        "The Prefab file contains an invalid script. Applying is not possible. Enter Prefab Mode and either remove the script component or recover the script.");
                else if (invalidInstance)
                    warning = PrefabOverridesReflection.WindowStyleContent("warningInvalidInstance",
                        "The Prefab instance contains an invalid script. Applying is not possible. Remove or recover the script.");
                else if (missingTypes)
                    warning = PrefabOverridesReflection.WindowStyleContent("warningHasManagedReferencesWithMissingTypes",
                        "The Prefab file contains missing SerializeReference types. Applying is not possible. Enter Prefab Mode to see more details.");
                else
                    warning = PrefabOverridesReflection.WindowStyleContent("warningImmutable",
                        "The Prefab file is immutable. Applying is not possible.");
                AddHelpBox(body, warning.text, HelpBoxMessageType.Warning);
            }

            AddActionRow();
            UpdateActionRow();
            SyncOriginalTreeSelection();
        }

        private void BuildHeader(bool noApplyTitle)
        {
            var title = noApplyTitle
                ? PrefabOverridesReflection.WindowStyleContent("titleLabelNoApply", "Review or Revert Overrides")
                : PrefabOverridesReflection.WindowStyleContent("titleLabelDefault",
                    "Review, Revert or Apply Overrides");
            var header = new VisualElement { name = "uitk-patches-prefab-overrides-header" };
            header.AddToClassList("uitk-patches-prefab-overrides__header");

            var titleLabel = new Label(title.text ?? string.Empty);
            titleLabel.AddToClassList("uitk-patches-prefab-overrides__title");
            header.Add(titleLabel);

            var instanceContent = PrefabOverridesReflection.Field<GUIContent>(_content, "m_InstanceContent") ??
                                  new GUIContent();
            var stageContent = PrefabOverridesReflection.Field<GUIContent>(_content, "m_StageContent") ??
                               new GUIContent();
            var instanceLabel = PrefabOverridesReflection.WindowStyleContent("instanceLabel", "on");
            var contextLabel = PrefabOverridesReflection.WindowStyleContent("contextLabel", "in");
            header.Add(CreateInfoRow(instanceLabel.text, instanceContent));
            header.Add(CreateInfoRow(contextLabel.text, stageContent));
            _contentHost!.Add(header);
        }

        private static VisualElement CreateInfoRow(string? captionText, GUIContent content)
        {
            var row = new VisualElement();
            row.AddToClassList("uitk-patches-prefab-overrides__info-row");
            var caption = new Label(captionText ?? string.Empty);
            caption.AddToClassList("uitk-patches-prefab-overrides__info-caption");
            row.Add(caption);

            if (content.image != null)
            {
                var image = new Image
                {
                    image = content.image,
                    scaleMode = ScaleMode.ScaleToFit,
                    pickingMode = PickingMode.Ignore
                };
                image.AddToClassList("uitk-patches-prefab-overrides__info-icon");
                row.Add(image);
            }

            var label = new Label(content.text ?? string.Empty);
            label.AddToClassList("uitk-patches-prefab-overrides__info-text");
            row.Add(label);
            return row;
        }

        private void BuildTree(VisualElement body, object originalTree)
        {
            if (!Reflect.For(originalTree).Property("rootItem").TryGet<ImguiTreeViewItem>(out var root) || root == null)
                return;

            var nextOurId = 1;
            var rootItems = new List<TreeViewItemData<RowItem>>();
            var children = root.children;
            if (children == null) return;
            foreach (var child in children)
            {
                var row = CreateRow(child, ref nextOurId);
                if (row != null) rootItems.Add(ToTreeData(row));
            }

            if (rootItems.Count == 0) return;

            var tree = new UitkTreeView
            {
                name = "uitk-patches-prefab-overrides-tree",
                fixedItemHeight = 18f,
                selectionType = SelectionType.Multiple,
                showBorder = false,
                horizontalScrollingEnabled = false
            };
            tree.AddToClassList("uitk-patches-prefab-overrides__tree");
            tree.makeItem = CreateRowElement;
            tree.bindItem = BindRowElement;
            tree.selectionChanged += OnTreeSelectionChanged;
            _treeView = tree;

            tree.SetRootItems(rootItems);
            tree.ExpandAll();
            tree.RefreshItems();

            _collapsedOriginalIds.RemoveWhere(id => !_originalToOurId.ContainsKey(id));
            if (_collapsedOriginalIds.Count > 0)
            {
                foreach (var originalId in _collapsedOriginalIds)
                    if (_originalToOurId.TryGetValue(originalId, out var ourId))
                        tree.CollapseItem(ourId);
                tree.RefreshItems();
            }

            _selectedOriginalIds = _selectedOriginalIds.Where(_originalToOurId.ContainsKey).ToList();
            var selectedOurIds = _selectedOriginalIds.Select(id => _originalToOurId[id]).ToList();
            _suppressSelection = true;
            tree.SetSelectionByIdWithoutNotify(selectedOurIds);
            _suppressSelection = false;

            body.Add(tree);
        }

        private RowItem? CreateRow(ImguiTreeViewItem item, ref int nextOurId)
        {
            if (item == null) return null;

            var access = Reflect.For(item);
            var typeName = access.Property("type").TryGet<object>(out var typeValue) &&
                           typeValue != null
                ? typeValue.ToString() ?? "PREFAB_OBJECT"
                : "PREFAB_OBJECT";
            var modification = access.Field("singleModification").TryGet<object>(out var modificationValue)
                ? modificationValue as PrefabOverride
                : null;
            var overlayIcon = access.Field("overlayIcon").TryGet<Texture>(out var overlayValue)
                ? overlayValue
                : null;
            var obj = access.Property("obj").TryGet<Object>(out var objValue) ? objValue : null;

            var row = new RowItem
            {
                OurId = nextOurId++,
                OriginalId = item.id,
                DisplayName = item.displayName ?? string.Empty,
                Icon = item.icon,
                OverlayIcon = overlayIcon,
                Obj = obj,
                Modification = modification,
                TypeName = typeName
            };
            _originalToOurId[row.OriginalId] = row.OurId;
            _rowsByOurId[row.OurId] = row;
            _rowsByOriginalId[row.OriginalId] = row;

            var childItems = item.children;
            if (childItems != null)
            {
                foreach (var child in childItems)
                {
                    var childRow = CreateRow(child, ref nextOurId);
                    if (childRow != null) row.Children.Add(childRow);
                }
            }

            return row;
        }

        private static TreeViewItemData<RowItem> ToTreeData(RowItem row)
        {
            var children = new List<TreeViewItemData<RowItem>>(row.Children.Count);
            foreach (var child in row.Children) children.Add(ToTreeData(child));
            return new TreeViewItemData<RowItem>(row.OurId, row, children);
        }

        private VisualElement CreateRowElement()
        {
            var row = new VisualElement { name = "uitk-patches-prefab-overrides-row" };
            row.AddToClassList("uitk-patches-prefab-overrides__row");

            var iconContainer = new VisualElement { name = "icon-container", pickingMode = PickingMode.Ignore };
            iconContainer.AddToClassList("uitk-patches-prefab-overrides__row-icon-container");
            var icon = new Image
            {
                name = "icon",
                scaleMode = ScaleMode.ScaleToFit,
                pickingMode = PickingMode.Ignore
            };
            icon.AddToClassList("uitk-patches-prefab-overrides__row-icon");
            var overlay = new Image
            {
                name = "overlay",
                scaleMode = ScaleMode.ScaleToFit,
                pickingMode = PickingMode.Ignore
            };
            overlay.AddToClassList("uitk-patches-prefab-overrides__row-icon");
            iconContainer.Add(icon);
            iconContainer.Add(overlay);

            var label = new Label { name = "label", pickingMode = PickingMode.Ignore };
            label.AddToClassList("uitk-patches-prefab-overrides__row-label");
            row.Add(iconContainer);
            row.Add(label);
            row.RegisterCallback<ClickEvent>(_ => SchedulePreviewUpdate());
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                if (row.userData is RowItem item) ShowRowContextMenu(item, row, evt);
            });
            return row;
        }

        private void BindRowElement(VisualElement element, int index)
        {
            var tree = _treeView;
            if (tree == null) return;

            RowItem row;
            try
            {
                row = tree.GetItemDataForIndex<RowItem>(index);
            }
            catch (Exception)
            {
                return;
            }

            var icon = element.Q<Image>("icon");
            var overlay = element.Q<Image>("overlay");
            var label = element.Q<Label>("label");
            element.userData = row;
            if (icon != null)
            {
                icon.image = row.Icon;
                icon.style.display = row.Icon != null ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (overlay != null)
            {
                overlay.image = row.OverlayIcon;
                overlay.style.display = row.OverlayIcon != null ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (label != null) label.text = row.DisplayName;
            element.EnableInClassList("uitk-patches-prefab-overrides__row--disabled", row.Modification == null);
        }

        private void OnTreeSelectionChanged(IEnumerable<object> _)
        {
            if (_suppressSelection || _disposed) return;
            CaptureSelectionFromTree();
            SyncOriginalTreeSelection();
            UpdateActionRow();
            SchedulePreviewUpdate();
        }

        private void CaptureSelectionFromTree()
        {
            var selected = new List<int>();
            if (_treeView != null)
            {
                foreach (var index in _treeView.selectedIndices)
                {
                    if (index < 0) continue;
                    var ourId = _treeView.GetIdForIndex(index);
                    if (_rowsByOurId.TryGetValue(ourId, out var row)) selected.Add(row.OriginalId);
                }
            }

            _selectedOriginalIds = selected;
        }

        private void CaptureTreeState()
        {
            if (_treeView == null) return;
            CaptureSelectionFromTree();
            foreach (var pair in _originalToOurId)
            {
                if (!_rowsByOurId.TryGetValue(pair.Value, out var row) || row.Children.Count == 0) continue;
                if (!_treeView.IsExpanded(pair.Value))
                    _collapsedOriginalIds.Add(pair.Key);
                else
                    _collapsedOriginalIds.Remove(pair.Key);
            }
        }

        private void SyncOriginalTreeSelection()
        {
            var originalTree = PrefabOverridesReflection.Field<object>(_content, "m_TreeView");
            if (originalTree is ImguiTreeView tree)
                tree.state.selectedIDs = new List<int>(_selectedOriginalIds);
        }

        private void AddActionRow()
        {
            if (_contentHost == null) return;
            _actionRow = new VisualElement { name = "uitk-patches-prefab-overrides-actions" };
            _actionRow.AddToClassList("uitk-patches-prefab-overrides__action-row");
            _contentHost.Add(_actionRow);
        }

        private void UpdateActionRow()
        {
            if (_actionRow == null) return;
            _actionRow.Clear();

            var invalidAsset = PrefabOverridesReflection.Field<bool>(_content, "m_InvalidComponentOnAsset");
            var missingTypes = PrefabOverridesReflection.Field<bool>(
                _content, "m_HasManagedReferencesWithMissingTypesOnAsset");
            var immutable = PrefabOverridesReflection.Field<bool>(_content, "m_Immutable");
            var invalidInstance = PrefabOverridesReflection.Field<bool>(_content, "m_InvalidComponentOnInstance");
            var hasApplicableOverrides = PrefabOverridesReflection.Field<bool>(_content, "m_HasApplicableOverrides");
            var invalidAssetOrMissing = invalidAsset || missingTypes;

            if (_selectedOriginalIds.Count > 1)
            {
                var revertContent = PrefabOverridesReflection.Field<GUIContent>(_content, "m_RevertSelectedContent") ??
                                    new GUIContent("Revert Selected");
                var applyContent = PrefabOverridesReflection.Field<GUIContent>(_content, "m_ApplySelectedContent") ??
                                   new GUIContent("Apply Selected");
                var revertSelectedButton = CreateActionButton(revertContent, GetButtonWidth(false),
                    !invalidAssetOrMissing, () => OperateSelected("Revert"), primary: false);
                revertSelectedButton.tooltip = Localized("label.prefab_overrides.revert_selected:tooltip",
                    "Revert selected overrides.");
                _actionRow.Add(revertSelectedButton);
                Button? applySelectedButton = null;
                applySelectedButton = CreateActionButton(applyContent, GetButtonWidth(false),
                    !invalidAssetOrMissing && !immutable && !invalidInstance,
                    () => ShowApplyMenu(applySelectedButton, false), primary: true);
                applySelectedButton.tooltip = Localized("label.prefab_overrides.apply_selected:tooltip",
                    "Choose a target prefab and apply selected overrides.");
                if (applySelectedButton.enabledSelf) applySelectedButton.text += " \u25BE";
                _actionRow.Add(applySelectedButton);
            }
            else
            {
                var revertContent = PrefabOverridesReflection.Field<GUIContent>(_content, "m_RevertAllContent") ??
                                    new GUIContent("Revert All");
                var applyContent = PrefabOverridesReflection.Field<GUIContent>(_content, "m_ApplyAllContent") ??
                                   new GUIContent("Apply All");
                var revertAllButton = CreateActionButton(revertContent, GetButtonWidth(false),
                    !invalidAssetOrMissing, RevertAll, primary: false);
                revertAllButton.tooltip = Localized("label.prefab_overrides.revert_all:tooltip",
                    "Revert all overrides.");
                _actionRow.Add(revertAllButton);
                Button? applyAllButton = null;
                applyAllButton = CreateActionButton(applyContent, GetButtonWidth(true),
                    !invalidAssetOrMissing && !immutable && !invalidInstance && hasApplicableOverrides,
                    () => ShowApplyMenu(applyAllButton, true), primary: true);
                applyAllButton.tooltip = Localized("label.prefab_overrides.apply_all:tooltip",
                    "Choose a target prefab and apply all overrides.");
                if (applyAllButton.enabledSelf) applyAllButton.text += " \u25BE";
                _actionRow.Add(applyAllButton);
            }
        }

        private float GetButtonWidth(bool applyAll)
        {
            var width = PrefabOverridesReflection.Field<float>(_content,
                applyAll ? "m_ApplyButtonWidth" : "m_ButtonWidth");
            return width > 0f ? width : 120f;
        }

        private static Button CreateActionButton(GUIContent content, float width, bool enabled, Action onClick,
            bool primary)
        {
            var button = new Button(onClick) { text = content.text ?? string.Empty };
            button.AddToClassList("uitk-patches-prefab-overrides__action-button");
            button.AddToClassList(primary
                ? "uitk-patches-prefab-overrides__action-button--apply"
                : "uitk-patches-prefab-overrides__action-button--revert");
            button.style.width = width;
            button.SetEnabled(enabled);
            return button;
        }

        private void RevertAll()
        {
            if (!InvokeWindowBool("RevertAll")) return;
            var window = _content.editorWindow;
            if (window != null) window.Close();
        }

        private void ApplyAll()
        {
            if (!InvokeWindowBool("ApplyAll")) return;
            var window = _content.editorWindow;
            if (window != null) window.Close();
        }

        private void ShowApplyMenu(Button? anchor, bool applyAll)
        {
            if (anchor == null) return;
            var modifications = applyAll ? CollectAllModifications() : CollectSelectedModifications();
            var groups = PrefabOverridesReflection.CollectApplyTargetGroups(modifications);
            var menu = new GenericMenu();
            if (groups.Count == 0)
            {
                var fallbackLabel = applyAll
                    ? PrefabOverridesReflection.Field<GUIContent>(_content, "m_ApplyAllContent")?.text ??
                      "Apply All"
                    : PrefabOverridesReflection.Field<GUIContent>(_content, "m_ApplySelectedContent")?.text ??
                      "Apply Selected";
                menu.AddItem(new GUIContent(fallbackLabel), false, () =>
                {
                    if (applyAll) ApplyAll();
                    else OperateSelected("Apply");
                });
            }
            else
            {
                AddApplyTargetMenuItems(menu, groups, applyAll);
            }

            PrefabOverridesReflection.ShowGenericMenu(menu, _content.editorWindow, anchor.worldBound, anchor);
        }

        private void AddApplyTargetMenuItems(GenericMenu menu,
            IReadOnlyList<PrefabOverridesReflection.ApplyTargetGroup> groups, bool applyAll)
        {
            foreach (var group in groups)
            {
                var captured = group;
                if (applyAll)
                    menu.AddItem(new GUIContent(captured.Label), false,
                        () => ApplyAllToTarget(captured.Modifications, captured.AssetPath));
                else
                    menu.AddItem(new GUIContent(captured.Label), false,
                        () => ApplySelectedToTarget(captured.Modifications, captured.AssetPath));
            }
        }

        private void ApplyAllToTarget(IReadOnlyList<PrefabOverride> modifications, string assetPath)
        {
            if (string.Equals(assetPath, GetDefaultApplyPath(), StringComparison.OrdinalIgnoreCase))
            {
                ApplyAll();
                return;
            }

            if (!PrefabOverridesReflection.ApplyOverridesToPath(modifications, assetPath)) return;
            var window = _content.editorWindow;
            if (window != null) window.Close();
            else ScheduleOriginalRefresh();
        }

        private void ApplySelectedToTarget(IReadOnlyList<PrefabOverride> modifications, string assetPath)
        {
            var canBatch = true;
            foreach (var modification in modifications)
            {
                if (modification == null ||
                    modification is ObjectOverride or AddedGameObject or RemovedGameObject or RemovedComponent)
                    continue;
                canBatch = false;
                break;
            }

            if (canBatch)
            {
                if (PrefabOverridesReflection.ApplyOverridesToPath(modifications, assetPath))
                    ScheduleOriginalRefresh();
                return;
            }

            if (string.Equals(assetPath, GetDefaultApplyPath(), StringComparison.OrdinalIgnoreCase) &&
                CanUseNativeSelectedOperations())
            {
                OperateSelected("Apply");
                return;
            }

            if (PrefabOverridesReflection.ApplyOverridesToPath(modifications, assetPath))
                ScheduleOriginalRefresh();
        }

        private void RevertSelectedModifications(IReadOnlyList<PrefabOverride> modifications)
        {
            if (CanUseNativeSelectedOperations())
            {
                OperateSelected("Revert");
                return;
            }

            if (PrefabOverridesReflection.RevertOverrides(modifications)) ScheduleOriginalRefresh();
        }

        private bool CanUseNativeSelectedOperations()
        {
            if (_selectedOriginalIds.Count == 0) return false;
            foreach (var originalId in _selectedOriginalIds)
            {
                if (!_rowsByOriginalId.TryGetValue(originalId, out var row) || row.Modification == null)
                    return false;
            }

            return true;
        }

        private string GetDefaultApplyPath()
        {
            var selectedGameObjects =
                PrefabOverridesReflection.Field<GameObject[]>(_content, "m_SelectedGameObjects");
            if (selectedGameObjects == null || selectedGameObjects.Length == 0 ||
                selectedGameObjects[0] == null)
                return string.Empty;
            try
            {
                return PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(selectedGameObjects[0]) ??
                       string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private List<PrefabOverride> CollectAllModifications()
        {
            var modifications = new List<PrefabOverride>();
            var seen = new HashSet<PrefabOverride>();
            foreach (var row in _rowsByOurId.Values)
            {
                if (row.Modification == null || !seen.Add(row.Modification)) continue;
                modifications.Add(row.Modification);
            }

            return modifications;
        }

        private List<PrefabOverride> CollectSelectedModifications()
        {
            var modifications = new List<PrefabOverride>();
            var seen = new HashSet<PrefabOverride>();
            foreach (var originalId in _selectedOriginalIds)
            {
                if (!_rowsByOriginalId.TryGetValue(originalId, out var row)) continue;
                AddRowModifications(row, modifications, seen);
            }

            return modifications;
        }

        private static void AddRowModifications(RowItem row, List<PrefabOverride> modifications,
            HashSet<PrefabOverride> seen)
        {
            if (row.Modification != null)
            {
                if (seen.Add(row.Modification)) modifications.Add(row.Modification);
                return;
            }

            foreach (var child in row.Children) AddRowModifications(child, modifications, seen);
        }

        private void ShowRowContextMenu(RowItem row, VisualElement rowElement, ContextClickEvent evt)
        {
            evt.StopPropagation();
            if (!_selectedOriginalIds.Contains(row.OriginalId)) SelectOnlyRow(row);

            var menu = new GenericMenu();
            if (row.Obj != null)
            {
                var persistent = IsPersistentOverrideObject(row.Obj);
                var label = Localized(
                    persistent
                        ? "label.prefab_overrides.context_menu.ping_asset"
                        : "label.prefab_overrides.context_menu.select_in_scene",
                    persistent ? "Ping Asset" : "Select in Scene");
                var obj = row.Obj;
                menu.AddItem(new GUIContent(label), false, () => SelectOverrideObject(obj));
                menu.AddSeparator(string.Empty);
            }

            var modifications = CollectSelectedModifications();
            if (modifications.Count > 0)
            {
                var revertLabel = modifications.Count > 1
                    ? PrefabOverridesReflection.Field<GUIContent>(_content, "m_RevertSelectedContent")?.text ??
                      "Revert Selected"
                    : PrefabOverridesReflection.ComparisonStyleContent("revertContent", "Revert").text ??
                      "Revert";
                menu.AddItem(new GUIContent(revertLabel), false,
                    () => RevertSelectedModifications(modifications));

                var groups = PrefabOverridesReflection.CollectApplyTargetGroups(modifications);
                if (groups.Count == 0)
                {
                    var applyLabel = modifications.Count > 1
                        ? PrefabOverridesReflection.Field<GUIContent>(_content, "m_ApplySelectedContent")?.text ??
                          "Apply Selected"
                        : PrefabOverridesReflection.ComparisonStyleContent("applyContent", "Apply").text ??
                          "Apply";
                    menu.AddDisabledItem(new GUIContent(applyLabel), false);
                }
                else
                {
                    AddApplyTargetMenuItems(menu, groups, false);
                }
            }

            PrefabOverridesReflection.ShowGenericMenu(menu, _content.editorWindow,
                new Rect(evt.mousePosition, Vector2.zero), rowElement);
        }

        private void SelectOnlyRow(RowItem row)
        {
            if (_treeView != null)
            {
                _suppressSelection = true;
                _treeView.SetSelectionByIdWithoutNotify(new List<int> { row.OurId });
                _suppressSelection = false;
            }

            _selectedOriginalIds = new List<int> { row.OriginalId };
            SyncOriginalTreeSelection();
            UpdateActionRow();
            if (PrefabOverridesReflection.IsPopupWindowWithoutFocusVisible())
                PrefabOverridesReflection.HidePopupWindowWithoutFocus();
            _lastPreviewOriginalId = -1;
        }

        private static string Localized(string key, string fallback)
        {
            var text = key.S();
            return string.IsNullOrEmpty(text) || text == key ? fallback : text;
        }

        private static bool IsPersistentOverrideObject(Object obj)
        {
            var gameObject = obj as GameObject ?? (obj as Component)?.gameObject;
            return EditorUtility.IsPersistent(obj) ||
                   (gameObject != null && EditorUtility.IsPersistent(gameObject));
        }

        private static void SelectOverrideObject(Object obj)
        {
            if (obj == null) return;
            var gameObject = obj as GameObject ?? (obj as Component)?.gameObject;
            if (gameObject != null && !EditorUtility.IsPersistent(gameObject))
            {
                Selection.activeGameObject = gameObject;
                EditorGUIUtility.PingObject(gameObject);
                return;
            }

            Selection.activeObject = obj;
            EditorGUIUtility.PingObject(obj);
        }

        private void OperateSelected(string operationName)
        {
            var operationType = ReflectionUtils.FindType("UnityEditor.PrefabUtility+OverrideOperation");
            if (operationType == null) return;
            var operation = Enum.Parse(operationType, operationName);
            SyncOriginalTreeSelection();

            // Native selected-override apply writes each override separately. Keep the asset database in editing
            // mode around the whole call so Unity imports the changed prefab chain only once.
            var batchApply = string.Equals(operationName, "Apply", StringComparison.Ordinal);
            if (batchApply) AssetDatabase.StartAssetEditing();
            bool succeeded;
            try
            {
                succeeded = InvokeWindowBool("OperateSelectedOverrides", operation);
            }
            finally
            {
                if (batchApply) AssetDatabase.StopAssetEditing();
            }

            if (!succeeded) return;
            ScheduleOriginalRefresh();
        }

        private bool InvokeWindowBool(string name, params object?[] arguments)
        {
            return Reflect.For(_content).Method(name, arguments).TryInvoke<bool>(out var result) && result;
        }

        private void ScheduleOriginalRefresh()
        {
            if (_root == null)
            {
                InvokeOriginalRefreshStatus();
                return;
            }

            if (_refreshCallbackScheduled) return;
            _refreshCallbackScheduled = true;
            _root.schedule.Execute(() =>
            {
                _refreshCallbackScheduled = false;
                if (_disposed) return;
                InvokeOriginalRefreshStatus();
            });
        }

        private void InvokeOriginalRefreshStatus()
        {
            Reflect.For(_content).Method("RefreshStatus", true).TryInvoke(out _);
        }

        private void SchedulePreviewUpdate()
        {
            if (_previewCallbackScheduled || _disposed || _root == null) return;
            _previewCallbackScheduled = true;
            _root.schedule.Execute(() =>
            {
                _previewCallbackScheduled = false;
                if (_disposed) return;
                UpdatePreviewForSelection();
            });
        }

        private void UpdatePreviewForSelection()
        {
            if (_disposed || _root == null) return;

            if (_selectedOriginalIds.Count != 1)
            {
                if (PrefabOverridesReflection.IsPopupWindowWithoutFocusVisible())
                    PrefabOverridesReflection.HidePopupWindowWithoutFocus();
                _lastPreviewOriginalId = -1;
                return;
            }

            var originalId = _selectedOriginalIds[0];
            if (!_rowsByOriginalId.TryGetValue(originalId, out var row) || row.Obj == null) return;
            if (PrefabOverridesReflection.IsPopupWindowWithoutFocusVisible() &&
                _lastPreviewOriginalId == originalId)
                return;

            var originalTree = PrefabOverridesReflection.Field<object>(_content, "m_TreeView");
            if (originalTree == null) return;

            Object? source;
            Object? instance;
            if (row.TypeName == "REMOVED_OBJECT")
            {
                source = row.Obj;
                instance = null;
            }
            else if (row.TypeName == "ADDED_OBJECT")
            {
                source = null;
                instance = row.Obj;
            }
            else
            {
                source = PrefabUtility.GetCorrespondingObjectFromSource(row.Obj);
                instance = row.Obj;
            }

            var comparisonType = ReflectionUtils.FindType(PrefabOverridesReflection.ComparisonViewPopupTypeName);
            if (!PrefabOverridesReflection.TryCreatePopup(comparisonType, out var popup, source, instance,
                    row.Modification, originalTree) || popup == null)
                return;

            var anchorRect = GetRowAnchorRect(originalId);
            _lastPreviewOriginalId = originalId;
            PrefabOverridesReflection.ShowPopupWindowWithoutFocus(_content.editorWindow, anchorRect, popup,
                "Left", "Right", "Below");
        }

        private Rect GetRowAnchorRect(int originalId)
        {
            var rect = _root?.worldBound ?? new Rect(0f, 0f, 300f, 60f);
            if (_treeView == null) return rect;

            var treeBound = _treeView.worldBound;
            var height = 18f;
            var x = treeBound.x;
            var y = treeBound.y;
            if (_originalToOurId.TryGetValue(originalId, out var ourId))
            {
                var element = _treeView.GetRootElementForId(ourId);
                if (element != null)
                {
                    var bound = element.worldBound;
                    if (!float.IsNaN(bound.y) && bound.height > 0f)
                    {
                        x = bound.x;
                        y = bound.y;
                        height = bound.height;
                    }
                }
            }

            return new Rect(x, y, treeBound.width > 0f ? treeBound.width : rect.width, height);
        }

        private Button CreateUnusedOverridesButton()
        {
            var content = PrefabOverridesReflection.WindowStyleContent("removeUnusedOverridesButtonContent",
                "Unused overrides");
            Button? button = null;
            button = new Button(() =>
            {
                if (button != null) ShowUnusedOverridesPopup(button);
            });
            button.AddToClassList("uitk-patches-prefab-overrides__unused-button");
            button.tooltip = content.tooltip ?? string.Empty;

            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("uitk-patches-prefab-overrides__unused-button-content");
            if (content.image != null)
            {
                var image = new Image
                {
                    image = content.image,
                    scaleMode = ScaleMode.ScaleToFit,
                    pickingMode = PickingMode.Ignore
                };
                image.AddToClassList("uitk-patches-prefab-overrides__unused-icon");
                row.Add(image);
            }

            var label = new Label(content.text ?? string.Empty) { pickingMode = PickingMode.Ignore };
            row.Add(label);
            button.Add(row);
            return button;
        }

        private void ShowUnusedOverridesPopup(VisualElement anchor)
        {
            var selectedGameObjects =
                PrefabOverridesReflection.Field<GameObject[]>(_content, "m_SelectedGameObjects");
            var unusedType = ReflectionUtils.FindType(PrefabOverridesReflection.UnusedOverridesViewPopupTypeName);
            if (selectedGameObjects == null || unusedType == null) return;
            if (!PrefabOverridesReflection.TryCreatePopup(unusedType, out var popup, selectedGameObjects, _content) ||
                popup == null)
                return;
            PrefabOverridesReflection.ShowPopupWindowWithoutFocus(_content.editorWindow, anchor.worldBound, popup,
                "Left", "Right");
        }

        private static void AddHelpBox(VisualElement parent, string? text, HelpBoxMessageType messageType)
        {
            var box = new HelpBox(text ?? string.Empty, messageType);
            box.AddToClassList("uitk-patches-prefab-overrides__help");
            parent.Add(box);
        }

        private static void AddSpacer(VisualElement parent, float height)
        {
            var spacer = new VisualElement();
            spacer.AddToClassList("uitk-patches-prefab-overrides__spacer");
            spacer.style.height = height;
            parent.Add(spacer);
        }

        private static void ApplyStyles(VisualElement root)
        {
            if (_styleSheet == null && !_styleWarningLogged)
            {
                _styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (_styleSheet == null)
                {
                    _styleWarningLogged = true;
                    Utils.LogWarning(nameof(PrefabOverridesView),
                        $"stylesheet not found at {StyleSheetPath}");
                }
            }

            if (_styleSheet != null) root.styleSheets.Add(_styleSheet);
        }

        private sealed class RowItem
        {
            internal int OurId;
            internal int OriginalId;
            internal string DisplayName = string.Empty;
            internal Texture2D? Icon;
            internal Texture? OverlayIcon;
            internal Object? Obj;
            internal PrefabOverride? Modification;
            internal string TypeName = "PREFAB_OBJECT";
            internal readonly List<RowItem> Children = new();
        }
    }
}
