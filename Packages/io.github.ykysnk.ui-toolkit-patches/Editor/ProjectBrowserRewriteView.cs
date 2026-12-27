using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using io.github.ykysnk.utils.NonUdon.ReflectionDelegate;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Experimental UI Toolkit replacement for Unity's Project window content. The native
    ///     <see cref="EditorWindow" /> stays as the host so window layout, focus, and the Project tab keep working; its
    ///     IMGUI <c>OnGUI</c> is skipped while this view is attached. Context menus are shown through Unity's own
    ///     <c>Assets/</c> popup menu so the native items and selection actions remain available.
    /// </summary>
    internal sealed class ProjectBrowserRewriteView
    {
        private const string SavedSearchPrefsPrefix = "io.github.ykysnk.ui-toolkit-patches.project-browser.saved-searches.";
        private const float ToolbarHeight = 20f;
        private const float RowMinHeight = 16f;
        private const float DefaultTreeWidth = 215f;
        private const float SplitterWidth = 4f;
        private const float BottomBarHeight = 20f;

        private static readonly Color Background = new Color32(56, 56, 56, 255);
        private static readonly Color ToolbarBackground = new Color32(50, 50, 50, 255);
        private static readonly Color BorderColor = new Color32(34, 34, 34, 255);
        private static readonly Color TextColor = new Color32(210, 210, 210, 255);
        private static readonly Color MutedTextColor = new Color32(150, 150, 150, 255);
        private static readonly Color SelectedColor = new Color32(44, 93, 135, 255);
        private static readonly Color RowEvenColor = new Color32(51, 51, 51, 255);
        private static readonly Color RowOddColor = new Color32(55, 55, 55, 255);
        private static readonly Color ActiveButtonColor = new Color32(70, 110, 145, 255);
        private static readonly Color ButtonNormalColor = new Color32(60, 60, 60, 255);
        private static readonly Color ButtonHoverColor = new Color32(82, 82, 82, 255);
        private static readonly Color Transparent = new Color(0f, 0f, 0f, 0f);
        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();

        private static readonly string[] AssetTypes =
        {
            "AnimationClip", "AudioClip", "ComputeShader", "Font", "GUISkin", "Material", "Mesh", "Model",
            "PhysicMaterial", "Prefab", "Scene", "Script", "Shader", "Sprite", "TextAsset", "Texture2D",
            "VideoClip"
        };

        private static readonly Dictionary<EditorWindow, ProjectBrowserRewriteView> Views = new();
        private static readonly Type? FolderIconStoreType =
            ReflectionUtils.FindType("io.github.ykysnk.ykyToolkit.Editor.FolderIconStore");
        private static readonly Type? OpenSearchHelperType =
            ReflectionUtils.FindType("UnityEditor.SearchService.OpenSearchHelper");
        private static readonly Type? PackageManagerUtilityType =
            ReflectionUtils.FindType("UnityEditor.PackageManagerUtilityInternal");
        private static readonly Type? SavedSearchFiltersType =
            ReflectionUtils.FindType("UnityEditor.SavedSearchFilters");
        private static readonly PropertyGetter<int>? HiddenPackagesCount = CreateHiddenPackagesCountGetter();
        private static readonly Func<Dictionary<string, float>>? GetAllLabelsDelegate =
            ReflectionWrapper.TryGetDelegate<Func<Dictionary<string, float>>>(typeof(AssetDatabase), "GetAllLabels");

        private readonly EditorWindow _window;
        private readonly VisualElement _overlay;
        private readonly VisualElement _treePane;
        private readonly TreeView _folderTree;
        private readonly IMGUIContainer _treeCallbackOverlay;
        private readonly List<VisualElement> _treeItemRows = new();
        private readonly VisualElement _rightPane;
        private readonly VisualElement _breadcrumbBar;
        private readonly VisualElement _listContent;
        private readonly VisualElement _emptyLabel;
        private readonly ScrollView _assetScroll;
        private readonly IMGUIContainer _callbackOverlay;
        private readonly TextField _searchField;
        private readonly Button _searchClearButton;
        private readonly Image _bottomPathIcon;
        private readonly Label _bottomPathLabel;
        private readonly Button _createButton;
        private readonly Button _typeButton;
        private readonly Button _labelButton;
        private readonly Button _logButton;
        private readonly Button _saveSearchButton;
        private readonly Button _hiddenPackagesButton;
        private readonly Label _hiddenPackagesLabel;
        private readonly Slider _iconSizeSlider;
        private readonly List<RowData> _rows = new();
        private readonly List<SavedSearchState> _savedSearches = new();
        private readonly List<FavoritePathState> _favoritePaths = new();
        private readonly Dictionary<string, List<string>> _subFolders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture> _folderIcons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _folderIds = new(StringComparer.Ordinal);

        private string _currentFolder;
        private string _selectedPath = string.Empty;
        private string _searchText = string.Empty;
        private string _typeFilter = string.Empty;
        private string _labelFilter = string.Empty;
        private string _logFilter = string.Empty;
        private float _treeWidth = DefaultTreeWidth;
        private float _iconSize = 16f;
        private bool _skipHiddenPackages;
        private bool _refreshQueued;
        private bool _disposed;
        private bool _resizingTree;
        private bool _syncingTreeSelection;
        private int _nextFolderId = 1;
        private int _favoritesRootId;
        private SearchScope _searchScope = SearchScope.All;
        private bool _dragPointerDown;
        private bool _dragging;
        private Vector2 _dragStartPosition;
        private string _dragCandidatePath = string.Empty;
        private bool _dragCandidateIsFolder;
        private VisualElement? _dragGhost;
        private Label? _dragGhostLabel;
        private IVisualElementScheduledItem? _searchSchedule;
        private IVisualElementScheduledItem? _previewSchedule;

        private delegate bool ImportLogCountsDelegate(GUID guid, out int errors, out int warnings);
        private static readonly ImportLogCountsDelegate? ImportLogCounts = CreateImportLogCounts();

        private enum SearchScope
        {
            All,
            Packages,
            Assets,
            SelectedFolder
        }

        private sealed class FolderNode
        {
            public string Path = string.Empty;
            public bool IsSaved;
            public bool IsFavoritesRoot;
            public bool IsPathFavorite;
            public bool FavoriteIsFolder;
            public string FavoritePath = string.Empty;
            public int FavoriteId;
            public SavedSearchState? Saved;
        }

        private sealed class RowData
        {
            public VisualElement Row = null!;
            public Image? Image;
            public string Path = string.Empty;
            public string Guid = string.Empty;
            public int InstanceId;
            public int RowIndex;
            public Object? PreviewAsset;
            public bool PreviewPending;
        }

        private sealed class DropTarget
        {
            public string Path = string.Empty;
            public bool IsFolder = true;
        }

        [Serializable]
        private sealed class SavedSearchState
        {
            public string name = string.Empty;
            public string query = string.Empty;
            public string type = string.Empty;
            public string label = string.Empty;
            public string log = string.Empty;
            public int favoriteId;
        }

        [Serializable]
        private sealed class SavedSearchCollection
        {
            public SavedSearchState[] items = Array.Empty<SavedSearchState>();
        }

        [Serializable]
        private sealed class FavoritePathState
        {
            public string path = string.Empty;
            public bool isFolder;
        }

        [Serializable]
        private sealed class FavoritePathCollection
        {
            public FavoritePathState[] items = Array.Empty<FavoritePathState>();
        }

        private ProjectBrowserRewriteView(EditorWindow window)
        {
            _window = window;
            _currentFolder = ResolveInitialFolder();
            LoadSavedSearches();
            LoadFavoritePaths();

            _overlay = new VisualElement { name = "utkp-project-browser-rewrite" };
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = 0f;
            _overlay.style.top = 0f;
            _overlay.style.right = 0f;
            _overlay.style.bottom = 0f;
            _overlay.style.backgroundColor = Background;

            // Full-width toolbar (Create, search, filters, save search, hidden packages). EditorToolbox's 20 px
            // toolbar is attached to rootVisualElement after this overlay and occupies the middle strip, matching
            // Unity's native toolbar layout where the Create button is on the left and search/filters are on the right.
            var toolbar = new VisualElement { name = "utkp-project-browser-toolbar" };
            toolbar.style.height = ToolbarHeight;
            toolbar.style.flexShrink = 0f;
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.alignItems = Align.Center;
            toolbar.style.paddingLeft = 0f;
            toolbar.style.paddingRight = 0f;
            toolbar.style.backgroundColor = ToolbarBackground;
            toolbar.style.borderBottomWidth = 1f;
            toolbar.style.borderBottomColor = BorderColor;
            _overlay.Add(toolbar);

            _createButton = CreateCreateButton(ShowCreateMenu);
            toolbar.Add(_createButton);

            var toolbarSpacer = new VisualElement();
            toolbarSpacer.style.flexGrow = 1f;
            toolbar.Add(toolbarSpacer);

            var searchBox = new VisualElement { name = "utkp-project-browser-search-box" };
            searchBox.style.width = 300f;
            searchBox.style.height = 20f;
            searchBox.style.flexDirection = FlexDirection.Row;
            searchBox.style.alignItems = Align.Center;
            searchBox.style.backgroundColor = new Color(0.165f, 0.165f, 0.165f, 1f);
            searchBox.style.borderLeftWidth = 1f;
            searchBox.style.borderRightWidth = 1f;
            searchBox.style.borderTopWidth = 1f;
            searchBox.style.borderBottomWidth = 1f;
            searchBox.style.borderLeftColor = BorderColor;
            searchBox.style.borderRightColor = BorderColor;
            searchBox.style.borderTopColor = BorderColor;
            searchBox.style.borderBottomColor = BorderColor;
            toolbar.Add(searchBox);

            var searchIcon = new Image
            {
                image = EditorGUIUtility.IconContent("Search Icon").image,
                pickingMode = PickingMode.Ignore
            };
            searchIcon.style.width = 14f;
            searchIcon.style.height = 14f;
            searchIcon.style.marginLeft = 5f;
            searchIcon.style.marginRight = 3f;
            searchIcon.scaleMode = ScaleMode.ScaleToFit;
            searchBox.Add(searchIcon);

            _searchField = new TextField();
            _searchField.style.flexGrow = 1f;
            _searchField.style.flexShrink = 1f;
            _searchField.style.height = 18f;
            _searchField.style.marginLeft = 0f;
            _searchField.style.marginRight = 0f;
            _searchField.style.marginTop = 0f;
            _searchField.style.marginBottom = 0f;
            _searchField.style.borderLeftWidth = 0f;
            _searchField.style.borderRightWidth = 0f;
            _searchField.style.borderTopWidth = 0f;
            _searchField.style.borderBottomWidth = 0f;
            _searchField.style.backgroundColor = Transparent;
            _searchField.tooltip = "Search the project (or filter the current folder when empty)";
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                UpdateToolbarStates();
                ScheduleSearch();
            });
            searchBox.Add(_searchField);

            _searchClearButton = CreateEmbeddedIconButton(
                EditorGUIUtility.IconContent("clear").image, "Clear search", ClearSearch);
            _searchClearButton.style.width = 20f;
            searchBox.Add(_searchClearButton);

            var searchJumpButton = CreateEmbeddedIconButton(
                EditorGUIUtility.IconContent("SearchJump Icon").image, "Open in Search", OpenAdvancedSearch);
            searchBox.Add(searchJumpButton);

            _typeButton = CreateIconButton(EditorGUIUtility.IconContent("FilterByType").image, "Search by Type",
                20f, ShowTypeMenu);
            toolbar.Add(_typeButton);

            _labelButton = CreateIconButton(EditorGUIUtility.IconContent("FilterByLabel").image, "Search by Label",
                20f, ShowLabelMenu);
            toolbar.Add(_labelButton);

            _logButton = CreateIconButton(EditorGUIUtility.IconContent("d_console.erroricon.inactive.sml").image,
                "Search by Import Log Type", 20f, ShowLogMenu);
            toolbar.Add(_logButton);

            _saveSearchButton = CreateIconButton(EditorGUIUtility.IconContent("Favorite").image, "Save search",
                20f, SaveCurrentSearch);
            toolbar.Add(_saveSearchButton);

            _hiddenPackagesButton = new Button(ToggleHiddenPackages)
            {
                text = string.Empty,
                tooltip = "Number of hidden packages, click to toggle hidden packages visibility"
            };
            ApplyToolbarButtonVisual(_hiddenPackagesButton, 36f);
            var visibilityIcon = new Image
            {
                image = EditorGUIUtility.IconContent("SceneViewVisibility").image,
                pickingMode = PickingMode.Ignore
            };
            visibilityIcon.style.position = Position.Absolute;
            visibilityIcon.style.left = 3f;
            visibilityIcon.style.top = 2f;
            visibilityIcon.style.width = 16f;
            visibilityIcon.style.height = 16f;
            visibilityIcon.scaleMode = ScaleMode.ScaleToFit;
            _hiddenPackagesButton.Add(visibilityIcon);
            _hiddenPackagesLabel = new Label { pickingMode = PickingMode.Ignore };
            _hiddenPackagesLabel.style.position = Position.Absolute;
            _hiddenPackagesLabel.style.left = 20f;
            _hiddenPackagesLabel.style.top = 1f;
            _hiddenPackagesLabel.style.color = TextColor;
            _hiddenPackagesLabel.style.fontSize = 11f;
            _hiddenPackagesButton.Add(_hiddenPackagesLabel);
            toolbar.Add(_hiddenPackagesButton);

            var main = new VisualElement { name = "utkp-project-browser-main" };
            main.style.flexGrow = 1f;
            main.style.flexShrink = 1f;
            main.style.flexDirection = FlexDirection.Row;
            _overlay.Add(main);

            _treePane = new VisualElement { name = "utkp-project-browser-tree" };
            _treePane.style.width = _treeWidth;
            _treePane.style.flexShrink = 0f;
            main.Add(_treePane);

            _folderTree = new TreeView(16, MakeTreeItem, BindTreeItem)
            {
                name = "utkp-project-browser-folder-tree"
            };
            _folderTree.style.flexGrow = 1f;
            _folderTree.style.flexShrink = 1f;
            _folderTree.style.backgroundColor = Transparent;
            _folderTree.showAlternatingRowBackgrounds = AlternatingRowBackground.All;
            _folderTree.selectionType = SelectionType.Single;
            _folderTree.selectedIndicesChanged += OnTreeSelectedIndicesChanged;
            _folderTree.destroyItem = element => _treeItemRows.Remove(element);
            _treePane.Add(_folderTree);

            _treeCallbackOverlay = new IMGUIContainer(DrawTreeExtensionCallbacks)
            {
                name = "utkp-project-browser-tree-callbacks", pickingMode = PickingMode.Ignore
            };
            _treeCallbackOverlay.style.position = Position.Absolute;
            _treeCallbackOverlay.style.left = 0f;
            _treeCallbackOverlay.style.top = 0f;
            _treeCallbackOverlay.style.right = 0f;
            _treeCallbackOverlay.style.bottom = 0f;
            _treePane.Add(_treeCallbackOverlay);

            var splitter = new VisualElement { name = "utkp-project-browser-splitter" };
            splitter.style.width = SplitterWidth;
            splitter.style.flexShrink = 0f;
            splitter.style.backgroundColor = Transparent;
            splitter.style.borderLeftWidth = 1f;
            splitter.style.borderLeftColor = BorderColor;
            splitter.RegisterCallback<MouseEnterEvent>(_ => splitter.style.borderLeftColor = ActiveButtonColor);
            splitter.RegisterCallback<MouseLeaveEvent>(_ => splitter.style.borderLeftColor = BorderColor);
            main.Add(splitter);
            splitter.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _resizingTree = true;
                evt.StopPropagation();
            });
            _overlay.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!_resizingTree) return;
                var localX = evt.position.x - _overlay.worldBound.x;
                _treeWidth = Mathf.Clamp(localX, 140f, 600f);
                _treePane.style.width = _treeWidth;
            });
            _overlay.RegisterCallback<PointerUpEvent>(evt => { _resizingTree = false; });

            _rightPane = new VisualElement { name = "utkp-project-browser-assets" };
            _rightPane.style.flexGrow = 1f;
            _rightPane.style.flexShrink = 1f;
            _rightPane.style.flexDirection = FlexDirection.Column;
            main.Add(_rightPane);

            _breadcrumbBar = new VisualElement { name = "utkp-project-browser-breadcrumb" };
            _breadcrumbBar.style.height = 22f;
            _breadcrumbBar.style.flexShrink = 0f;
            _breadcrumbBar.style.flexDirection = FlexDirection.Row;
            _breadcrumbBar.style.alignItems = Align.Center;
            _breadcrumbBar.style.paddingLeft = 6f;
            _breadcrumbBar.style.backgroundColor = ToolbarBackground;
            _breadcrumbBar.style.borderBottomWidth = 1f;
            _breadcrumbBar.style.borderBottomColor = BorderColor;
            _rightPane.Add(_breadcrumbBar);

            var listArea = new VisualElement { name = "utkp-project-browser-list-area" };
            listArea.style.flexGrow = 1f;
            listArea.style.flexShrink = 1f;
            listArea.style.position = Position.Relative;
            _rightPane.Add(listArea);

            _assetScroll = new ScrollView(ScrollViewMode.Vertical);
            _assetScroll.style.flexGrow = 1f;
            _listContent = new VisualElement { name = "utkp-project-browser-list-rows" };
            _assetScroll.Add(_listContent);
            listArea.Add(_assetScroll);

            _emptyLabel = new Label("This folder is empty");
            _emptyLabel.style.position = Position.Absolute;
            _emptyLabel.style.left = 0f;
            _emptyLabel.style.right = 0f;
            _emptyLabel.style.top = 12f;
            _emptyLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _emptyLabel.style.color = MutedTextColor;
            _emptyLabel.style.display = DisplayStyle.None;
            listArea.Add(_emptyLabel);

            _callbackOverlay = new IMGUIContainer(DrawExtensionCallbacks)
            {
                name = "utkp-project-browser-callbacks", pickingMode = PickingMode.Ignore
            };
            _callbackOverlay.style.position = Position.Absolute;
            _callbackOverlay.style.left = 0f;
            _callbackOverlay.style.top = 0f;
            _callbackOverlay.style.right = 0f;
            _callbackOverlay.style.bottom = 0f;
            listArea.Add(_callbackOverlay);

            _assetScroll.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                ShowCurrentFolderContextMenu(evt.mousePosition);
            });

            var bottomBar = new VisualElement { name = "utkp-project-browser-bottom-bar" };
            bottomBar.style.height = BottomBarHeight;
            bottomBar.style.flexShrink = 0f;
            bottomBar.style.flexDirection = FlexDirection.Row;
            bottomBar.style.alignItems = Align.Center;
            bottomBar.style.paddingLeft = 4f;
            bottomBar.style.paddingRight = 4f;
            bottomBar.style.backgroundColor = ToolbarBackground;
            bottomBar.style.borderTopWidth = 1f;
            bottomBar.style.borderTopColor = BorderColor;
            _rightPane.Add(bottomBar);

            _bottomPathIcon = new Image();
            _bottomPathIcon.style.width = 16f;
            _bottomPathIcon.style.height = 16f;
            _bottomPathIcon.style.marginRight = 4f;
            _bottomPathIcon.scaleMode = ScaleMode.ScaleToFit;
            bottomBar.Add(_bottomPathIcon);

            _bottomPathLabel = new Label();
            _bottomPathLabel.style.flexGrow = 1f;
            _bottomPathLabel.style.flexShrink = 1f;
            _bottomPathLabel.style.color = TextColor;
            _bottomPathLabel.style.fontSize = 11f;
            bottomBar.Add(_bottomPathLabel);

            _iconSizeSlider = new Slider(16f, 64f) { value = 16f };
            _iconSizeSlider.style.width = 55f;
            _iconSizeSlider.style.height = 16f;
            _iconSizeSlider.style.marginLeft = 4f;
            _iconSizeSlider.style.marginRight = 0f;
            _iconSizeSlider.tooltip = "Icon size";
            _iconSizeSlider.RegisterValueChangedCallback(evt =>
            {
                _iconSize = Mathf.Round(evt.newValue);
                RefreshAssets();
            });
            bottomBar.Add(_iconSizeSlider);

            window.rootVisualElement.Insert(0, _overlay);
            _overlay.RegisterCallback<DetachFromPanelEvent>(OnDetachedFromPanel);
            _overlay.RegisterCallback<PointerMoveEvent>(UpdateDrag);
            _overlay.RegisterCallback<PointerUpEvent>(OnOverlayPointerUp);
            _overlay.RegisterCallback<PointerCancelEvent>(OnOverlayPointerCancel);
            EditorApplication.projectChanged += OnProjectChanged;
            Selection.selectionChanged += OnSelectionChanged;

            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
        }

        internal static bool EnsureAttached(EditorWindow window)
        {
            if (Views.TryGetValue(window, out var existing) && existing._overlay.panel != null) return true;

            try
            {
                var view = new ProjectBrowserRewriteView(window);
                Views[window] = view;
                return true;
            }
            catch (Exception exception)
            {
                window.rootVisualElement.Q("utkp-project-browser-rewrite")?.RemoveFromHierarchy();
                Debug.LogWarning(
                    "UI Toolkit Patches: Project Browser rewrite could not start; using the native Project window. " +
                    exception);
                return false;
            }
        }

        internal static void DisposeAll()
        {
            if (Views.Count == 0) return;
            var views = new List<ProjectBrowserRewriteView>(Views.Values);
            Views.Clear();
            foreach (var view in views)
                view.Dispose();
        }

        private static PropertyGetter<int>? CreateHiddenPackagesCountGetter()
        {
            if (PackageManagerUtilityType == null) return null;
            try
            {
                return ReflectionWrapper.GetPropertyGetter<int>(PackageManagerUtilityType, "HiddenPackagesCount");
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsInVisiblePackage(string path)
        {
            if (PackageManagerUtilityType == null) return true;
            try
            {
                if (Reflect.For(PackageManagerUtilityType).Method("IsPathInVisiblePackage", path)
                    .TryInvoke<bool>(out var visible)) return visible;
                return true;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static ImportLogCountsDelegate? CreateImportLogCounts()
        {
            return ReflectionWrapper.TryGetDelegate<ImportLogCountsDelegate>(typeof(AssetImporter),
                "GetImportLogEntriesCount");
        }

        private void OnDetachedFromPanel(DetachFromPanelEvent evt)
        {
            if (_disposed) return;
            _disposed = true;
            EditorApplication.projectChanged -= OnProjectChanged;
            Selection.selectionChanged -= OnSelectionChanged;
            if (Views.TryGetValue(_window, out var view) && ReferenceEquals(view, this)) Views.Remove(_window);
            _rows.Clear();
        }

        private void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _searchSchedule?.Pause();
            _searchSchedule = null;
            _previewSchedule?.Pause();
            _previewSchedule = null;
            if (_refreshQueued)
            {
                _refreshQueued = false;
                EditorApplication.delayCall -= DeferredRefresh;
            }

            EditorApplication.projectChanged -= OnProjectChanged;
            Selection.selectionChanged -= OnSelectionChanged;
            if (Views.TryGetValue(_window, out var view) && ReferenceEquals(view, this)) Views.Remove(_window);
            ClearDragState();
            try
            {
                _overlay.RemoveFromHierarchy();
            }
            catch (Exception)
            {
                // The window can already be closing; nothing else to detach.
            }

            _rows.Clear();
            _folderIds.Clear();
            _listContent.Clear();
            _subFolders.Clear();
            _folderIcons.Clear();
        }

        private string ResolveInitialFolder()
        {
            string? path = null;
            try
            {
                if (Reflect.For(_window).Method("GetActiveFolderPath").TryInvoke<string>(out var activePath))
                    path = activePath;
            }
            catch (Exception)
            {
                // Fall back to Assets below.
            }

            if (string.IsNullOrEmpty(path) || !Directory.Exists(ToAbsolutePath(path!))) path = "Assets";
            return path!.Replace('\\', '/').TrimEnd('/');
        }

        private void OnProjectChanged()
        {
            if (_disposed || _refreshQueued) return;
            _refreshQueued = true;
            EditorApplication.delayCall += DeferredRefresh;
        }

        private void DeferredRefresh()
        {
            _refreshQueued = false;
            if (_disposed) return;
            _subFolders.Clear();
            _folderIcons.Clear();
            if (!Directory.Exists(ToAbsolutePath(_currentFolder))) _currentFolder = "Assets";

            RefreshTree();
            RefreshAssets();
        }

        private void SpreadRefresh()
        {
            _subFolders.Clear();
            _folderIcons.Clear();
            RefreshTree();
            RefreshAssets();
        }

        private void ScheduleSearch()
        {
            if (_disposed) return;
            _searchSchedule?.Pause();
            _searchSchedule = _overlay.schedule.Execute(RefreshAssets).StartingIn(180);
        }

        private bool IsSearching =>
            !string.IsNullOrWhiteSpace(_searchText) || _typeFilter.Length != 0 ||
            _labelFilter.Length != 0 || _logFilter.Length != 0;

        private void SelectFolder(string folder, bool fromTree = false)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (!Directory.Exists(ToAbsolutePath(folder))) return;

            if (IsSearching) ClearSearchFields();
            _currentFolder = folder;
            _selectedPath = string.Empty;
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder);
            if (folderObject != null) Selection.activeObject = folderObject;
            if (!fromTree) SyncTreeSelection(folder);
            RefreshAssets();
        }

        private void ClearSearchFields()
        {
            _searchField.SetValueWithoutNotify(string.Empty);
            _searchText = string.Empty;
            _typeFilter = string.Empty;
            _labelFilter = string.Empty;
            _logFilter = string.Empty;
            _searchScope = SearchScope.All;
        }

        private void RefreshTree()
        {
            if (_disposed) return;
            _folderIds.Clear();
            _nextFolderId = 1;
            _favoritesRootId = 0;
            var roots = new List<TreeViewItemData<FolderNode>>();

            var favoriteChildren = new List<TreeViewItemData<FolderNode>>();
            var nativeFavorites = LoadNativeFavoriteItems();
            if (nativeFavorites != null) AddNativeFavoriteNodes(nativeFavorites, favoriteChildren, 0);
            foreach (var saved in _savedSearches)
            {
                var savedId = _nextFolderId++;
                favoriteChildren.Add(new TreeViewItemData<FolderNode>(savedId, new FolderNode
                {
                    Path = "saved:" + savedId,
                    IsSaved = true,
                    Saved = saved
                }));
            }
            foreach (var favorite in _favoritePaths)
            {
                var favoriteNodeId = _nextFolderId++;
                favoriteChildren.Add(new TreeViewItemData<FolderNode>(favoriteNodeId, new FolderNode
                {
                    Path = "favorite-path:" + favoriteNodeId,
                    IsPathFavorite = true,
                    FavoritePath = favorite.path,
                    FavoriteIsFolder = favorite.isFolder
                }));
            }

            var favoritesId = _nextFolderId++;
            _favoritesRootId = favoritesId;
            roots.Add(new TreeViewItemData<FolderNode>(favoritesId, new FolderNode
            {
                Path = "favorites",
                IsFavoritesRoot = true
            }, favoriteChildren));

            roots.Add(BuildFolderNode("Assets"));
            if (Directory.Exists(ToAbsolutePath("Packages"))) roots.Add(BuildFolderNode("Packages"));

            _folderTree.SetRootItems(roots);
            if (_favoritesRootId > 0) _folderTree.ExpandItem(_favoritesRootId, false);
            SyncTreeSelection(_currentFolder);
            _treeCallbackOverlay?.MarkDirtyRepaint();
        }

        private static IEnumerable? GetNativeFavoriteChildren(object item)
        {
            try
            {
                if (Reflect.For(item).Property("children").TryGet<IEnumerable>(out var children))
                    return children;
            }
            catch (Exception)
            {
                // Treat a malformed saved-filter node as a leaf.
            }
            return null;
        }

        private static IEnumerable? LoadNativeFavoriteItems()
        {
            if (SavedSearchFiltersType == null) return null;
            try
            {
                if (Reflect.For(SavedSearchFiltersType).Method("ConvertToTreeView").TryInvoke(out var root) &&
                    root != null)
                    return GetNativeFavoriteChildren(root);
            }
            catch (Exception)
            {
                // Fall back to no native favorites.
            }
            return null;
        }

        private static string GetNativeFavoriteQuery(int favoriteId)
        {
            if (SavedSearchFiltersType == null || favoriteId == 0) return string.Empty;
            try
            {
                if (!Reflect.For(SavedSearchFiltersType).Method("GetFilter", favoriteId).TryInvoke(out var filter) ||
                    filter == null) return string.Empty;
                if (Reflect.For(filter).Method("FilterToSearchFieldString").TryInvoke<string>(out var query) &&
                    !string.IsNullOrEmpty(query)) return query;
            }
            catch (Exception)
            {
                // An unreadable native filter just opens an empty query.
            }
            return string.Empty;
        }

        private void AddNativeFavoriteNodes(IEnumerable items, List<TreeViewItemData<FolderNode>> target, int depth)
        {
            if (depth > 4) return;
            foreach (var item in items)
            {
                if (item == null) continue;
                var displayName = string.Empty;
                var favoriteId = 0;
                try
                {
                    if (Reflect.For(item).Property("displayName").TryGet<string>(out var name) && name != null)
                        displayName = name;
                    if (Reflect.For(item).Property("id").TryGet<int>(out var id))
                        favoriteId = id;
                }
                catch (Exception)
                {
                    // Skip malformed nodes.
                }

                if (string.IsNullOrEmpty(displayName)) continue;
                var query = GetNativeFavoriteQuery(favoriteId);
                var nodeId = _nextFolderId++;
                var children = new List<TreeViewItemData<FolderNode>>();
                var nativeChildren = GetNativeFavoriteChildren(item);
                if (nativeChildren != null) AddNativeFavoriteNodes(nativeChildren, children, depth + 1);
                target.Add(new TreeViewItemData<FolderNode>(nodeId, new FolderNode
                {
                    Path = "favorite:" + favoriteId,
                    IsSaved = true,
                    FavoriteId = favoriteId,
                    Saved = new SavedSearchState
                    {
                        name = displayName,
                        query = query,
                        favoriteId = favoriteId
                    }
                }, children));
            }
        }

        private TreeViewItemData<FolderNode> BuildFolderNode(string folder)
        {
            var id = _nextFolderId++;
            _folderIds[folder] = id;
            var children = new List<TreeViewItemData<FolderNode>>();
            foreach (var child in GetSubFolders(folder))
                children.Add(BuildFolderNode(child));
            return new TreeViewItemData<FolderNode>(id, new FolderNode { Path = folder }, children);
        }

        private void SyncTreeSelection(string folder)
        {
            if (!_folderIds.TryGetValue(folder, out var id)) return;
            _syncingTreeSelection = true;
            try
            {
                var path = folder;
                var ancestors = new List<string>();
                while (!string.IsNullOrEmpty(path))
                {
                    ancestors.Add(path);
                    var slash = path.LastIndexOf('/');
                    if (slash <= 0) break;
                    path = path.Substring(0, slash);
                }

                for (var index = ancestors.Count - 1; index >= 0; index--)
                {
                    if (_folderIds.TryGetValue(ancestors[index], out var ancestorId))
                        _folderTree.ExpandItem(ancestorId, false);
                }

                _folderTree.SetSelectionByIdWithoutNotify(new[] { id });
            }
            finally
            {
                _syncingTreeSelection = false;
            }
        }

        private VisualElement MakeTreeItem()
        {
            var row = new VisualElement();
            _treeItemRows.Add(row);
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.flexGrow = 1f;
            row.style.height = 16f;
            var icon = new Image();
            StyleIcon(icon, 16f);
            row.Add(icon);
            var label = new Label();
            label.style.color = TextColor;
            label.style.fontSize = 12f;
            row.Add(label);

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0 || evt.clickCount < 2) return;
                if (row.userData is FolderNode node)
                {
                    if (node.IsPathFavorite) OpenFavoritePath(node);
                    else if (node.IsSaved && node.Saved != null) ApplySavedSearch(node.Saved);
                    else if (!node.IsFavoritesRoot) SelectFolder(node.Path, true);
                }
            });
            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (row.userData is FolderNode node && !node.IsSaved && !node.IsFavoritesRoot)
                    BeginDragCandidate(node.Path, true, evt.position);
            });
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                if (row.userData is FolderNode node) ShowTreeContextMenu(row, node, evt.mousePosition);
            });
            return row;
        }

        private void BindTreeItem(VisualElement element, int index)
        {
            var node = _folderTree.GetItemDataForIndex<FolderNode>(index);
            element.userData = node;
            var icon = element.ElementAt(0) as Image;
            var label = element.ElementAt(1) as Label;
            if (icon == null || label == null) return;
            element.tooltip = node.Path;
            if (node.IsFavoritesRoot)
            {
                icon.image = EditorGUIUtility.IconContent("Favorite").image;
                label.text = "Favorites";
            }
            else if (node.IsPathFavorite)
            {
                icon.image = node.FavoriteIsFolder
                    ? GetFolderIcon(node.FavoritePath)
                    : GetFileIcon(node.FavoritePath, LoadAssetObject(node.FavoritePath, false));
                var favoriteName = Path.GetFileName(node.FavoritePath);
                label.text = string.IsNullOrEmpty(favoriteName) ? node.FavoritePath : favoriteName;
            }
            else if (node.IsSaved && node.Saved != null)
            {
                icon.image = EditorGUIUtility.IconContent("Search Icon").image;
                label.text = node.Saved.name;
            }
            else
            {
                icon.image = GetFolderIcon(node.Path);
                var name = Path.GetFileName(node.Path);
                label.text = string.IsNullOrEmpty(name) ? node.Path : name;
            }
        }

        private void OnTreeSelectedIndicesChanged(IEnumerable<int> indices)
        {
            if (_syncingTreeSelection || _disposed) return;
            var index = indices.DefaultIfEmpty(-1).First();
            if (index < 0) return;
            var node = _folderTree.GetItemDataForIndex<FolderNode>(index);
            if (node == null || node.IsFavoritesRoot) return;
            if (node.IsPathFavorite) OpenFavoritePath(node);
            else if (node.IsSaved && node.Saved != null) ApplySavedSearch(node.Saved);
            else SelectFolder(node.Path, true);
        }

        private void ShowTreeContextMenu(VisualElement row, FolderNode node, Vector2 position)
        {
            if (node.IsFavoritesRoot) return;
            if (node.IsPathFavorite)
            {
                var pathMenu = new GenericMenu();
                pathMenu.AddItem(new GUIContent("Delete"), false, () =>
                {
                    _favoritePaths.RemoveAll(item =>
                        string.Equals(item.path, node.FavoritePath, StringComparison.OrdinalIgnoreCase));
                    PersistFavoritePaths();
                    RefreshTree();
                });
                pathMenu.ShowAsContext();
                return;
            }
            if (node.IsSaved && node.Saved != null)
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("Delete"), false, () =>
                {
                    if (node.FavoriteId != 0 && SavedSearchFiltersType != null)
                    {
                        try
                        {
                            Reflect.For(SavedSearchFiltersType).Method("RemoveSavedFilter", node.FavoriteId)
                                .TryInvoke(out _);
                        }
                        catch (Exception)
                        {
                            // Ignore malformed native filters.
                        }
                    }
                    else
                    {
                        _savedSearches.Remove(node.Saved);
                        PersistSavedSearches();
                    }
                    RefreshTree();
                });
                menu.ShowAsContext();
                return;
            }

            _selectedPath = string.Empty;
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(node.Path);
            if (folderObject != null) Selection.activeObject = folderObject;
            ShowAssetsMenu(position);
        }

        [MenuItem("Assets/Add to Favorites", true)]
        private static bool ValidateAddSelectionToFavorites()
        {
            return Selection.assetGUIDs != null && Selection.assetGUIDs.Length > 0;
        }

        [MenuItem("Assets/Add to Favorites", false, 1400)]
        private static void AddSelectionToFavorites()
        {
            var paths = new List<FavoritePathState>();
            foreach (var guid in Selection.assetGUIDs)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                if (!AssetDatabase.IsValidFolder(path) && !File.Exists(ToAbsolutePath(path))) continue;
                paths.Add(new FavoritePathState { path = path, isFolder = AssetDatabase.IsValidFolder(path) });
            }
            if (paths.Count == 0) return;

            var key = FavoritePathsPrefsKey;
            var existing = LoadFavoritePathsFromPrefs();
            foreach (var path in paths)
            {
                if (existing.Exists(item =>
                        string.Equals(item.path, path.path, StringComparison.OrdinalIgnoreCase))) continue;
                existing.Add(path);
            }
            EditorPrefs.SetString(key, JsonUtility.ToJson(new FavoritePathCollection { items = existing.ToArray() }));
            foreach (var view in Views.Values)
                view.ReloadFavoritePaths();
        }

        private static string FavoritePathsPrefsKey =>
            SavedSearchPrefsPrefix + "favorites." + ProjectRoot.GetHashCode();

        private static List<FavoritePathState> LoadFavoritePathsFromPrefs()
        {
            try
            {
                var json = EditorPrefs.GetString(FavoritePathsPrefsKey, string.Empty);
                if (string.IsNullOrEmpty(json)) return new List<FavoritePathState>();
                var collection = JsonUtility.FromJson<FavoritePathCollection>(json);
                return collection?.items != null
                    ? new List<FavoritePathState>(collection.items)
                    : new List<FavoritePathState>();
            }
            catch (Exception)
            {
                return new List<FavoritePathState>();
            }
        }

        private void LoadFavoritePaths()
        {
            _favoritePaths.Clear();
            _favoritePaths.AddRange(LoadFavoritePathsFromPrefs());
        }

        private void ReloadFavoritePaths()
        {
            if (_disposed) return;
            LoadFavoritePaths();
            RefreshTree();
        }

        private void PersistFavoritePaths()
        {
            try
            {
                EditorPrefs.SetString(FavoritePathsPrefsKey,
                    JsonUtility.ToJson(new FavoritePathCollection { items = _favoritePaths.ToArray() }));
            }
            catch (Exception)
            {
                // Best effort persistence.
            }
        }

        private void OpenFavoritePath(FolderNode node)
        {
            if (string.IsNullOrEmpty(node.FavoritePath)) return;
            if (IsSearching) ClearSearchFields();
            if (node.FavoriteIsFolder)
            {
                _currentFolder = node.FavoritePath.TrimEnd('/');
                _selectedPath = string.Empty;
                var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_currentFolder);
                if (folderObject != null) Selection.activeObject = folderObject;
            }
            else
            {
                _currentFolder = Path.GetDirectoryName(node.FavoritePath)?.Replace('\\', '/') ?? "Assets";
                _selectedPath = node.FavoritePath;
                var asset = AssetDatabase.LoadMainAssetAtPath(node.FavoritePath);
                if (asset != null) Selection.activeObject = asset;
            }
            UpdateToolbarStates();
            RefreshAssets();
        }

        private void ApplySavedSearch(SavedSearchState saved)
        {
            _searchField.SetValueWithoutNotify(saved.query ?? string.Empty);
            _searchText = saved.query ?? string.Empty;
            _typeFilter = saved.type ?? string.Empty;
            _labelFilter = saved.label ?? string.Empty;
            _logFilter = saved.log ?? string.Empty;
            _searchScope = SearchScope.All;
            UpdateToolbarStates();
            RefreshAssets();
        }

        private void RefreshAssets()
        {
            if (_disposed) return;
            _previewSchedule?.Pause();
            _previewSchedule = null;
            _listContent.Clear();
            _rows.Clear();

            var filter = _searchText.Trim();
            var entries = IsSearching
                ? CollectSearchEntries(filter)
                : CollectFolderEntries(filter);
            entries.Sort((left, right) =>
            {
                if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;
                var byName = string.Compare(Path.GetFileName(left.Path), Path.GetFileName(right.Path),
                    StringComparison.OrdinalIgnoreCase);
                return byName != 0
                    ? byName
                    : string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
            });

            var gridMode = _iconSize > 16f;
            _listContent.style.flexDirection = gridMode ? FlexDirection.Row : FlexDirection.Column;
            _listContent.style.flexWrap = gridMode ? Wrap.Wrap : Wrap.NoWrap;
            var rowIndex = 0;
            foreach (var entry in entries)
                AddAssetRow(entry.Path, entry.IsFolder, rowIndex++);

            _emptyLabel.style.display = entries.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshBreadcrumbs();
            UpdateBottomBar();
            UpdateToolbarStates();
            _callbackOverlay.MarkDirtyRepaint();
            if (_rows.Any(entry => entry.PreviewPending))
                _previewSchedule = _overlay.schedule.Execute(RefreshGridPreviews).Every(120);
        }

        private List<(string Path, bool IsFolder)> CollectFolderEntries(string filter)
        {
            var entries = new List<(string Path, bool IsFolder)>();
            foreach (var folder in GetSubFolders(_currentFolder))
            {
                if (filter.Length == 0 ||
                    Path.GetFileName(folder).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    entries.Add((folder, true));
            }

            foreach (var file in GetFiles(_currentFolder))
            {
                if (filter.Length == 0 ||
                    Path.GetFileName(file).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    entries.Add((file, false));
            }

            return entries;
        }

        private List<(string Path, bool IsFolder)> CollectSearchEntries(string filter)
        {
            var queryParts = new List<string>();
            if (filter.Length != 0) queryParts.Add(filter);
            if (_typeFilter.Length != 0) queryParts.Add("t:" + _typeFilter);
            if (_labelFilter.Length != 0) queryParts.Add("l:" + _labelFilter);
            var query = string.Join(" ", queryParts);

            if (query.Length == 0)
            {
                // Log-only filter: filter the current folder directly.
                return CollectFolderEntries(string.Empty).FindAll(entry => MatchesLogFilter(entry.Path));
            }

            var entries = new List<(string Path, bool IsFolder)>();
            string[] guids;
            try
            {
                switch (_searchScope)
                {
                    case SearchScope.Packages:
                        guids = AssetDatabase.FindAssets(query, new[] { "Packages" });
                        break;
                    case SearchScope.Assets:
                        guids = AssetDatabase.FindAssets(query, new[] { "Assets" });
                        break;
                    case SearchScope.SelectedFolder:
                        guids = AssetDatabase.FindAssets(query, new[] { _currentFolder });
                        break;
                    default:
                        guids = AssetDatabase.FindAssets(query);
                        break;
                }
            }
            catch (Exception)
            {
                return entries;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var limit = 1200;
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;
                var isFolder = AssetDatabase.IsValidFolder(path);
                if (isFolder && !Directory.Exists(ToAbsolutePath(path))) continue;
                if (_skipHiddenPackages && path.StartsWith("Packages/", StringComparison.Ordinal) &&
                    !IsInVisiblePackage(path)) continue;
                if (_labelFilter.Length != 0 && !MatchesLabelFilter(path, isFolder)) continue;
                if (_logFilter.Length != 0 && !MatchesLogFilter(path)) continue;
                entries.Add((path, isFolder));
                if (entries.Count >= limit) break;
            }

            return entries;
        }

        private bool MatchesLabelFilter(string path, bool isFolder)
        {
            var asset = LoadAssetObject(path, isFolder);
            if (asset == null) return false;
            return AssetDatabase.GetLabels(asset).Contains(_labelFilter, StringComparer.OrdinalIgnoreCase);
        }

        private bool MatchesLogFilter(string path)
        {
            if (_logFilter.Length == 0 || ImportLogCounts == null) return true;
            if (AssetDatabase.IsValidFolder(path)) return false;
            try
            {
                var guid = AssetDatabase.GUIDFromAssetPath(path);
                if (ImportLogCounts(guid, out var errors, out var warnings))
                    return _logFilter == "Errors" ? errors > 0 : warnings > 0;
            }
            catch (Exception)
            {
                // Treat unreadable import logs as non-matching.
            }

            return false;
        }

        private void RefreshBreadcrumbs()
        {
            _breadcrumbBar.Clear();
            if (IsSearching)
            {
                var searchLabel = new Label("Search:") { pickingMode = PickingMode.Ignore };
                searchLabel.style.color = TextColor;
                searchLabel.style.fontSize = 12f;
                searchLabel.style.marginRight = 6f;
                _breadcrumbBar.Add(searchLabel);
                AddSearchScopeButton(SearchScope.All, "All");
                AddSearchScopeButton(SearchScope.Packages, "In Packages");
                AddSearchScopeButton(SearchScope.Assets, "In Assets");
                AddSearchScopeButton(SearchScope.SelectedFolder, "Selected folder");
                return;
            }

            var segments = _currentFolder.Split('/');
            var accumulated = string.Empty;
            for (var index = 0; index < segments.Length; index++)
            {
                if (index > 0)
                {
                    var separator = new Label(">");
                    separator.style.color = MutedTextColor;
                    separator.style.fontSize = 12f;
                    separator.style.marginLeft = 4f;
                    separator.style.marginRight = 4f;
                    _breadcrumbBar.Add(separator);
                }

                accumulated = index == 0 ? segments[index] : accumulated + "/" + segments[index];
                var captured = accumulated;
                var segmentButton = new Button(() => SelectFolder(captured)) { text = segments[index] };
                segmentButton.userData = new DropTarget { Path = captured, IsFolder = true };
                segmentButton.style.backgroundColor = Transparent;
                segmentButton.style.borderLeftWidth = 0f;
                segmentButton.style.borderRightWidth = 0f;
                segmentButton.style.borderTopWidth = 0f;
                segmentButton.style.borderBottomWidth = 0f;
                segmentButton.style.paddingLeft = 2f;
                segmentButton.style.paddingRight = 2f;
                segmentButton.style.marginLeft = 0f;
                segmentButton.style.marginRight = 0f;
                segmentButton.style.color = TextColor;
                segmentButton.style.fontSize = 12f;
                if (index == segments.Length - 1)
                    segmentButton.style.unityFontStyleAndWeight = FontStyle.Bold;
                _breadcrumbBar.Add(segmentButton);
            }
        }

        private void ClearSearch()
        {
            ClearSearchFields();
            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
        }

        private void AddSearchScopeButton(SearchScope scope, string text)
        {
            var active = _searchScope == scope;
            var button = new Button(() =>
            {
                _searchScope = scope;
                RefreshBreadcrumbs();
                RefreshAssets();
            })
            {
                text = text
            };
            button.style.height = 18f;
            button.style.marginLeft = 2f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 6f;
            button.style.paddingRight = 6f;
            button.style.paddingTop = 0f;
            button.style.paddingBottom = 0f;
            button.style.borderLeftWidth = 0f;
            button.style.borderRightWidth = 0f;
            button.style.borderTopWidth = 0f;
            button.style.borderBottomWidth = 0f;
            button.style.backgroundColor = active ? ActiveButtonColor : Transparent;
            button.style.color = active ? Color.white : TextColor;
            button.style.fontSize = 11f;
            _breadcrumbBar.Add(button);
        }

        private void ToggleHiddenPackages()
        {
            _skipHiddenPackages = !_skipHiddenPackages;
            _subFolders.Clear();
            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
        }

        private void UpdateBottomBar()
        {
            var path = string.IsNullOrEmpty(_selectedPath) ? _currentFolder : _selectedPath;
            _bottomPathLabel.text = path;
            _bottomPathLabel.tooltip = path;
            var isFolder = AssetDatabase.IsValidFolder(path);
            _bottomPathIcon.image = isFolder
                ? GetFolderIcon(path)
                : GetFileIcon(path, LoadAssetObject(path, false));
        }

        private void UpdateToolbarStates()
        {
            SetActive(_typeButton, _typeFilter.Length != 0);
            SetActive(_labelButton, _labelFilter.Length != 0);
            SetActive(_logButton, _logFilter.Length != 0);
            SetActive(_hiddenPackagesButton, _skipHiddenPackages);
            _saveSearchButton.SetEnabled(IsSearching);
            _searchClearButton.style.display =
                string.IsNullOrEmpty(_searchField.value) ? DisplayStyle.None : DisplayStyle.Flex;
            var count = HiddenPackagesCount != null ? HiddenPackagesCount() : 0;
            _hiddenPackagesLabel.text = count.ToString();
        }

        private void AddAssetRow(string path, bool isFolder, int rowIndex)
        {
            var asset = LoadAssetObject(path, isFolder);
            var instanceId = asset != null ? asset.GetInstanceID() : 0;
            var guid = AssetDatabase.AssetPathToGUID(path);
            var icon = isFolder ? GetFolderIcon(path) : GetFileIcon(path, asset);
            var gridMode = _iconSize > 16f;
            var row = new VisualElement { tooltip = path };
            row.style.alignItems = gridMode ? Align.Center : Align.Center;
            row.userData = new DropTarget { Path = path, IsFolder = isFolder };
            row.style.backgroundColor = string.Equals(path, _selectedPath, StringComparison.Ordinal)
                ? SelectedColor
                : rowIndex % 2 == 0 ? RowEvenColor : RowOddColor;
            if (gridMode)
            {
                var cellWidth = Mathf.Max(76f, _iconSize + 44f);
                row.style.width = cellWidth;
                row.style.height = _iconSize + 30f;
                row.style.flexShrink = 0f;
                row.style.flexDirection = FlexDirection.Column;
                row.style.alignItems = Align.Center;
                row.style.paddingTop = 4f;
                row.style.paddingLeft = 2f;
                row.style.paddingRight = 2f;
            }
            else
            {
                row.style.height = RowMinHeight;
                row.style.flexDirection = FlexDirection.Row;
                row.style.paddingLeft = 4f;
            }

            var image = new Image { image = icon };
            StyleIcon(image, _iconSize);
            if (gridMode)
            {
                image.style.marginRight = 0f;
                image.style.marginBottom = 2f;
            }
            row.Add(image);

            var previewPending = false;
            if (gridMode && !isFolder && asset != null)
            {
                var preview = AssetPreview.GetAssetPreview(asset);
                if (preview != null) image.image = preview;
                else previewPending = true;
            }

            var label = new Label(Path.GetFileName(path));
            label.style.color = TextColor;
            label.style.fontSize = gridMode ? 11f : 12f;
            if (gridMode)
            {
                label.style.unityTextAlign = TextAnchor.MiddleCenter;
                label.style.maxWidth = Mathf.Max(72f, _iconSize + 40f);
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.style.overflow = Overflow.Hidden;
                label.style.textOverflow = TextOverflow.Ellipsis;
            }
            row.Add(label);

            if (IsSearching && !gridMode)
            {
                var parentPath = isFolder ? path.Substring(0, Mathf.Max(0, path.LastIndexOf('/'))) : Path.GetDirectoryName(path)?.Replace('\\', '/') ?? string.Empty;
                if (!string.IsNullOrEmpty(parentPath))
                {
                    var location = new Label("   " + parentPath);
                    location.style.color = MutedTextColor;
                    location.style.fontSize = 11f;
                    row.Add(location);
                }
            }

            var capturedPath = path;
            var capturedFolder = isFolder;
            var capturedAsset = asset;
            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                BeginDragCandidate(capturedPath, capturedFolder, evt.position);
            });
            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _selectedPath = capturedPath;
                if (capturedAsset != null) Selection.activeObject = capturedAsset;
                UpdateRowSelection();
                UpdateBottomBar();
                if (evt.clickCount >= 2)
                {
                    if (capturedFolder) SelectFolder(capturedPath);
                    else if (capturedAsset != null) AssetDatabase.OpenAsset(capturedAsset);
                }
            });
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                _selectedPath = capturedPath;
                if (capturedAsset != null) Selection.activeObject = capturedAsset;
                UpdateRowSelection();
                UpdateBottomBar();
                ShowAssetsMenu(evt.mousePosition);
            });

            _listContent.Add(row);
            _rows.Add(new RowData
            {
                Row = row,
                Image = image,
                Path = path,
                Guid = guid,
                InstanceId = instanceId,
                RowIndex = rowIndex,
                PreviewAsset = gridMode && !isFolder ? asset : null,
                PreviewPending = previewPending
            });
        }

        private void UpdateRowSelection()
        {
            foreach (var entry in _rows)
            {
                if (entry.Row == null) continue;
                entry.Row.style.backgroundColor =
                    string.Equals(entry.Path, _selectedPath, StringComparison.Ordinal)
                        ? SelectedColor
                        : entry.RowIndex % 2 == 0 ? RowEvenColor : RowOddColor;
            }
        }

        private void ShowAssetsMenu(Vector2 position)
        {
            EditorUtility.DisplayPopupMenu(new Rect(position.x, position.y, 0f, 0f), "Assets/", null);
        }

        private void ShowCurrentFolderContextMenu(Vector2 position)
        {
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_currentFolder);
            if (folderObject != null) Selection.activeObject = folderObject;
            ShowAssetsMenu(position);
        }

        private void ShowCreateMenu()
        {
            var bounds = _createButton.worldBound;
            EditorUtility.DisplayPopupMenu(new Rect(bounds.x, bounds.y, bounds.width, bounds.height), "Assets/Create", null);
        }

        private void OpenAdvancedSearch()
        {
            if (OpenSearchHelperType != null)
            {
                try
                {
                    if (Reflect.For(OpenSearchHelperType)
                        .Method("OpenSearchInContext", _window, _searchField.value ?? string.Empty, "jumpButton")
                        .TryInvoke(out _))
                    {
                        _window.Repaint();
                        return;
                    }
                }
                catch (Exception)
                {
                    // Fall back to the menu item below.
                }
            }

            if (!EditorApplication.ExecuteMenuItem("Edit/Search All..."))
                EditorApplication.ExecuteMenuItem("Edit/Search...");
        }

        private void ShowTypeMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("All Types"), _typeFilter.Length == 0, () =>
            {
                _typeFilter = string.Empty;
                UpdateToolbarStates();
                RefreshAssets();
            });
            foreach (var type in AssetTypes)
            {
                var captured = type;
                menu.AddItem(new GUIContent(type), _typeFilter == type, () =>
                {
                    _typeFilter = captured;
                    UpdateToolbarStates();
                    RefreshAssets();
                });
            }

            menu.ShowAsContext();
        }

        private void ShowLabelMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("All Labels"), _labelFilter.Length == 0, () =>
            {
                _labelFilter = string.Empty;
                UpdateToolbarStates();
                RefreshAssets();
            });
            Dictionary<string, float> labels;
            try
            {
                labels = GetAllLabelsDelegate != null
                    ? GetAllLabelsDelegate()
                    : new Dictionary<string, float>();
            }
            catch (Exception)
            {
                labels = new Dictionary<string, float>();
            }

            foreach (var label in labels.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase))
            {
                var captured = label;
                menu.AddItem(new GUIContent(label), _labelFilter == label, () =>
                {
                    _labelFilter = captured;
                    UpdateToolbarStates();
                    RefreshAssets();
                });
            }

            menu.ShowAsContext();
        }

        private void ShowLogMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("All Import Logs"), _logFilter.Length == 0, () =>
            {
                _logFilter = string.Empty;
                UpdateToolbarStates();
                RefreshAssets();
            });
            menu.AddItem(new GUIContent("Warnings"), _logFilter == "Warnings", () =>
            {
                _logFilter = "Warnings";
                UpdateToolbarStates();
                RefreshAssets();
            });
            menu.AddItem(new GUIContent("Errors"), _logFilter == "Errors", () =>
            {
                _logFilter = "Errors";
                UpdateToolbarStates();
                RefreshAssets();
            });
            menu.ShowAsContext();
        }

        private void SaveCurrentSearch()
        {
            if (!IsSearching) return;
            var name = string.IsNullOrWhiteSpace(_searchText)
                ? string.Join(" / ", new[] { _typeFilter, _labelFilter, _logFilter }.Where(part => part.Length != 0))
                : _searchText.Trim();
            if (name.Length == 0) name = "Search";
            _savedSearches.Add(new SavedSearchState
            {
                name = name,
                query = _searchText,
                type = _typeFilter,
                label = _labelFilter,
                log = _logFilter
            });
            PersistSavedSearches();
            RefreshTree();
        }

        private void LoadSavedSearches()
        {
            try
            {
                var key = SavedSearchPrefsPrefix + ProjectRoot.GetHashCode();
                var json = EditorPrefs.GetString(key, string.Empty);
                if (string.IsNullOrEmpty(json)) return;
                var collection = JsonUtility.FromJson<SavedSearchCollection>(json);
                if (collection?.items != null) _savedSearches.AddRange(collection.items);
            }
            catch (Exception)
            {
                // Ignore malformed saved-search data.
            }
        }

        private void PersistSavedSearches()
        {
            try
            {
                var key = SavedSearchPrefsPrefix + ProjectRoot.GetHashCode();
                EditorPrefs.SetString(key, JsonUtility.ToJson(new SavedSearchCollection
                {
                    items = _savedSearches.ToArray()
                }));
            }
            catch (Exception)
            {
                // Saving search state is best-effort.
            }
        }

        private sealed class ToolbarButtonState
        {
            public bool Active;
            public bool Hovered;
        }

        private static Button CreateCreateButton(Action onClick)
        {
            var button = CreateIconButton(null, "Create", 34f, onClick);
            var image = new Image
            {
                image = EditorGUIUtility.IconContent("CreateAddNew").image,
                pickingMode = PickingMode.Ignore
            };
            image.style.position = Position.Absolute;
            image.style.left = 5f;
            image.style.top = 2f;
            image.style.width = 16f;
            image.style.height = 16f;
            image.scaleMode = ScaleMode.ScaleToFit;
            button.Add(image);

            var arrow = new Image
            {
                image = EditorGUIUtility.IconContent("Dropdown").image,
                pickingMode = PickingMode.Ignore
            };
            arrow.style.position = Position.Absolute;
            arrow.style.right = 4f;
            arrow.style.top = 5f;
            arrow.style.width = 10f;
            arrow.style.height = 10f;
            arrow.scaleMode = ScaleMode.ScaleToFit;
            button.Add(arrow);
            return button;
        }

        private static Button CreateEmbeddedIconButton(Texture? icon, string tooltip, Action onClick)
        {
            var button = new Button(onClick)
            {
                text = string.Empty,
                tooltip = tooltip
            };
            button.style.width = 22f;
            button.style.height = 20f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;
            button.style.paddingTop = 0f;
            button.style.paddingBottom = 0f;
            button.style.borderLeftWidth = 1f;
            button.style.borderRightWidth = 0f;
            button.style.borderTopWidth = 0f;
            button.style.borderBottomWidth = 0f;
            button.style.borderLeftColor = BorderColor;
            button.style.backgroundColor = Transparent;
            if (icon != null)
            {
                var image = new Image { image = icon, pickingMode = PickingMode.Ignore };
                image.style.position = Position.Absolute;
                image.style.left = 3f;
                image.style.top = 2f;
                image.style.width = 16f;
                image.style.height = 16f;
                image.scaleMode = ScaleMode.ScaleToFit;
                button.Add(image);
            }
            button.RegisterCallback<MouseEnterEvent>(_ => button.style.backgroundColor = ButtonHoverColor);
            button.RegisterCallback<MouseLeaveEvent>(_ => button.style.backgroundColor = Transparent);
            return button;
        }

        private static Button CreateIconButton(Texture? icon, string tooltip, float width, Action onClick)
        {
            var button = new Button(onClick)
            {
                text = string.Empty,
                tooltip = tooltip
            };
            ApplyToolbarButtonVisual(button, width);
            if (icon != null)
            {
                var image = new Image { image = icon, pickingMode = PickingMode.Ignore };
                image.style.position = Position.Absolute;
                image.style.left = (width - 16f) * 0.5f;
                image.style.top = 2f;
                image.style.width = 16f;
                image.style.height = 16f;
                image.scaleMode = ScaleMode.ScaleToFit;
                button.Add(image);
            }
            return button;
        }

        private static void ApplyToolbarButtonVisual(Button button, float width)
        {
            button.style.width = width;
            button.style.height = 20f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;
            button.style.paddingTop = 0f;
            button.style.paddingBottom = 0f;
            button.style.borderLeftWidth = 1f;
            button.style.borderRightWidth = 1f;
            button.style.borderTopWidth = 1f;
            button.style.borderBottomWidth = 1f;
            button.style.borderLeftColor = BorderColor;
            button.style.borderRightColor = BorderColor;
            button.style.borderTopColor = BorderColor;
            button.style.borderBottomColor = BorderColor;
            button.style.backgroundColor = ButtonNormalColor;
            button.userData = new ToolbarButtonState();
            button.RegisterCallback<MouseEnterEvent>(_ =>
            {
                if (button.userData is ToolbarButtonState state)
                {
                    state.Hovered = true;
                    RefreshToolbarButton(button, state);
                }
            });
            button.RegisterCallback<MouseLeaveEvent>(_ =>
            {
                if (button.userData is ToolbarButtonState state)
                {
                    state.Hovered = false;
                    RefreshToolbarButton(button, state);
                }
            });
        }

        private static void RefreshToolbarButton(Button button, ToolbarButtonState state)
        {
            button.style.backgroundColor = state.Active
                ? ActiveButtonColor
                : state.Hovered
                    ? ButtonHoverColor
                    : ButtonNormalColor;
        }

        private static void StyleSmallButton(Button button)
        {
            button.style.width = 16f;
            button.style.height = 16f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;
            button.style.paddingTop = 0f;
            button.style.paddingBottom = 0f;
            button.style.borderLeftWidth = 0f;
            button.style.borderRightWidth = 0f;
            button.style.borderTopWidth = 0f;
            button.style.borderBottomWidth = 0f;
            button.style.backgroundColor = Transparent;
            button.style.color = TextColor;
            button.style.fontSize = 10f;
            button.focusable = false;
        }

        private static void StyleIcon(Image image, float size)
        {
            image.style.width = size;
            image.style.height = size;
            image.style.marginRight = 4f;
            image.scaleMode = ScaleMode.ScaleToFit;
        }

        private static void SetActive(Button button, bool active)
        {
            if (button.userData is ToolbarButtonState state)
            {
                state.Active = active;
                RefreshToolbarButton(button, state);
                return;
            }
            button.style.backgroundColor = active ? ActiveButtonColor : ButtonNormalColor;
        }

        private void OnSelectionChanged()
        {
            if (_disposed) return;
            var active = Selection.activeObject;
            var path = active != null ? AssetDatabase.GetAssetPath(active) : string.Empty;
            if (string.IsNullOrEmpty(path)) return;
            if (string.Equals(_selectedPath, path, StringComparison.Ordinal)) return;
            _selectedPath = path;
            UpdateRowSelection();
            UpdateBottomBar();
        }

        private void BeginDragCandidate(string path, bool isFolder, Vector3 position)
        {
            if (_disposed || string.IsNullOrEmpty(path)) return;
            _dragPointerDown = true;
            _dragging = false;
            _dragCandidatePath = path;
            _dragCandidateIsFolder = isFolder;
            _dragStartPosition = new Vector2(position.x, position.y);
        }

        private void UpdateDrag(PointerMoveEvent evt)
        {
            if (_disposed || !_dragPointerDown || string.IsNullOrEmpty(_dragCandidatePath)) return;
            var position = new Vector2(evt.position.x, evt.position.y);
            if (!_dragging)
            {
                if ((position - _dragStartPosition).sqrMagnitude < 25f) return;
                _dragging = true;
                _dragGhost = new VisualElement
                {
                    pickingMode = PickingMode.Ignore,
                    style =
                    {
                        position = Position.Absolute,
                        height = 20f,
                        paddingLeft = 6f,
                        paddingRight = 6f,
                        backgroundColor = new Color(0.24f, 0.24f, 0.24f, 0.95f),
                        borderLeftWidth = 1f,
                        borderRightWidth = 1f,
                        borderTopWidth = 1f,
                        borderBottomWidth = 1f,
                        borderLeftColor = BorderColor,
                        borderRightColor = BorderColor,
                        borderTopColor = BorderColor,
                        borderBottomColor = BorderColor
                    }
                };
                _dragGhostLabel = new Label(Path.GetFileName(_dragCandidatePath));
                _dragGhostLabel.style.color = TextColor;
                _dragGhostLabel.style.fontSize = 11f;
                _dragGhost.Add(_dragGhostLabel);
                _overlay.Add(_dragGhost);
            }

            var overlayBounds = _overlay.worldBound;
            var localX = position.x - overlayBounds.x;
            var localY = position.y - overlayBounds.y;
            if (_dragGhost != null)
            {
                _dragGhost.style.left = localX + 10f;
                _dragGhost.style.top = localY + 8f;
            }

            var target = FindDropTarget(position);
            if (_dragGhostLabel != null)
            {
                _dragGhostLabel.text = string.IsNullOrEmpty(target)
                    ? Path.GetFileName(_dragCandidatePath)
                    : "Move " + Path.GetFileName(_dragCandidatePath) + " to " + Path.GetFileName(target.TrimEnd('/'));
            }
        }

        private void OnOverlayPointerUp(PointerUpEvent evt)
        {
            if (!_dragPointerDown && !_dragging) return;
            if (_dragging)
            {
                var target = FindDropTarget(new Vector2(evt.position.x, evt.position.y));
                if (!string.IsNullOrEmpty(target))
                    PerformDrop(_dragCandidatePath, target);
            }
            ClearDragState();
        }

        private void OnOverlayPointerCancel(PointerCancelEvent evt)
        {
            ClearDragState();
        }

        private void ClearDragState()
        {
            _dragPointerDown = false;
            _dragging = false;
            _dragCandidatePath = string.Empty;
            _dragCandidateIsFolder = false;
            try
            {
                _dragGhost?.RemoveFromHierarchy();
            }
            catch (Exception)
            {
                // The overlay may already be detached.
            }
            _dragGhost = null;
            _dragGhostLabel = null;
        }

        private string FindDropTarget(Vector2 panelPosition)
        {
            var panel = _overlay.panel;
            if (panel == null) return string.Empty;
            var picked = panel.Pick(panelPosition);
            var current = picked;
            while (current != null && !ReferenceEquals(current, _overlay))
            {
                if (current.userData is DropTarget target && target.IsFolder) return target.Path;
                if (current.userData is FolderNode node && !node.IsSaved && Directory.Exists(ToAbsolutePath(node.Path)))
                    return node.Path;
                current = current.parent;
            }

            return string.Empty;
        }

        private void PerformDrop(string sourcePath, string targetFolder)
        {
            if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(targetFolder)) return;
            targetFolder = targetFolder.Replace('\\', '/').TrimEnd('/');
            if (!Directory.Exists(ToAbsolutePath(targetFolder))) return;
            var sourceName = Path.GetFileName(sourcePath);
            if (string.IsNullOrEmpty(sourceName)) return;
            var destination = targetFolder + "/" + sourceName;
            if (string.Equals(sourcePath, destination, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(ToAbsolutePath(destination)) || Directory.Exists(ToAbsolutePath(destination)))
            {
                Debug.LogWarning("UI Toolkit Patches: destination already exists: " + destination);
                return;
            }

            var error = AssetDatabase.MoveAsset(sourcePath, destination);
            if (!string.IsNullOrEmpty(error)) Debug.LogWarning("UI Toolkit Patches: " + error);
        }

        private void RefreshGridPreviews()
        {
            if (_disposed) return;
            var stillLoading = false;
            foreach (var entry in _rows)
            {
                if (!entry.PreviewPending || entry.PreviewAsset == null || entry.Image == null) continue;
                var preview = AssetPreview.GetAssetPreview(entry.PreviewAsset);
                if (preview != null)
                {
                    entry.Image.image = preview;
                    entry.PreviewPending = false;
                    continue;
                }

                if (AssetPreview.IsLoadingAssetPreview(entry.PreviewAsset.GetInstanceID()))
                {
                    stillLoading = true;
                }
                else
                {
                    entry.PreviewPending = false;
                }
            }

            if (stillLoading) return;
            _previewSchedule?.Pause();
            _previewSchedule = null;
        }

        private void DrawTreeExtensionCallbacks()
        {
            if (_disposed) return;
            var onItem = EditorApplication.projectWindowItemOnGUI;
            var onInstance = EditorApplication.projectWindowItemInstanceOnGUI;
            if (onItem == null && onInstance == null) return;

            var overlayRect = _treeCallbackOverlay.worldBound;
            var viewRect = _folderTree.worldBound;
            if (overlayRect.width <= 0f || overlayRect.height <= 0f) return;

            var entries = new List<(string Guid, int InstanceId, Rect WorldRect)>();
            foreach (var row in _treeItemRows)
            {
                if (row == null || row.panel == null || !(row.userData is FolderNode node)) continue;
                if (node.IsSaved || node.IsFavoritesRoot) continue;
                var worldRect = row.worldBound;
                if (worldRect.yMax < viewRect.yMin || worldRect.yMin > viewRect.yMax) continue;
                var guid = AssetDatabase.AssetPathToGUID(node.Path);
                if (string.IsNullOrEmpty(guid)) continue;
                var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(node.Path);
                var instanceId = folderObject != null ? folderObject.GetInstanceID() : 0;
                entries.Add((guid, instanceId, worldRect));
            }

            entries.Sort((left, right) => left.WorldRect.y.CompareTo(right.WorldRect.y));
            foreach (var entry in entries)
            {
                var localRect = new Rect(entry.WorldRect.x - overlayRect.x, entry.WorldRect.y - overlayRect.y,
                    entry.WorldRect.width, entry.WorldRect.height);
                onItem?.Invoke(entry.Guid, localRect);
                onInstance?.Invoke(entry.InstanceId, localRect);
            }
        }

        private void DrawExtensionCallbacks()
        {
            if (_disposed) return;
            var onItem = EditorApplication.projectWindowItemOnGUI;
            var onInstance = EditorApplication.projectWindowItemInstanceOnGUI;
            if (onItem == null && onInstance == null) return;

            var overlayRect = _callbackOverlay.worldBound;
            var viewRect = _assetScroll.worldBound;
            if (overlayRect.width <= 0f || overlayRect.height <= 0f) return;

            foreach (var entry in _rows)
            {
                var row = entry.Row;
                if (row == null || row.panel == null) continue;
                var rowRect = row.worldBound;
                if (rowRect.yMax < viewRect.yMin || rowRect.yMin > viewRect.yMax) continue;
                var localRect = new Rect(rowRect.x - overlayRect.x, rowRect.y - overlayRect.y, rowRect.width,
                    rowRect.height);
                if (localRect.yMax < 0f || localRect.yMin > overlayRect.height) continue;
                onItem?.Invoke(entry.Guid, localRect);
                onInstance?.Invoke(entry.InstanceId, localRect);
            }
        }

        private static Object? LoadAssetObject(string path, bool isFolder)
        {
            if (isFolder) return AssetDatabase.LoadAssetAtPath<DefaultAsset>(path);
            return AssetDatabase.LoadMainAssetAtPath(path);
        }

        private Texture GetFolderIcon(string folder)
        {
            if (_folderIcons.TryGetValue(folder, out var cached)) return cached;
            Texture? texture = null;
            if (FolderIconStoreType != null)
            {
                var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder);
                if (folderObject != null)
                {
                    try
                    {
                        if (Reflect.For(FolderIconStoreType)
                                .Method("GetIconForInstance", folderObject.GetInstanceID())
                                .TryInvoke<Texture2D>(out var custom) && custom != null)
                            texture = custom;
                    }
                    catch (Exception)
                    {
                        // Use the built-in folder icon below.
                    }
                }
            }

            if (texture == null)
            {
                var isEmpty = GetSubFolders(folder).Count == 0 && GetFiles(folder).Count == 0;
                texture = EditorGUIUtility.IconContent(isEmpty ? "FolderEmpty Icon" : "Folder Icon")?.image;
            }
            if (texture == null) texture = EditorGUIUtility.IconContent("Folder Icon")?.image;
            if (texture == null) texture = EditorGUIUtility.IconContent("DefaultAsset Icon")?.image;
            _folderIcons[folder] = texture!;
            return texture!;
        }

        private static Texture GetFileIcon(string path, Object? asset)
        {
            var icon = AssetDatabase.GetCachedIcon(path);
            if (icon == null && asset != null) icon = AssetPreview.GetMiniThumbnail(asset);
            icon ??= EditorGUIUtility.IconContent("DefaultAsset Icon")?.image;
            return icon!;
        }

        private List<string> GetSubFolders(string folder)
        {
            if (_subFolders.TryGetValue(folder, out var cached)) return cached;
            var folders = new List<string>();
            var absolutePath = ToAbsolutePath(folder);
            try
            {
                if (Directory.Exists(absolutePath))
                {
                    foreach (var directory in Directory.GetDirectories(absolutePath))
                    {
                        var name = Path.GetFileName(directory);
                        if (name.StartsWith(".", StringComparison.Ordinal) ||
                            name.EndsWith("~", StringComparison.Ordinal)) continue;
                        var relativePath = folder + "/" + name;
                        if (!relativePath.StartsWith("Packages/", StringComparison.Ordinal) &&
                            !AssetDatabase.IsValidFolder(relativePath)) continue;
                        if (_skipHiddenPackages && relativePath.StartsWith("Packages/", StringComparison.Ordinal) &&
                            !IsInVisiblePackage(relativePath)) continue;
                        folders.Add(relativePath);
                    }
                }
            }
            catch (Exception)
            {
                // A disappearing or unreadable folder simply has no children.
            }

            folders.Sort(StringComparer.OrdinalIgnoreCase);
            _subFolders[folder] = folders;
            return folders;
        }

        private static List<string> GetFiles(string folder)
        {
            var files = new List<string>();
            try
            {
                var absolutePath = ToAbsolutePath(folder);
                if (!Directory.Exists(absolutePath)) return files;
                foreach (var file in Directory.GetFiles(absolutePath))
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith(".", StringComparison.Ordinal) ||
                        name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(folder + "/" + name);
                }
            }
            catch (Exception)
            {
                // Treat unreadable folders as empty.
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        private static string ToAbsolutePath(string folder)
        {
            return Path.Combine(ProjectRoot, folder.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
