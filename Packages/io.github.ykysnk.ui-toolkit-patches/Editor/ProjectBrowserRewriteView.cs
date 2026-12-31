using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using io.github.ykysnk.utils.NonUdon.ReflectionDelegate;
using io.github.ykysnk.Localization.Editor;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.ProjectWindowCallback;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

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
        private const string UxmlGuid = "24f3b4e14cdf4c87b3c3cbbed242795b";
        private const string SavedSearchPrefsPrefix = "io.github.ykysnk.ui-toolkit-patches.project-browser.saved-searches.";
        private const float DefaultTreeWidth = 215f;
        private const string TreeExpansionPrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.expanded-folders.";
        private const string SkipHiddenPackagesPrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.skip-hidden-packages.";
        private const string FavoritesExpandedPrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.favorites-expanded.";
        private const string BrowseIconSizePrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.browse-icon-size.";
        private const string SearchIconSizePrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.search-icon-size.";
        private const string TreeWidthPrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.tree-width.";
        private const string TagsExpandedPrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.tags-expanded.";
        private const string CollapsedTagsPrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.tags-collapsed.";
        private const float DefaultBrowseIconSize = 16f;
        private const float DefaultSearchIconSize = 32f;
        private const float MinIconSize = 16f;
        private const float MaxIconSize = 64f;
        private const float IconSizeWheelStep = 4f;
        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();
        private static Texture2D? _favoriteIconFilled;
        private static Texture2D? _favoriteIconOutline;
        private static readonly MethodInfo? ProjectBrowserDropMethod =
            typeof(DragAndDrop).GetMethod("DropOnProjectBrowserWindow", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly Dictionary<int, ViewState> WindowStates = new();

        private static readonly (string Label, string[] Types)[] PopupTypeItems =
        {
            ("Animation Clip", new[] { "AnimationClip" }),
            ("Audio Clip", new[] { "AudioClip" }),
            ("Audio Mixer", new[] { "AudioMixer" }),
            ("Compute Shader", new[] { "ComputeShader" }),
            ("Font", new[] { "Font" }),
            ("GUI Skin", new[] { "GUISkin" }),
            ("Material", new[] { "Material" }),
            ("Mesh", new[] { "Mesh" }),
            ("Model", new[] { "Model" }),
            ("Physic Material", new[] { "PhysicMaterial" }),
            ("Prefab", new[] { "Prefab" }),
            ("Scene", new[] { "Scene" }),
            ("Script", new[] { "Script" }),
            ("Shader", new[] { "Shader" }),
            ("Sprite", new[] { "Sprite" }),
            ("Texture", new[] { "Texture" }),
            ("Video Clip", new[] { "VideoClip" }),
            ("Visual Effect Asset", new[] { "VisualEffectAsset", "VisualEffectSubgraph" })
        };

        private static readonly Type? PopupListType = ReflectionUtils.FindType("UnityEditor.PopupList");
        private static readonly Type? PopupListInputDataType =
            ReflectionUtils.FindType("UnityEditor.PopupList+InputData");
        private static readonly Type? PopupListListElementType =
            ReflectionUtils.FindType("UnityEditor.PopupList+ListElement");
        private static readonly Type? PopupListSelectCallbackType =
            ReflectionUtils.FindType("UnityEditor.PopupList+OnSelectCallback");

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
        private readonly VisualElement _assetTreeHost;
        private readonly TreeView _assetTree;
        private readonly VisualElement _emptyLabel;
        private readonly ScrollView _assetScroll;
        private readonly IMGUIContainer _callbackOverlay;
        private readonly TextField _searchField;
        private readonly Button _searchClearButton;
        private readonly Image _bottomPathIcon;
        private readonly Label _bottomPathLabel;
        private readonly Button _backButton;
        private readonly Button _forwardButton;
        private readonly Button _createButton;
        private readonly Button _assetMarkerButton;
        private readonly Button _favoriteButton;
        private readonly Image _favoriteButtonIcon;
        private readonly Button _projectTagButton;
#if UITP_LIL_EDITOR_TOOLBOX
        private Button? _unityPackageButton;
#endif
        private readonly Button _typeButton;
        private readonly Button _labelButton;
        private readonly Button _logButton;
        private readonly Button _saveSearchButton;
        private readonly Button _hiddenPackagesButton;
        private readonly Label _hiddenPackagesLabel;
        private readonly Slider _iconSizeSlider;
        private readonly List<RowData> _rows = new();
        private readonly List<(string Path, bool IsFolder)> _visibleEntries = new();
        private readonly List<SavedSearchState> _savedSearches = new();
        private readonly List<FavoritePathState> _favoritePaths = new();
        private readonly Dictionary<string, List<string>> _subFolders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture> _folderIcons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _folderIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _folderDisplayNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PackageInfo> _packagesByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _expandedFolders = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _expandedSubAssets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Object[]> _subAssetCache = new(StringComparer.Ordinal);
        private readonly Dictionary<int, AssetTreeEntry> _assetTreeEntriesById = new();
        private readonly Dictionary<string, int> _assetTreeIdsByKey = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _assetTreeRootIdsByPath = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _assetTreeFileIdsByPath = new(StringComparer.Ordinal);
        private readonly Dictionary<VisualElement, AssetTreeEntry> _assetTreeVisibleEntries = new();
        private readonly Dictionary<string, Texture?> _folderOverlayIcons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _folderPackageHighlights = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConditionalWeakTable<VisualElement, TreeRowLineState> _treeLineStates = new();
        private Dictionary<string, Color> _assetMarkers = new(StringComparer.Ordinal);
        private Dictionary<string, Texture> _iconOverlays = new(StringComparer.Ordinal);
        private HashSet<string> _unitypackageGuids = new(StringComparer.Ordinal);
        private string _unitypackageTarget = string.Empty;
        private string _polledUnitypackageTarget = string.Empty;
        private bool _treeLineRefreshQueued;
        private readonly HashSet<int> _collapsingFolderIds = new();
        private readonly HashSet<int> _collapsingAssetTreeIds = new();
        private bool _lastWindowFocused = true;
        private readonly HashSet<int> _internalSelectionIds = new();
        private VisualElement? _pingRow;
        private int _pingVersion;
        private int _lastPolledSelectionHash = int.MinValue;

        private string _currentFolder;
        private string _selectedPath = string.Empty;
        private int _selectedInstanceId;
        private string _selectionAnchorPath = string.Empty;
        private int _selectionAnchorInstanceId;
        private AssetTreeEntry? _pendingAssetTreeEntry;
        private string _searchText = string.Empty;
        private string _typeFilter = string.Empty;
        private string _labelFilter = string.Empty;
        private string _logFilter = string.Empty;
        private float _treeWidth = DefaultTreeWidth;
        private float _browseIconSize = DefaultBrowseIconSize;
        private float _searchIconSize = DefaultSearchIconSize;
        private bool _skipHiddenPackages;
        private bool _favoritesExpanded = true;
        private bool _refreshQueued;
        private bool _disposed;
        private bool _resizingTree;
        private bool _splitterHovered;
        private float _splitterDragOffset;
        private VisualElement? _splitter;
        private IMGUIContainer? _splitterCursorOverlay;
        private bool _syncingTreeSelection;
        private bool _hasStoredTreeExpansion;
        private bool _restoringTreeExpansion;
        private bool _restoringAssetTreeExpansion;
        private bool _syncingAssetTreeSelection;
        private bool _nativeDragActive;
        private int _nextFolderId = 1;
        private int _favoritesRootId;
        private int _tagsRootId;
        private bool _tagsExpanded = true;
        private readonly HashSet<string> _collapsedTags = new(StringComparer.Ordinal);
        private string _activeTagId = string.Empty;
        private readonly Dictionary<string, int> _tagNodeIds = new(StringComparer.Ordinal);
        private SearchScope _searchScope = SearchScope.All;
        private bool _dragPointerDown;
        private bool _dragging;
        private Vector2 _dragStartPosition;
        private string _dragCandidatePath = string.Empty;
        private bool _dragCandidateIsFolder;
        private VisualElement? _dragGhost;
        private Label? _dragGhostLabel;
        private VisualElement? _externalDragGhost;
        private Label? _externalDragGhostLabel;
        private TextField? _renameField;
        private Label? _renameHiddenLabel;
        private string _renamePath = string.Empty;
        private bool _renameIsFolder;
        private bool _renameFinishing;
        private string _pendingCreatePath = string.Empty;
        private string _pendingCreateFolder = string.Empty;
        private string _pendingCreateExtension = string.Empty;
        private string _pendingCreateResourceFile = string.Empty;
        private int _pendingCreateInstanceId;
        private EndNameEditAction? _pendingCreateAction;
        private Texture2D? _pendingCreateIcon;
        private bool _pendingCreateIsFolder;
        private bool _treePaneActive;
        private string _selectedTreeFolder = string.Empty;
        private readonly CancellationTokenSource _lifetimeCts = new();
        private int _searchVersion;
        private bool _previewRefreshRunning;
        private bool _lifetimeDisposed;
        private PopupMenuKind _popupMenuKind;
        private object? _popupInputData;
        private Delegate? _popupSelectCallback;
        private Action? _pendingContextMenu;
        private bool _pendingNativeMenu;
        private Rect _pendingNativeMenuRect;
        private string _pendingNativeMenuPath = string.Empty;
        private double _pendingNativeMenuReadyAt;
        private bool _pendingNativeMenuPainted;
        private bool _pendingNativeMenuPolling;
        private int _pendingContextMenuRepaints;
        private int _pendingContextMenuHandledFrame = -1;
        private LocalizationHelper? _localizationHelper;
        private readonly List<string> _folderHistory = new();
        private int _folderHistoryIndex = -1;
        private bool _navigatingHistory;
        private static readonly Color UnitypackageHighlightColor = new(1f, 0.95f, 0.5f, 0.2f);

        private delegate bool ImportLogCountsDelegate(GUID guid, out int errors, out int warnings);
        private static readonly ImportLogCountsDelegate? ImportLogCounts = CreateImportLogCounts();

        private enum SearchScope
        {
            All,
            Packages,
            Assets,
            SelectedFolder
        }

        private enum PopupMenuKind
        {
            Type,
            Label,
            Log
        }

        private sealed class FolderNode
        {
            public string Path = string.Empty;
            public bool IsSaved;
            public bool IsFavoritesRoot;
            public bool IsTagsRoot;
            public bool IsTagNode;
            public bool IsTaggedItem;
            public string TagId = string.Empty;
            public string TaggedPath = string.Empty;
            public bool TaggedIsFolder;
            public bool IsPathFavorite;
            public bool FavoriteIsFolder;
            public string FavoritePath = string.Empty;
            public int FavoriteId;
            public SavedSearchState? Saved;
            public string DisplayName = string.Empty;
            public int TreeId;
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
            public Object? AssetObject;
            public bool IsSubAsset;
            public int ExtensionIndent;
        }

        private sealed class AssetTreeEntry
        {
            public string Path = string.Empty;
            public string DisplayName = string.Empty;
            public string Location = string.Empty;
            public string Guid = string.Empty;
            public bool IsFolder;
            public bool IsSubAsset;
            public Object? AssetObject;
            public Object? SubAsset;
            public int InstanceId;
            public int TreeId;
            public int SubAssetCount;
            public bool IsLastSubAsset;
        }

        private sealed class TreeRowLineState
        {
            private static readonly Color32 LineTint = new(128, 128, 128, 128);
            private readonly VisualElement _item;
            public VisualElement? Row;
            private int _depth = -1;
            private int _fullUpToLevel = -1;
            private float _branchEnd = -1f;

            public TreeRowLineState(VisualElement item, VisualElement row)
            {
                _item = item;
                Row = row;
            }

            public void Configure(int depth, int fullUpToLevel, float branchEnd)
            {
                _depth = depth;
                _fullUpToLevel = fullUpToLevel;
                _branchEnd = branchEnd;
                _item.MarkDirtyRepaint();
            }

            public void Clear()
            {
                _depth = -1;
                _fullUpToLevel = -1;
                _branchEnd = -1f;
                _item.MarkDirtyRepaint();
            }

            public void Draw(MeshGenerationContext context)
            {
                if (_depth < 1 || Row == null || _item.panel == null) return;
                var height = _item.layout.height;
                if (float.IsNaN(height) || height <= 0f) height = Row.layout.height;
                if (float.IsNaN(height) || height <= 0f) height = 16f;
                var mid = Mathf.Floor(height * 0.5f);
                var rects = new List<Rect>(8);
                for (var level = 0; level < _depth; level++)
                {
                    AddRect(rects, 8f + 15f * level, 0f, 1f, level <= _fullUpToLevel ? height : mid);
                }

                var parentColumn = 8f + 15f * (_depth - 1);
                var branchEnd = _branchEnd > 0f ? _branchEnd : 15f * _depth - 2f;
                AddRect(rects, parentColumn, mid, Mathf.Max(1f, branchEnd - parentColumn), 1f);
                if (rects.Count == 0) return;

                var vertices = new Vertex[rects.Count * 4];
                var indices = new ushort[rects.Count * 6];
                for (var index = 0; index < rects.Count; index++)
                {
                    var rect = rects[index];
                    var vertex = index * 4;
                    vertices[vertex] = MakeVertex(rect.xMin, rect.yMin);
                    vertices[vertex + 1] = MakeVertex(rect.xMax, rect.yMin);
                    vertices[vertex + 2] = MakeVertex(rect.xMin, rect.yMax);
                    vertices[vertex + 3] = MakeVertex(rect.xMax, rect.yMax);
                    var element = index * 6;
                    var baseIndex = (ushort)vertex;
                    indices[element] = baseIndex;
                    indices[element + 1] = (ushort)(baseIndex + 1);
                    indices[element + 2] = (ushort)(baseIndex + 2);
                    indices[element + 3] = (ushort)(baseIndex + 2);
                    indices[element + 4] = (ushort)(baseIndex + 1);
                    indices[element + 5] = (ushort)(baseIndex + 3);
                }

                var mesh = context.Allocate(vertices.Length, indices.Length);
                mesh.SetAllVertices(vertices);
                mesh.SetAllIndices(indices);
            }

            private static Vertex MakeVertex(float x, float y) => new()
            {
                position = new Vector3(x, y, Vertex.nearZ),
                tint = LineTint
            };

            private static void AddRect(List<Rect> rects, float x, float y, float width, float height)
            {
                if (width <= 0f || height <= 0f) return;
                rects.Add(new Rect(x, y, width, height));
            }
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

        [Serializable]
        private sealed class ExpandedFolderCollection
        {
            public string[] paths = Array.Empty<string>();
        }

        private sealed class ViewState
        {
            public string CurrentFolder = "Assets";
            public string SelectedPath = string.Empty;
            public int SelectedInstanceId;
            public string SelectionAnchorPath = string.Empty;
            public int SelectionAnchorInstanceId;
            public string SelectedTreeFolder = string.Empty;
            public bool TreePaneActive;
            public string ActiveTagId = string.Empty;
            public string SearchText = string.Empty;
            public string TypeFilter = string.Empty;
            public string LabelFilter = string.Empty;
            public string LogFilter = string.Empty;
            public SearchScope SearchScope = SearchScope.All;
            public readonly List<string> FolderHistory = new();
            public int FolderHistoryIndex = -1;
        }

        private ProjectBrowserRewriteView(EditorWindow window)
        {
            _window = window;
            RefreshPackageRegistry();
            LoadExpandedFolders();
            _skipHiddenPackages = EditorPrefs.GetBool(
                SkipHiddenPackagesPrefsPrefix + ProjectRoot.GetHashCode(), false);
            _favoritesExpanded = EditorPrefs.GetBool(
                FavoritesExpandedPrefsPrefix + ProjectRoot.GetHashCode(), true);
            _tagsExpanded = EditorPrefs.GetBool(
                TagsExpandedPrefsPrefix + ProjectRoot.GetHashCode(), true);
            LoadCollapsedTags();
            _browseIconSize = Mathf.Clamp(EditorPrefs.GetFloat(
                BrowseIconSizePrefsPrefix + ProjectRoot.GetHashCode(), DefaultBrowseIconSize), 16f, 64f);
            _searchIconSize = Mathf.Clamp(EditorPrefs.GetFloat(
                SearchIconSizePrefsPrefix + ProjectRoot.GetHashCode(), DefaultSearchIconSize), 16f, 64f);
            _treeWidth = Mathf.Clamp(EditorPrefs.GetFloat(
                TreeWidthPrefsPrefix + ProjectRoot.GetHashCode(), DefaultTreeWidth), 140f, 600f);
            RestoreViewState();
            LoadSavedSearches();
            LoadFavoritePaths();
            ReloadDecorationData();

            var template = EditorUiAssets.InstantiateByGuid(UxmlGuid);
            if (template == null)
                throw new InvalidOperationException("ProjectBrowser.uxml not found for GUID " + UxmlGuid);
            _overlay = template;
            var root = _overlay;

            _createButton = root.Q<Button>("createButton")!;
            _backButton = root.Q<Button>("backButton")!;
            AttachButtonIcon(_backButton, "back", "utkp-pb-nav-icon");
            UpdateHelper.Bind("label.project_browser.nav_back",
                (_, tooltip) => _backButton.tooltip = tooltip, _backButton);
            _backButton.clicked += () => NavigateHistory(-1);
            _forwardButton = root.Q<Button>("forwardButton")!;
            AttachButtonIcon(_forwardButton, "forward", "utkp-pb-nav-icon");
            UpdateHelper.Bind("label.project_browser.nav_forward",
                (_, tooltip) => _forwardButton.tooltip = tooltip, _forwardButton);
            _forwardButton.clicked += () => NavigateHistory(1);
            AttachButtonIcon(_createButton, "CreateAddNew", "utkp-pb-create-plus");
            AttachButtonIcon(_createButton, "Dropdown", "utkp-pb-create-arrow");
            _createButton.clicked += ShowCreateMenu;
            _assetMarkerButton = root.Q<Button>("assetMarkerButton")!;
            UpdateHelper.Bind("label.asset_marker.tooltip", (text, _) => _assetMarkerButton.tooltip = text,
                _assetMarkerButton);
            _assetMarkerButton.clicked += OpenAssetMarkerPopup;
            _favoriteButton = root.Q<Button>("favoriteButton")!;
            _favoriteButtonIcon = new Image
            {
                image = GetFavoriteIcon(false),
                pickingMode = PickingMode.Ignore
            };
            _favoriteButtonIcon.AddToClassList("utkp-pb-button-icon");
            _favoriteButtonIcon.AddToClassList("utkp-pb-toolbar-icon");
            _favoriteButton.Add(_favoriteButtonIcon);
            _favoriteButton.tooltip = "label.project_favorite.add".S();
            _favoriteButton.clicked += ToggleSelectedFavorite;
            _projectTagButton = root.Q<Button>("projectTagButton")!;
            AttachButtonIcon(_projectTagButton, "FilterByLabel");
            UpdateHelper.Bind("label.project_tag.button_tooltip",
                (text, _) => _projectTagButton.tooltip = text, _projectTagButton);
            _projectTagButton.clicked += OpenProjectTagPopup;
#if UITP_LIL_EDITOR_TOOLBOX
            var unityPackageSlot = root.Q<VisualElement>("unityPackageSlot")!;
            _unityPackageButton = new Button(ShowUnityPackageMenu);
            _unityPackageButton.AddToClassList("utkp-pb-button");
            _unityPackageButton.AddToClassList("utkp-pb-unitypackage-button");
            var unityPackageIcon = new Image
            {
                image = EditorGUIUtility.IconContent("LightingSettings Icon").image,
                pickingMode = PickingMode.Ignore,
                scaleMode = ScaleMode.ScaleToFit
            };
            unityPackageIcon.AddToClassList("utkp-pb-button-icon");
            unityPackageIcon.AddToClassList("utkp-pb-toolbar-icon");
            _unityPackageButton.Add(unityPackageIcon);
            UpdateHelper.Bind("label.unitypackage.button_tooltip",
                (text, _) => _unityPackageButton.tooltip = text, _unityPackageButton);
            unityPackageSlot.Add(_unityPackageButton);
#endif

            var searchIcon = root.Q<Image>("searchIcon")!;
            searchIcon.image = EditorGUIUtility.IconContent("Search Icon").image;
            searchIcon.scaleMode = ScaleMode.ScaleToFit;
            _searchField = root.Q<TextField>("searchField")!;
            _searchField.SetValueWithoutNotify(_searchText);
            _searchField.tooltip = "Search the project (or filter the current folder when empty)";
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                if (!string.IsNullOrEmpty(_activeTagId))
                {
                    _activeTagId = string.Empty;
                    SyncTreeSelection(_currentFolder);
                }
                UpdateToolbarStates();
                ScheduleSearch();
            });
            _searchField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.DownArrow || evt.keyCode == KeyCode.UpArrow)
                {
                    if (_visibleEntries.Count == 0) return;
                    var index = FindVisibleEntryIndex();
                    if (evt.keyCode == KeyCode.DownArrow)
                        index = index < 0 ? 0 : Mathf.Min(index + 1, _visibleEntries.Count - 1);
                    else
                        index = index < 0 ? 0 : Mathf.Max(index - 1, 0);
                    if (!SelectVisibleEntry(index)) return;
                    _overlay.Focus();
                    evt.StopPropagation();
                    evt.PreventDefault();
                    return;
                }

                if (evt.keyCode != KeyCode.Escape || !IsSearching) return;
                ClearSearch();
                evt.StopPropagation();
                evt.PreventDefault();
            }, TrickleDown.TrickleDown);

            _searchClearButton = root.Q<Button>("searchClearButton")!;
            AttachEmbeddedIcon(_searchClearButton, "clear");
            _searchClearButton.tooltip = "Clear search";
            _searchClearButton.clicked += ClearSearch;
            var searchJumpButton = root.Q<Button>("searchJumpButton")!;
            AttachEmbeddedIcon(searchJumpButton, "SearchJump Icon");
            searchJumpButton.tooltip = "Open in Search";
            searchJumpButton.clicked += OpenAdvancedSearch;

            _typeButton = root.Q<Button>("typeButton")!;
            AttachButtonIcon(_typeButton, "FilterByType");
            _typeButton.tooltip = "Search by Type";
            _typeButton.clicked += ShowTypeMenu;
            _labelButton = root.Q<Button>("labelButton")!;
            AttachButtonIcon(_labelButton, "FilterByLabel");
            _labelButton.tooltip = "Search by Label";
            _labelButton.clicked += ShowLabelMenu;
            _logButton = root.Q<Button>("logButton")!;
            AttachButtonIcon(_logButton, "d_console.erroricon.inactive.sml");
            _logButton.tooltip = "Search by Import Log Type";
            _logButton.clicked += ShowLogMenu;
            _saveSearchButton = root.Q<Button>("saveSearchButton")!;
            AttachButtonIcon(_saveSearchButton, "Favorite");
            _saveSearchButton.tooltip = "Save search";
            _saveSearchButton.clicked += SaveCurrentSearch;
            _hiddenPackagesButton = root.Q<Button>("hiddenPackagesButton")!;
            _hiddenPackagesButton.tooltip = "Number of hidden packages, click to toggle hidden packages visibility";
            _hiddenPackagesButton.clicked += ToggleHiddenPackages;
            var hiddenIcon = root.Q<Image>("hiddenIcon")!;
            hiddenIcon.image = EditorGUIUtility.IconContent("SceneViewVisibility").image;
            hiddenIcon.scaleMode = ScaleMode.ScaleToFit;
            _hiddenPackagesLabel = root.Q<Label>("hiddenLabel")!;

            _treePane = root.Q<VisualElement>("tree")!;
            _treePane.style.width = _treeWidth;
            var treeHost = root.Q<VisualElement>("treeHost")!;
            _folderTree = new TreeView(16, MakeTreeItem, BindTreeItem)
            {
                name = "utkp-project-browser-folder-tree"
            };
            _folderTree.AddToClassList("utkp-pb-treeview");
            _folderTree.showAlternatingRowBackgrounds = AlternatingRowBackground.All;
            _folderTree.selectionType = SelectionType.Single;
            _folderTree.selectedIndicesChanged += OnTreeSelectedIndicesChanged;
            _folderTree.destroyItem = element => _treeItemRows.Remove(element);
            treeHost.Add(_folderTree);

            _treeCallbackOverlay = new IMGUIContainer(DrawTreeExtensionCallbacks)
            {
                name = "utkp-project-browser-tree-callbacks", pickingMode = PickingMode.Ignore
            };
            _treeCallbackOverlay.AddToClassList("utkp-pb-fill");
            root.Q<VisualElement>("treeCallbacks")!.Add(_treeCallbackOverlay);

            _splitter = root.Q<VisualElement>("splitter")!;
            _splitterCursorOverlay = new IMGUIContainer(DrawSplitterCursor)
            {
                name = "utkp-project-browser-splitter-cursor", pickingMode = PickingMode.Ignore
            };
            _splitterCursorOverlay.AddToClassList("utkp-pb-fill");
            _overlay.Add(_splitterCursorOverlay);
            _overlay.RegisterCallback<PointerDownEvent>(OnOverlayPointerDownForSplitter, TrickleDown.TrickleDown);
            _overlay.RegisterCallback<PointerMoveEvent>(OnSplitterPointerMove, TrickleDown.TrickleDown);
            _overlay.RegisterCallback<PointerLeaveEvent>(OnSplitterPointerLeave);

            _rightPane = root.Q<VisualElement>("assets")!;
            _breadcrumbBar = root.Q<VisualElement>("breadcrumb")!;
            _assetTreeHost = root.Q<VisualElement>("assetTreeHost")!;
            _assetTree = new TreeView(16, MakeAssetTreeItem, BindAssetTreeItem)
            {
                name = "utkp-project-browser-asset-tree"
            };
            _assetTree.AddToClassList("utkp-pb-asset-treeview");
            _assetTree.showAlternatingRowBackgrounds = AlternatingRowBackground.All;
            _assetTree.selectionType = SelectionType.Multiple;
            _assetTree.selectedIndicesChanged += OnAssetTreeSelectedIndicesChanged;
            _assetTree.destroyItem = element =>
            {
                if (element != null) _assetTreeVisibleEntries.Remove(element);
            };
            _assetTreeHost.Add(_assetTree);
            ApplyTreeBackgroundPreference();
            _assetTreeHost.RegisterCallback<ContextClickEvent>(OnAssetTreeContextClick, TrickleDown.TrickleDown);
            _assetTreeHost.RegisterCallback<PointerDownEvent>(OnAssetAreaPointerDown, TrickleDown.TrickleDown);
            _folderTree.RegisterCallback<ContextClickEvent>(OnFolderTreeContextClick, TrickleDown.TrickleDown);
            treeHost.RegisterCallback<PointerDownEvent>(OnFolderTreeFoldPointerDown, TrickleDown.TrickleDown);
            treeHost.RegisterCallback<MouseDownEvent>(OnFolderTreeFoldMouseDown, TrickleDown.TrickleDown);
            _folderTree.RegisterCallback<PointerUpEvent>(_ => ScheduleTreeLineRefresh());
            _folderTree.RegisterCallback<KeyDownEvent>(_ => ScheduleTreeLineRefresh());
            _assetTreeHost.RegisterCallback<PointerDownEvent>(OnAssetTreeFoldPointerDown, TrickleDown.TrickleDown);
            _assetTreeHost.RegisterCallback<MouseDownEvent>(OnAssetTreeFoldMouseDown, TrickleDown.TrickleDown);
            _assetTree.RegisterCallback<PointerUpEvent>(_ => ScheduleTreeLineRefresh());
            _assetTree.RegisterCallback<KeyDownEvent>(_ => ScheduleTreeLineRefresh());
            _assetScroll = root.Q<ScrollView>("assetScroll")!;
            _listContent = root.Q<VisualElement>("listRows")!;
            _emptyLabel = root.Q<Label>("emptyLabel")!;
            _callbackOverlay = new IMGUIContainer(DrawExtensionCallbacks)
            {
                name = "utkp-project-browser-callbacks", pickingMode = PickingMode.Ignore
            };
            _callbackOverlay.AddToClassList("utkp-pb-fill");
            root.Q<VisualElement>("callbacks")!.Add(_callbackOverlay);
            _assetScroll.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                ShowCurrentFolderContextMenu(evt.mousePosition);
            });
            _assetScroll.RegisterCallback<PointerDownEvent>(OnAssetAreaPointerDown, TrickleDown.TrickleDown);

            _bottomPathIcon = root.Q<Image>("bottomPathIcon")!;
            _bottomPathIcon.scaleMode = ScaleMode.ScaleToFit;
            _bottomPathLabel = root.Q<Label>("bottomPathLabel")!;
            _iconSizeSlider = root.Q<Slider>("iconSizeSlider")!;
            _iconSizeSlider.SetValueWithoutNotify(ActiveIconSize);
            _iconSizeSlider.tooltip = "Icon size";
            _iconSizeSlider.RegisterValueChangedCallback(evt => SetActiveIconSize(evt.newValue));

            var rootVisualElement = window.rootVisualElement;
            for (var i = rootVisualElement.childCount - 1; i >= 0; i--)
            {
                var child = rootVisualElement[i];
                if (child.name == "utkp-project-browser-rewrite") child.RemoveFromHierarchy();
            }

            rootVisualElement.Insert(0, _overlay);
            _overlay.RegisterCallback<DetachFromPanelEvent>(OnDetachedFromPanel);
            _overlay.RegisterCallback<PointerMoveEvent>(UpdateDrag);
            _overlay.RegisterCallback<PointerUpEvent>(OnOverlayPointerUp);
            _overlay.RegisterCallback<PointerCancelEvent>(OnOverlayPointerCancel);
            _overlay.focusable = true;
            _window.rootVisualElement.RegisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);
            _window.rootVisualElement.RegisterCallback<WheelEvent>(OnWindowWheel, TrickleDown.TrickleDown);
            RegisterRootDragCallbacks();
            RunPeriodicMaintenanceLoopAsync().Forget();
            EditorApplication.projectChanged += OnProjectChanged;
            Selection.selectionChanged += OnSelectionChanged;
            Events.registeredPackages += OnRegisteredPackages;

            LilEditorToolboxProjectData.SyncAssetMarkerToolbar(true);
            UpdateWindowFocusVisual();
            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
            SubscribeLocalization();
        }

        private void CancelLifetime()
        {
            if (_lifetimeDisposed) return;
            _lifetimeDisposed = true;
            try
            {
                _lifetimeCts.Cancel();
                _lifetimeCts.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }

        private async UniTaskVoid RunPeriodicMaintenanceLoopAsync()
        {
            var token = _lifetimeCts.Token;
            var tick = 0;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await UniTask.Delay(50, DelayType.Realtime, cancellationToken: token);
                    if (_disposed) return;
                    tick++;
                    PollExternalSelection();
                    if (tick % 2 == 0)
                    {
                        SyncNativeDragState();
                        UpdateWindowFocusVisual();
                    }

                    if (tick % 5 == 0)
                    {
                        CaptureTreeExpansion();
                        CaptureAssetTreeExpansion();
                    }

                    if (tick % 15 == 0) PollDecorationData();
                }
            }
            catch (OperationCanceledException)
            {
                // The Project Browser view was detached.
            }
        }

        private void StartPreviewRefreshLoop()
        {
            if (_disposed || _previewRefreshRunning) return;
            _previewRefreshRunning = true;
            RunPreviewRefreshLoopAsync().Forget();
        }

        private async UniTaskVoid RunPreviewRefreshLoopAsync()
        {
            var token = _lifetimeCts.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await UniTask.Delay(120, DelayType.Realtime, cancellationToken: token);
                    if (_disposed) return;
                    if (!_rows.Any(entry => entry.PreviewPending)) return;
                    RefreshGridPreviews();
                }
            }
            catch (OperationCanceledException)
            {
                // The Project Browser view was detached.
            }
            finally
            {
                _previewRefreshRunning = false;
            }
        }

        private async UniTaskVoid FocusRenameFieldAsync()
        {
            try
            {
                await UniTask.Yield(PlayerLoopTiming.Update, _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || _renameField == null || _renameField.panel == null) return;
            _renameField.Focus();
            _renameField.SelectAll();
        }

        private async UniTaskVoid RestoreInlineRenameFocusAsync()
        {
            try
            {
                await UniTask.Yield(PlayerLoopTiming.Update, _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || _overlay.panel == null || _renameField != null) return;
            _overlay.Focus();
        }

        private void SubscribeLocalization()
        {
            if (_localizationHelper != null) return;
            _localizationHelper = LocalizationHelper.For(typeof(ProjectBrowserRewriteView));
            _localizationHelper.OnLocalizationChanged += OnLocalizationChanged;
            GlobalLocalization.OnLocalizationReload += OnLocalizationReload;
        }

        private void UnsubscribeLocalization()
        {
            if (_localizationHelper != null)
            {
                _localizationHelper.OnLocalizationChanged -= OnLocalizationChanged;
                _localizationHelper = null;
            }

            GlobalLocalization.OnLocalizationReload -= OnLocalizationReload;
        }

        private void OnLocalizationChanged(string language) => RefreshLocalizationTexts();

        private void OnLocalizationReload() => RefreshLocalizationTexts();

        private void RefreshLocalizationTexts()
        {
            if (_disposed) return;
            RefreshTree();
            RefreshAssets();
            UpdateFavoriteButtonState();
            _window.Repaint();
        }

        internal static bool TryGetAttachedView(EditorWindow? window, out ProjectBrowserRewriteView? view)
        {
            view = null;
            if (window == null) return false;
            if (!Views.TryGetValue(window, out var exact) || exact._disposed) return false;
            view = exact;
            return true;
        }

        internal static bool TryGetAnyAttachedView(EditorWindow? preferred, out ProjectBrowserRewriteView? view)
        {
            view = null;
            if (preferred != null && Views.TryGetValue(preferred, out var exact) && !exact._disposed)
            {
                view = exact;
                return true;
            }

            view = Views.Values.FirstOrDefault(item => !item._disposed);
            return view != null;
        }

        internal void FrameAsset(int instanceID, bool ping)
        {
            if (_disposed || instanceID == 0) return;
            var path = instanceID == int.MaxValue ? "Packages" : AssetDatabase.GetAssetPath(instanceID);
            if (string.IsNullOrEmpty(path)) return;
            RevealAssetPath(path.Replace('\\', '/').TrimEnd('/'), instanceID, ping, false);
        }

        internal void ShowFolderContents(int folderInstanceID, bool revealAndFrameInFolderTree)
        {
            if (_disposed || folderInstanceID == 0) return;
            var path = folderInstanceID == int.MaxValue ? "Packages" : AssetDatabase.GetAssetPath(folderInstanceID);
            if (string.IsNullOrEmpty(path)) return;
            path = path.Replace('\\', '/').TrimEnd('/');
            if (!FolderExists(path)) return;
            if (IsSearching) ClearSearchFields();
            _activeTagId = string.Empty;
            _selectedPath = string.Empty;
            _selectedInstanceId = 0;
            var folderChanged = !string.Equals(_currentFolder, path, StringComparison.Ordinal);
            _currentFolder = path;
            if (!_navigatingHistory && folderChanged) RecordFolderHistory(path);
            _treePaneActive = true;
            _selectedTreeFolder = IsRealDirectoryPath(path) ? path : string.Empty;
            SyncTreeSelection(path);
            RefreshAssets();
            UpdateRowSelection();
            UpdateBottomBar();
            UpdateToolbarStates();
            UpdateAssetMarkerButtonState();
            UpdateFavoriteButtonState();
            ScheduleFolderTreeScroll(path);
            if (revealAndFrameInFolderTree) _window.Repaint();
        }

        internal void ShowObjectsInList(int[] instanceIDs)
        {
            if (_disposed || instanceIDs == null || instanceIDs.Length == 0) return;
            var instanceID = Selection.activeInstanceID;
            if (instanceID == 0 || Array.IndexOf(instanceIDs, instanceID) < 0)
                instanceID = instanceIDs[^1];
            FrameAsset(instanceID, false);
        }

        internal void FocusProjectWindow()
        {
            if (_disposed) return;
            var active = Selection.activeObject;
            if (active != null)
            {
                var path = AssetDatabase.GetAssetPath(active);
                if (!string.IsNullOrEmpty(path))
                {
                    var instanceId = active.GetInstanceID();
                    _treePaneActive = false;
                    _selectedTreeFolder = string.Empty;
                    _selectedPath = path;
                    _selectedInstanceId = instanceId;
                    RevealAssetPath(path.Replace('\\', '/').TrimEnd('/'), instanceId, false, true);
                }
            }

            _overlay.Focus();
        }

        private static string GetContainingFolderForPath(string path)
        {
            path = path.Replace('\\', '/').TrimEnd('/');
            if (path == "Assets" || path == "Packages") return path;
            if (AssetDatabase.IsValidFolder(path))
            {
                var parentSlash = path.LastIndexOf('/');
                return parentSlash <= 0 ? path : path.Substring(0, parentSlash);
            }

            var slash = path.LastIndexOf('/');
            return slash <= 0 ? "Assets" : path.Substring(0, slash);
        }

        private bool FolderExists(string folder) =>
            folder == "Assets" || folder == "Packages" || Directory.Exists(ToAbsolutePath(folder));

        private void RevealAssetPath(string path, int instanceId, bool ping, bool selectTarget)
        {
            if (_disposed || string.IsNullOrEmpty(path)) return;
            path = path.Replace('\\', '/').TrimEnd('/');
            var folder = GetContainingFolderForPath(path);
            if (string.IsNullOrEmpty(folder) || !FolderExists(folder)) folder = "Assets";
            var keepPath = _selectedPath;
            var keepId = _selectedInstanceId;
            if (IsSearching) ClearSearchFields();
            _activeTagId = string.Empty;
            _selectedPath = selectTarget ? path : keepPath;
            _selectedInstanceId = selectTarget ? instanceId : keepId;
            var folderChanged = !string.Equals(_currentFolder, folder, StringComparison.Ordinal);
            _currentFolder = folder;
            if (!_navigatingHistory && folderChanged) RecordFolderHistory(folder);
            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            if (selectTarget)
            {
                _selectionAnchorPath = path;
                _selectionAnchorInstanceId = instanceId;
            }

            SyncTreeSelection(folder);
            RefreshAssets();
            if (ActiveIconSize <= 16f && _assetTreeFileIdsByPath.TryGetValue(path, out var fileId) &&
                _assetTreeIdsByKey.TryGetValue(AssetTreeKey(path, instanceId), out var exactId) &&
                exactId != fileId && !_assetTree.IsExpanded(fileId))
            {
                _assetTree.ExpandItem(fileId, false);
                SyncAssetTreeSelection();
            }

            UpdateRowSelection();
            UpdateBottomBar();
            UpdateToolbarStates();
            UpdateAssetMarkerButtonState();
            UpdateFavoriteButtonState();
            ScheduleFolderTreeScroll(folder);
            ScheduleAssetReveal(path, instanceId, ping);
            _window.Repaint();
        }

        private void ScheduleFolderTreeScroll(string folder)
        {
            if (_disposed || !_folderIds.TryGetValue(folder, out var id)) return;
            _overlay.schedule.Execute(() =>
            {
                if (_disposed) return;
                ScrollTreeToId(_folderTree, id);
            }).ExecuteLater(0);
            _overlay.schedule.Execute(() =>
            {
                if (_disposed) return;
                ScrollTreeToId(_folderTree, id);
            }).ExecuteLater(24);
        }

        private static void ScrollTreeToId(TreeView tree, int id)
        {
            if (tree == null) return;
            var controller = tree.viewController;
            var index = controller != null ? controller.GetIndexForId(id) : -1;
            if (index >= 0) tree.ScrollToItem(index);
        }

        private void ScheduleAssetReveal(string path, int instanceId, bool ping)
        {
            if (_disposed) return;
            var attempts = 0;
            IVisualElementScheduledItem? item = null;
            item = _overlay.schedule.Execute(() =>
            {
                if (_disposed) return;
                if (RevealAssetNow(path, instanceId, ping)) return;
                if (++attempts >= 6) return;
                item?.ExecuteLater(16);
            });
            item.ExecuteLater(0);
        }

        private bool RevealAssetNow(string path, int instanceId, bool ping)
        {
            if (_disposed) return true;
            if (ActiveIconSize <= 16f)
            {
                var id = ResolveAssetTreeSelectionId(path, instanceId);
                if (id == 0) return true;
                if (_assetTreeFileIdsByPath.TryGetValue(path, out var fileId) &&
                    _assetTreeIdsByKey.TryGetValue(AssetTreeKey(path, instanceId), out var exactId) &&
                    exactId != fileId && !_assetTree.IsExpanded(fileId))
                {
                    _assetTree.ExpandItem(fileId, false);
                    SyncAssetTreeSelection();
                }

                var controller = _assetTree.viewController;
                var index = controller != null ? controller.GetIndexForId(id) : -1;
                if (index >= 0)
                {
                    _assetTree.ScrollToItem(index);
                    if (ping)
                    {
                        ApplyPingToAsset(path, instanceId);
                        _overlay.schedule.Execute(() =>
                        {
                            if (!_disposed) ApplyPingToAsset(path, instanceId);
                        }).ExecuteLater(24);
                    }

                    return true;
                }

                if (ping)
                {
                    var row = FindVisibleAssetRow(path, instanceId);
                    if (row == null) return false;
                    ApplyPingToAsset(path, instanceId);
                    return true;
                }

                return false;
            }

            var gridRow = FindVisibleAssetRow(path, instanceId);
            if (gridRow == null) return false;
            if (!ScrollRowIntoCenter(_assetScroll, gridRow)) return false;
            if (ping) ApplyPingToVisual(gridRow);
            return true;
        }

        private int ResolveAssetTreeSelectionId(string path, int instanceId)
        {
            if (!string.IsNullOrEmpty(path) &&
                _assetTreeIdsByKey.TryGetValue(AssetTreeKey(path, instanceId), out var exact))
                return exact;
            if (!string.IsNullOrEmpty(path) && _assetTreeRootIdsByPath.TryGetValue(path, out var rootId))
                return rootId;
            return 0;
        }

        private VisualElement? FindVisibleAssetRow(string path, int instanceId)
        {
            VisualElement? fallback = null;
            if (ActiveIconSize <= 16f)
            {
                foreach (var pair in _assetTreeVisibleEntries)
                {
                    var row = pair.Key;
                    var entry = pair.Value;
                    if (row == null || row.panel == null || entry == null) continue;
                    if (!string.Equals(entry.Path, path, StringComparison.Ordinal)) continue;
                    if (entry.InstanceId == instanceId) return row;
                    fallback ??= row;
                }
            }
            else
            {
                foreach (var entry in _rows)
                {
                    if (entry.Row == null || entry.Row.panel == null) continue;
                    if (!string.Equals(entry.Path, path, StringComparison.Ordinal)) continue;
                    if (entry.InstanceId == instanceId) return entry.Row;
                    fallback ??= entry.Row;
                }
            }

            return fallback;
        }

        private bool ScrollRowIntoCenter(ScrollView scroll, VisualElement row)
        {
            if (scroll == null || row == null || row.panel == null) return false;
            var view = scroll.worldBound;
            var bounds = row.worldBound;
            if (view.height <= 0f || float.IsNaN(bounds.yMin) || float.IsNaN(bounds.xMin)) return false;
            var offset = scroll.scrollOffset;
            var content = scroll.contentContainer.layout;
            var maxY = Mathf.Max(0f, content.height - scroll.layout.height);
            var maxX = Mathf.Max(0f, content.width - scroll.layout.width);
            var targetY = Mathf.Clamp(offset.y + (bounds.center.y - view.center.y), 0f, maxY);
            var targetX = offset.x;
            if (bounds.xMin < view.xMin || bounds.xMax > view.xMax)
                targetX = Mathf.Clamp(offset.x + (bounds.center.x - view.center.x), 0f, maxX);
            scroll.scrollOffset = new Vector2(targetX, targetY);
            return true;
        }

        private void ApplyPingToAsset(string path, int instanceId)
        {
            var row = FindVisibleAssetRow(path, instanceId);
            if (row == null) return;
            var target = ActiveIconSize <= 16f ? FindTreeItemContainer(row) ?? row : row;
            ApplyPingToVisual(target);
        }

        private void ApplyPingToVisual(VisualElement element)
        {
            if (element == null || element.panel == null) return;
            if (_pingRow != null) _pingRow.RemoveFromClassList("utkp-pb-ping");
            _pingRow = element;
            _pingRow.AddToClassList("utkp-pb-ping");
            var version = ++_pingVersion;
            _overlay.schedule.Execute(() =>
            {
                if (_disposed || version != _pingVersion) return;
                if (_pingRow != null) _pingRow.RemoveFromClassList("utkp-pb-ping");
                _pingRow = null;
            }).ExecuteLater(900);
        }

        internal static bool EnsureAttached(EditorWindow window)
        {
            if (Views.TryGetValue(window, out var existing))
            {
                if (existing._overlay.panel != null) return true;
                existing.Dispose();
            }

            try
            {
                var view = new ProjectBrowserRewriteView(window);
                Views[window] = view;
                return true;
            }
            catch (Exception exception)
            {
                var rootVisualElement = window.rootVisualElement;
                for (var i = rootVisualElement.childCount - 1; i >= 0; i--)
                {
                    var child = rootVisualElement[i];
                    if (child.name == "utkp-project-browser-rewrite") child.RemoveFromHierarchy();
                }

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
            try
            {
                var info = PackageInfo.FindForAssetPath(path);
                if (info == null) return true;
                if (info.type == "module") return false;
                if (info.type == "feature" && info.source != PackageSource.Embedded) return false;
                return !(Reflect.For(info).Property("hideInEditor").TryGet<bool>(out var hidden) && hidden);
            }
            catch (Exception)
            {
                return true;
            }
        }

        private void RefreshPackageRegistry()
        {
            _packagesByName.Clear();
            try
            {
                foreach (var package in PackageInfo.GetAllRegisteredPackages())
                {
                    if (package == null || string.IsNullOrEmpty(package.name)) continue;
                    _packagesByName[package.name] = package;
                }
            }
            catch (Exception)
            {
                // Package manager information is best-effort.
            }
        }

        private static PackageInfo[] GetVisiblePackages(bool skipHiddenPackages)
        {
            if (PackageManagerUtilityType != null)
            {
                try
                {
                    if (Reflect.For(PackageManagerUtilityType).Method("GetAllVisiblePackages", skipHiddenPackages)
                        .TryInvoke<PackageInfo[]>(out var packages) && packages != null)
                        return packages;
                }
                catch (Exception)
                {
                    // Fall back to the public package list below.
                }
            }

            try
            {
                return PackageInfo.GetAllRegisteredPackages()
                    .Where(package => package != null && package.type != "module" &&
                                      !(package.type == "feature" && package.source != PackageSource.Embedded))
                    .Where(package => !skipHiddenPackages ||
                                      !(Reflect.For(package).Property("hideInEditor").TryGet<bool>(out var hidden) &&
                                        hidden))
                    .OrderBy(package =>
                        string.IsNullOrEmpty(package.displayName) ? package.name : package.displayName,
                        StringComparer.InvariantCultureIgnoreCase)
                    .ToArray();
            }
            catch (Exception)
            {
                return Array.Empty<PackageInfo>();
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
            CaptureTreeExpansion();
            CaptureAssetTreeExpansion();
            CancelInlineRename();
            SaveViewState();
            _pendingContextMenu = null;
            _disposed = true;
            CancelLifetime();
            UnsubscribeLocalization();
            _window.rootVisualElement.UnregisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);
            _window.rootVisualElement.UnregisterCallback<WheelEvent>(OnWindowWheel, TrickleDown.TrickleDown);
            UnregisterRootDragCallbacks();
            _treeLineRefreshQueued = false;
            _refreshQueued = false;
            EditorApplication.projectChanged -= OnProjectChanged;
            Selection.selectionChanged -= OnSelectionChanged;
            Events.registeredPackages -= OnRegisteredPackages;
            if (Views.TryGetValue(_window, out var view) && ReferenceEquals(view, this)) Views.Remove(_window);
            _rows.Clear();
        }

        private void Dispose()
        {
            if (_disposed) return;
            CaptureTreeExpansion();
            CaptureAssetTreeExpansion();
            SaveViewState();
            _pendingContextMenu = null;
            _disposed = true;
            CancelLifetime();
            CancelInlineRename();
            UnsubscribeLocalization();
            _window.rootVisualElement.UnregisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);
            _window.rootVisualElement.UnregisterCallback<WheelEvent>(OnWindowWheel, TrickleDown.TrickleDown);
            UnregisterRootDragCallbacks();
            _refreshQueued = false;
            _treeLineRefreshQueued = false;
            EditorApplication.projectChanged -= OnProjectChanged;
            Selection.selectionChanged -= OnSelectionChanged;
            Events.registeredPackages -= OnRegisteredPackages;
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
            _subAssetCache.Clear();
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

        private void SaveViewState()
        {
            try
            {
                var state = new ViewState
                {
                    CurrentFolder = _currentFolder,
                    SelectedPath = _selectedPath,
                    SelectedInstanceId = _selectedInstanceId,
                    SelectionAnchorPath = _selectionAnchorPath,
                    SelectionAnchorInstanceId = _selectionAnchorInstanceId,
                    SelectedTreeFolder = _selectedTreeFolder,
                    TreePaneActive = _treePaneActive,
                    ActiveTagId = _activeTagId,
                    SearchText = _searchText,
                    TypeFilter = _typeFilter,
                    LabelFilter = _labelFilter,
                    LogFilter = _logFilter,
                    SearchScope = _searchScope,
                    FolderHistoryIndex = _folderHistoryIndex
                };
                state.FolderHistory.AddRange(_folderHistory);
                WindowStates[_window.GetInstanceID()] = state;
            }
            catch (Exception)
            {
                // View state persistence is best-effort.
            }
        }

        private void RestoreViewState()
        {
            if (!WindowStates.TryGetValue(_window.GetInstanceID(), out var state) || state == null)
            {
                _currentFolder = ResolveInitialFolder();
                _folderHistory.Add(_currentFolder);
                _folderHistoryIndex = 0;
                return;
            }

            var folder = state.CurrentFolder;
            if (string.IsNullOrEmpty(folder) || !FolderExists(folder) ||
                (_skipHiddenPackages && IsHiddenPackagePath(folder)))
                folder = ResolveInitialFolder();
            _currentFolder = folder;
            _selectedPath = state.SelectedPath ?? string.Empty;
            _selectedInstanceId = state.SelectedInstanceId;
            _selectionAnchorPath = state.SelectionAnchorPath ?? string.Empty;
            _selectionAnchorInstanceId = state.SelectionAnchorInstanceId;
            _selectedTreeFolder = state.SelectedTreeFolder ?? string.Empty;
            _treePaneActive = state.TreePaneActive;
            _activeTagId = state.ActiveTagId ?? string.Empty;
            _searchText = state.SearchText ?? string.Empty;
            _typeFilter = state.TypeFilter ?? string.Empty;
            _labelFilter = state.LabelFilter ?? string.Empty;
            _logFilter = state.LogFilter ?? string.Empty;
            _searchScope = state.SearchScope;
            if (!string.IsNullOrEmpty(_selectedPath) && !AssetDatabase.IsValidFolder(_selectedPath) &&
                !File.Exists(ToAbsolutePath(_selectedPath)))
            {
                _selectedPath = string.Empty;
                _selectedInstanceId = 0;
                _selectionAnchorPath = string.Empty;
                _selectionAnchorInstanceId = 0;
            }

            if (_treePaneActive && (string.IsNullOrEmpty(_selectedTreeFolder) || !FolderExists(_selectedTreeFolder)))
            {
                _treePaneActive = false;
                _selectedTreeFolder = string.Empty;
            }

            _folderHistory.Clear();
            foreach (var path in state.FolderHistory)
            {
                if (string.IsNullOrEmpty(path) || !FolderExists(path)) continue;
                _folderHistory.Add(path);
            }

            if (_folderHistory.Count == 0) _folderHistory.Add(_currentFolder);
            _folderHistoryIndex = state.FolderHistoryIndex >= 0 &&
                                  state.FolderHistoryIndex < _folderHistory.Count
                ? state.FolderHistoryIndex
                : _folderHistory.Count - 1;
        }

        private void OnProjectChanged()
        {
            if (_disposed || _refreshQueued) return;
            _refreshQueued = true;
            DeferredRefreshAsync().Forget();
        }

        private async UniTaskVoid DeferredRefreshAsync()
        {
            try
            {
                await UniTask.Yield(PlayerLoopTiming.Update, _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                _refreshQueued = false;
                return;
            }

            DeferredRefresh();
        }

        private void OnRegisteredPackages(PackageRegistrationEventArgs args)
        {
            if (_disposed) return;
            RefreshPackageRegistry();
            _subFolders.Clear();
            _folderDisplayNames.Clear();
            _subAssetCache.Clear();
            if (_skipHiddenPackages && IsHiddenPackagePath(_currentFolder))
            {
                _currentFolder = "Assets";
                _selectedPath = string.Empty;
                _selectedInstanceId = 0;
            }

            ReloadDecorationData();
            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
        }

        private void DeferredRefresh()
        {
            _refreshQueued = false;
            if (_disposed) return;
            RefreshPackageRegistry();
            _subFolders.Clear();
            _folderDisplayNames.Clear();
            _folderIcons.Clear();
            _folderOverlayIcons.Clear();
            _folderPackageHighlights.Clear();
            _subAssetCache.Clear();
            ReloadDecorationData();
            if (!Directory.Exists(ToAbsolutePath(_currentFolder)) ||
                (_skipHiddenPackages && IsHiddenPackagePath(_currentFolder))) _currentFolder = "Assets";

            RefreshTree();
            RefreshAssets();
        }

        private void SpreadRefresh()
        {
            RefreshPackageRegistry();
            _subFolders.Clear();
            _folderDisplayNames.Clear();
            _folderIcons.Clear();
            _folderOverlayIcons.Clear();
            _folderPackageHighlights.Clear();
            _subAssetCache.Clear();
            ReloadDecorationData();
            RefreshTree();
            RefreshAssets();
        }

        private static bool IsHiddenPackagePath(string path)
        {
            return path.StartsWith("Packages/", StringComparison.Ordinal) && !IsInVisiblePackage(path);
        }

        private void ScheduleSearch()
        {
            if (_disposed) return;
            var version = ++_searchVersion;
            RunDebouncedSearchAsync(version).Forget();
        }

        private async UniTaskVoid RunDebouncedSearchAsync(int version)
        {
            try
            {
                await UniTask.Delay(180, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || version != _searchVersion) return;
            RefreshAssets();
        }

        private float ActiveIconSize => IsSearching ? _searchIconSize : _browseIconSize;

        private void SetActiveIconSize(float value)
        {
            var size = Mathf.Clamp(Mathf.Round(value), MinIconSize, MaxIconSize);
            var changed = !Mathf.Approximately(size, ActiveIconSize);
            if (IsSearching)
            {
                _searchIconSize = size;
                EditorPrefs.SetFloat(SearchIconSizePrefsPrefix + ProjectRoot.GetHashCode(), size);
            }
            else
            {
                _browseIconSize = size;
                EditorPrefs.SetFloat(BrowseIconSizePrefsPrefix + ProjectRoot.GetHashCode(), size);
            }

            if (_iconSizeSlider != null) _iconSizeSlider.SetValueWithoutNotify(size);
            if (changed) RefreshAssets();
        }

        private void OnWindowWheel(WheelEvent evt)
        {
            if (_disposed || _renameField != null) return;
            if (!evt.ctrlKey && !evt.commandKey) return;
            var delta = evt.delta.y;
            if (Mathf.Approximately(delta, 0f)) return;
            evt.StopPropagation();
            evt.PreventDefault();
            var direction = delta > 0f ? -1f : 1f;
            SetActiveIconSize(ActiveIconSize + direction * IconSizeWheelStep);
        }

        private int FindVisibleEntryIndex() => FindVisibleEntryIndex(_selectedPath);

        private int FindVisibleEntryIndex(string path)
        {
            if (_visibleEntries.Count == 0 || string.IsNullOrEmpty(path)) return -1;
            for (var i = 0; i < _visibleEntries.Count; i++)
            {
                if (string.Equals(_visibleEntries[i].Path, path, StringComparison.Ordinal))
                    return i;
            }

            return -1;
        }

        private bool SelectVisibleEntry(int index)
        {
            if (_disposed || index < 0 || index >= _visibleEntries.Count) return false;
            var entry = _visibleEntries[index];
            var asset = LoadAssetObject(entry.Path, entry.IsFolder);
            var instanceId = asset != null ? asset.GetInstanceID() : 0;
            _selectionAnchorPath = entry.Path;
            _selectionAnchorInstanceId = instanceId;
            ApplyAssetSelection(asset != null ? new List<Object> { asset } : new List<Object>(), asset,
                entry.Path, instanceId);
            return true;
        }

        private void SelectAllVisibleAssets()
        {
            if (_disposed || _visibleEntries.Count == 0) return;
            var objects = new List<Object>();
            var firstEntry = _visibleEntries[0];
            Object? firstAsset = null;
            foreach (var entry in _visibleEntries)
            {
                var asset = LoadAssetObject(entry.Path, entry.IsFolder);
                if (asset == null) continue;
                if (firstAsset == null)
                {
                    firstAsset = asset;
                    firstEntry = entry;
                }

                if (!objects.Contains(asset)) objects.Add(asset);
            }

            if (objects.Count == 0 || firstAsset == null) return;
            var firstId = firstAsset.GetInstanceID();
            _selectionAnchorPath = firstEntry.Path;
            _selectionAnchorInstanceId = firstId;
            ApplyAssetSelection(objects, firstAsset, firstEntry.Path, firstId);
        }

        private void NavigateToParentFolder()
        {
            if (_disposed) return;
            var folder = (_currentFolder ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            var slash = folder.LastIndexOf('/');
            if (slash <= 0) return;
            var parent = folder.Substring(0, slash);
            if (!Directory.Exists(ToAbsolutePath(parent))) return;
            SelectFolder(parent);
        }

        private bool IsFocusInside(VisualElement root)
        {
            var focused = _window.rootVisualElement.focusController?.focusedElement as VisualElement;
            for (var current = focused; current != null; current = current.parent)
            {
                if (ReferenceEquals(current, root)) return true;
            }

            return false;
        }

        private bool TryMoveKeyboardSelection(KeyCode keyCode)
        {
            if (_visibleEntries.Count == 0) return false;
            if (IsFocusInside(_folderTree) || IsFocusInside(_iconSizeSlider)) return false;
            if (ActiveIconSize <= 16f)
            {
                if (keyCode != KeyCode.UpArrow && keyCode != KeyCode.DownArrow) return false;
                if (IsFocusInside(_assetTree)) return false;
                var current = FindVisibleEntryIndex();
                var delta = keyCode == KeyCode.DownArrow ? 1 : -1;
                var next = current < 0
                    ? (delta > 0 ? 0 : _visibleEntries.Count - 1)
                    : Mathf.Clamp(current + delta, 0, _visibleEntries.Count - 1);
                return SelectVisibleEntry(next);
            }

            if (_rows.Count == 0) return false;
            var currentIndex = _rows.FindIndex(row =>
                string.Equals(row.Path, _selectedPath, StringComparison.Ordinal) &&
                (_selectedInstanceId == 0 || row.InstanceId == _selectedInstanceId));
            if (currentIndex < 0) return SelectVisibleEntry(0);

            var targetIndex = -1;
            if (keyCode == KeyCode.LeftArrow)
            {
                targetIndex = currentIndex - 1;
            }
            else if (keyCode == KeyCode.RightArrow)
            {
                targetIndex = currentIndex + 1;
            }
            else if (keyCode == KeyCode.UpArrow || keyCode == KeyCode.DownArrow)
            {
                var currentBounds = _rows[currentIndex].Row.worldBound;
                if (float.IsNaN(currentBounds.width) || float.IsNaN(currentBounds.height) ||
                    currentBounds.width <= 0f || currentBounds.height <= 0f) return false;
                var currentCenter = currentBounds.center;
                var bestRowDistance = float.MaxValue;
                var targetCenterY = 0f;
                foreach (var row in _rows)
                {
                    var bounds = row.Row.worldBound;
                    if (float.IsNaN(bounds.width) || float.IsNaN(bounds.height) ||
                        bounds.width <= 0f || bounds.height <= 0f) continue;
                    var centerY = bounds.center.y;
                    if (keyCode == KeyCode.UpArrow ? centerY >= currentCenter.y - 0.5f : centerY <= currentCenter.y + 0.5f)
                        continue;
                    var distance = Mathf.Abs(centerY - currentCenter.y);
                    if (distance >= bestRowDistance) continue;
                    bestRowDistance = distance;
                    targetCenterY = centerY;
                }

                if (bestRowDistance == float.MaxValue) return false;
                var bestColumnDistance = float.MaxValue;
                for (var i = 0; i < _rows.Count; i++)
                {
                    var bounds = _rows[i].Row.worldBound;
                    if (float.IsNaN(bounds.width) || float.IsNaN(bounds.height) ||
                        bounds.width <= 0f || bounds.height <= 0f) continue;
                    if (Mathf.Abs(bounds.center.y - targetCenterY) > 1f) continue;
                    var distance = Mathf.Abs(bounds.center.x - currentCenter.x);
                    if (distance >= bestColumnDistance) continue;
                    bestColumnDistance = distance;
                    targetIndex = i;
                }
            }

            if (targetIndex < 0 || targetIndex >= _visibleEntries.Count) return false;
            return SelectVisibleEntry(targetIndex);
        }

        private bool IsSearching =>
            !string.IsNullOrWhiteSpace(_searchText) || _typeFilter.Length != 0 ||
            _labelFilter.Length != 0 || _logFilter.Length != 0;

        private void SelectFolder(string folder, bool fromTree = false)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (!Directory.Exists(ToAbsolutePath(folder))) return;

            var folderChanged = !string.Equals(_currentFolder, folder, StringComparison.Ordinal);
            if (IsSearching) ClearSearchFields();
            _activeTagId = string.Empty;
            _currentFolder = folder;
            if (!_navigatingHistory && folderChanged) RecordFolderHistory(folder);
            _selectedPath = string.Empty;
            _selectionAnchorPath = string.Empty;
            _selectionAnchorInstanceId = 0;
            _treePaneActive = fromTree;
            _selectedTreeFolder = fromTree && IsRealDirectoryPath(folder) ? folder : string.Empty;
            _selectedInstanceId = 0;
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder);
            if (folderObject != null) SetInternalSelection(folderObject);
            if (!fromTree) SyncTreeSelection(folder);
            RefreshAssets();
        }

        private void RecordFolderHistory(string folder)
        {
            if (_folderHistoryIndex < _folderHistory.Count - 1)
                _folderHistory.RemoveRange(_folderHistoryIndex + 1, _folderHistory.Count - _folderHistoryIndex - 1);
            if (_folderHistory.Count == 0 ||
                !string.Equals(_folderHistory[_folderHistory.Count - 1], folder, StringComparison.Ordinal))
                _folderHistory.Add(folder);
            if (_folderHistory.Count > 50)
            {
                _folderHistory.RemoveAt(0);
                _folderHistoryIndex = _folderHistory.Count - 1;
            }
            else
            {
                _folderHistoryIndex = _folderHistory.Count - 1;
            }

            UpdateNavigationButtons();
        }

        private void NavigateHistory(int delta)
        {
            var nextIndex = _folderHistoryIndex + delta;
            if (nextIndex < 0 || nextIndex >= _folderHistory.Count) return;
            var folder = _folderHistory[nextIndex];
            if (!Directory.Exists(ToAbsolutePath(folder)))
            {
                _folderHistory.RemoveAt(nextIndex);
                if (nextIndex < _folderHistoryIndex) _folderHistoryIndex--;
                UpdateNavigationButtons();
                return;
            }

            _folderHistoryIndex = nextIndex;
            _navigatingHistory = true;
            try
            {
                SelectFolder(folder);
            }
            finally
            {
                _navigatingHistory = false;
            }

            UpdateNavigationButtons();
        }

        private void UpdateNavigationButtons()
        {
            if (_backButton != null) _backButton.SetEnabled(_folderHistoryIndex > 0);
            if (_forwardButton != null)
                _forwardButton.SetEnabled(_folderHistoryIndex >= 0 &&
                                          _folderHistoryIndex < _folderHistory.Count - 1);
        }

        private void ClearSearchFields()
        {
            _searchField.SetValueWithoutNotify(string.Empty);
            _searchText = string.Empty;
            _typeFilter = string.Empty;
            _labelFilter = string.Empty;
            _logFilter = string.Empty;
            _searchScope = SearchScope.All;
            _selectedInstanceId = 0;
        }

        private void RefreshTree()
        {
            if (_disposed) return;
            ApplyTreeBackgroundPreference();
            CaptureTreeExpansion();
            _folderIds.Clear();
            _nextFolderId = 1;
            _favoritesRootId = 0;
            _tagsRootId = 0;
            _tagNodeIds.Clear();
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
                    Saved = saved,
                    TreeId = savedId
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
                    FavoriteIsFolder = favorite.isFolder,
                    TreeId = favoriteNodeId
                }));
            }

            var favoritesId = _nextFolderId++;
            _favoritesRootId = favoritesId;
            roots.Add(new TreeViewItemData<FolderNode>(favoritesId, new FolderNode
            {
                Path = "favorites",
                IsFavoritesRoot = true,
                TreeId = favoritesId
            }, favoriteChildren));

            var tagChildren = new List<TreeViewItemData<FolderNode>>();
            foreach (var tag in ProjectTagStore.GetTags())
            {
                var tagNodeId = _nextFolderId++;
                _tagNodeIds[tag.Id] = tagNodeId;
                var items = new List<(string Path, bool IsFolder, string Guid)>();
                foreach (var guid in ProjectTagStore.GetGuidsForTag(tag.Id))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(path)) continue;
                    var isFolder = AssetDatabase.IsValidFolder(path);
                    if (isFolder)
                    {
                        if (!Directory.Exists(ToAbsolutePath(path))) continue;
                    }
                    else if (AssetDatabase.LoadMainAssetAtPath(path) == null ||
                             !File.Exists(ToAbsolutePath(path))) continue;
                    items.Add((path, isFolder, guid));
                }

                items.Sort((left, right) =>
                {
                    if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;
                    var compare = EditorUtility.NaturalCompare(
                        GetAssetDisplayName(left.Path, left.IsFolder),
                        GetAssetDisplayName(right.Path, right.IsFolder));
                    return compare != 0
                        ? compare
                        : string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
                });
                var itemChildren = new List<TreeViewItemData<FolderNode>>();
                foreach (var item in items)
                {
                    var itemId = _nextFolderId++;
                    itemChildren.Add(new TreeViewItemData<FolderNode>(itemId, new FolderNode
                    {
                        Path = "tagged:" + tag.Id + ":" + item.Guid,
                        IsTaggedItem = true,
                        TagId = tag.Id,
                        TaggedPath = item.Path,
                        TaggedIsFolder = item.IsFolder,
                        DisplayName = GetAssetDisplayName(item.Path, item.IsFolder),
                        TreeId = itemId
                    }));
                }

                tagChildren.Add(new TreeViewItemData<FolderNode>(tagNodeId, new FolderNode
                {
                    Path = "tag:" + tag.Id,
                    IsTagNode = true,
                    TagId = tag.Id,
                    DisplayName = tag.Name,
                    TreeId = tagNodeId
                }, itemChildren));
            }

            var tagsId = _nextFolderId++;
            _tagsRootId = tagsId;
            roots.Add(new TreeViewItemData<FolderNode>(tagsId, new FolderNode
            {
                Path = "tags",
                IsTagsRoot = true,
                DisplayName = "label.project_tag.root".S(),
                TreeId = tagsId
            }, tagChildren));

            roots.Add(BuildFolderNode("Assets"));
            if (Directory.Exists(Path.Combine(ProjectRoot, "Packages")) ||
                GetVisiblePackages(false).Length > 0)
                roots.Add(BuildFolderNode("Packages"));

            _folderTree.SetRootItems(roots);
            _folderTree.Rebuild();
            _restoringTreeExpansion = true;
            try
            {
                if (_hasStoredTreeExpansion)
                {
                    foreach (var pair in _folderIds.OrderBy(pair => pair.Key.Length))
                    {
                        if (string.Equals(pair.Key, "favorites", StringComparison.OrdinalIgnoreCase)) continue;
                        if (_expandedFolders.Contains(pair.Key))
                            _folderTree.ExpandItem(pair.Value, false);
                    }
                }

                if (_favoritesRootId > 0 && _favoritesExpanded)
                    _folderTree.ExpandItem(_favoritesRootId, false);
                if (_tagsRootId > 0 && _tagsExpanded)
                    _folderTree.ExpandItem(_tagsRootId, false);
                foreach (var pair in _tagNodeIds)
                {
                    if (!_collapsedTags.Contains(pair.Key))
                        _folderTree.ExpandItem(pair.Value, false);
                }
            }
            finally
            {
                _restoringTreeExpansion = false;
            }

            if (!string.IsNullOrEmpty(_activeTagId) &&
                _tagNodeIds.TryGetValue(_activeTagId, out var activeTagNodeId))
            {
                _syncingTreeSelection = true;
                try
                {
                    _folderTree.SetSelectionByIdWithoutNotify(new[] { activeTagNodeId });
                }
                finally
                {
                    _syncingTreeSelection = false;
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(_activeTagId)) _activeTagId = string.Empty;
                SyncTreeSelection(_currentFolder, !_hasStoredTreeExpansion);
            }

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
                    TreeId = nodeId,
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
            _folderDisplayNames.TryGetValue(folder, out var displayName);
            return new TreeViewItemData<FolderNode>(id,
                new FolderNode { Path = folder, DisplayName = displayName ?? string.Empty, TreeId = id }, children);
        }

        private void SyncTreeSelection(string folder, bool expandAncestors = true)
        {
            if (!_folderIds.TryGetValue(folder, out var id)) return;
            _syncingTreeSelection = true;
            try
            {
                if (expandAncestors)
                {
                    _restoringTreeExpansion = true;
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
                    }
                    finally
                    {
                        _restoringTreeExpansion = false;
                    }
                }

                _folderTree.SetSelectionByIdWithoutNotify(new[] { id });
            }
            finally
            {
                _syncingTreeSelection = false;
            }
        }

        private void LoadExpandedFolders()
        {
            try
            {
                var key = TreeExpansionPrefsPrefix + ProjectRoot.GetHashCode();
                _hasStoredTreeExpansion = EditorPrefs.HasKey(key);
                if (!_hasStoredTreeExpansion) return;
                var json = EditorPrefs.GetString(key, string.Empty);
                if (string.IsNullOrEmpty(json)) return;
                var collection = JsonUtility.FromJson<ExpandedFolderCollection>(json);
                if (collection?.paths == null) return;
                foreach (var path in collection.paths)
                    if (!string.IsNullOrEmpty(path)) _expandedFolders.Add(path);
            }
            catch (Exception)
            {
                // Ignore malformed expansion state.
            }
        }

        private void CaptureTreeExpansion()
        {
            if (_disposed || _restoringTreeExpansion || _folderIds.Count == 0) return;
            try
            {
                if (_favoritesRootId > 0)
                {
                    var expanded = _folderTree.IsExpanded(_favoritesRootId);
                    if (expanded != _favoritesExpanded)
                    {
                        _favoritesExpanded = expanded;
                        EditorPrefs.SetBool(FavoritesExpandedPrefsPrefix + ProjectRoot.GetHashCode(), expanded);
                    }
                }

                if (_tagsRootId > 0)
                {
                    var tagsExpanded = _folderTree.IsExpanded(_tagsRootId);
                    if (tagsExpanded != _tagsExpanded)
                    {
                        _tagsExpanded = tagsExpanded;
                        EditorPrefs.SetBool(TagsExpandedPrefsPrefix + ProjectRoot.GetHashCode(), tagsExpanded);
                    }
                }

                var collapsedChanged = false;
                foreach (var pair in _tagNodeIds)
                {
                    var expanded = _folderTree.IsExpanded(pair.Value);
                    if (expanded) collapsedChanged |= _collapsedTags.Remove(pair.Key);
                    else collapsedChanged |= _collapsedTags.Add(pair.Key);
                }

                if (collapsedChanged) PersistCollapsedTags();

                var current = new HashSet<string>(_expandedFolders, StringComparer.OrdinalIgnoreCase);
                foreach (var pair in _folderIds)
                {
                    if (string.Equals(pair.Key, "favorites", StringComparison.OrdinalIgnoreCase)) continue;
                    if (_folderTree.IsExpanded(pair.Value)) current.Add(pair.Key);
                    else current.Remove(pair.Key);
                }

                if (current.SetEquals(_expandedFolders)) return;
                _expandedFolders.Clear();
                foreach (var path in current) _expandedFolders.Add(path);
                PersistExpandedFolders();
            }
            catch (Exception)
            {
                // Expansion persistence is best-effort.
            }
        }

        private void LoadCollapsedTags()
        {
            _collapsedTags.Clear();
            try
            {
                var raw = EditorPrefs.GetString(CollapsedTagsPrefsPrefix + ProjectRoot.GetHashCode(), string.Empty);
                if (string.IsNullOrEmpty(raw)) return;
                foreach (var id in raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    _collapsedTags.Add(id);
            }
            catch (Exception)
            {
                _collapsedTags.Clear();
            }
        }

        private void PersistCollapsedTags()
        {
            try
            {
                EditorPrefs.SetString(CollapsedTagsPrefsPrefix + ProjectRoot.GetHashCode(),
                    string.Join(",", _collapsedTags));
            }
            catch (Exception)
            {
                // Saving tag expansion state is best-effort.
            }
        }

        private void PersistExpandedFolders()
        {
            try
            {
                var key = TreeExpansionPrefsPrefix + ProjectRoot.GetHashCode();
                EditorPrefs.SetString(key, JsonUtility.ToJson(new ExpandedFolderCollection
                {
                    paths = _expandedFolders.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray()
                }));
                _hasStoredTreeExpansion = true;
            }
            catch (Exception)
            {
                // Saving expansion state is best-effort.
            }
        }

        private VisualElement MakeTreeItem()
        {
            var row = new VisualElement();
            _treeItemRows.Add(row);
            row.AddToClassList("utkp-pb-tree-row");
            row.Add(CreateTintLayer("markerTint"));
            row.Add(CreateTintLayer("packageTint"));
            row.Add(CreateStripeLayer("packageStripeLeft", false));
            row.Add(CreateIconHost());
            var label = new Label { name = "nameLabel" };
            label.AddToClassList("utkp-pb-tree-label");
            row.Add(label);

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0 || evt.clickCount < 2) return;
                if (row.userData is FolderNode node) ActivateTreeFolderNode(node);
            });
            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (row.userData is FolderNode node && !node.IsSaved && !node.IsFavoritesRoot &&
                    !node.IsPathFavorite && !node.IsTagsRoot && !node.IsTagNode && !node.IsTaggedItem)
                    BeginDragCandidate(node.Path, true, evt.position);
            });
            return row;
        }

        private void BindTreeItem(VisualElement element, int index)
        {
            var node = _folderTree.GetItemDataForIndex<FolderNode>(index);
            element.userData = node;
            var label = element.Q<Label>("nameLabel");
            var iconHost = element.Q<VisualElement>("iconHost");
            if (node == null || label == null || iconHost == null) return;
            element.tooltip = node.Path;
            Texture? baseIcon = null;
            var decorationPath = string.Empty;
            var guid = string.Empty;
            var isFolder = false;
            Color? iconTint = null;
            if (node.IsFavoritesRoot)
            {
                baseIcon = EditorGUIUtility.IconContent("Favorite")?.image;
                label.text = "label.project_favorite.root".S();
            }
            else if (node.IsTagsRoot)
            {
                baseIcon = EditorGUIUtility.IconContent("FilterByLabel")?.image;
                label.text = "label.project_tag.root".S();
            }
            else if (node.IsTagNode)
            {
                var tag = ProjectTagStore.FindTag(node.TagId);
                baseIcon = EditorGUIUtility.IconContent("FilterByLabel")?.image;
                label.text = tag?.Name ?? "Tag";
                if (tag != null) iconTint = tag.Color;
            }
            else if (node.IsTaggedItem)
            {
                decorationPath = node.TaggedPath;
                guid = AssetDatabase.AssetPathToGUID(node.TaggedPath);
                isFolder = node.TaggedIsFolder;
                baseIcon = isFolder
                    ? GetFolderIcon(node.TaggedPath)
                    : GetFileIcon(node.TaggedPath, LoadAssetObject(node.TaggedPath, false));
                label.text = string.IsNullOrEmpty(node.DisplayName)
                    ? Path.GetFileName(node.TaggedPath)
                    : node.DisplayName;
            }
            else if (node.IsPathFavorite)
            {
                decorationPath = node.FavoritePath;
                guid = AssetDatabase.AssetPathToGUID(node.FavoritePath);
                isFolder = node.FavoriteIsFolder;
                baseIcon = isFolder
                    ? GetFolderIcon(node.FavoritePath)
                    : GetFileIcon(node.FavoritePath, LoadAssetObject(node.FavoritePath, false));
                var favoriteName = Path.GetFileName(node.FavoritePath);
                label.text = string.IsNullOrEmpty(favoriteName) ? node.FavoritePath : favoriteName;
            }
            else if (node.IsSaved && node.Saved != null)
            {
                baseIcon = EditorGUIUtility.IconContent("Search Icon")?.image;
                label.text = node.Saved.name;
            }
            else
            {
                decorationPath = node.Path;
                guid = AssetDatabase.AssetPathToGUID(node.Path);
                isFolder = true;
                baseIcon = GetFolderIcon(node.Path);
                var name = string.IsNullOrEmpty(node.DisplayName) ? Path.GetFileName(node.Path) : node.DisplayName;
                label.text = string.IsNullOrEmpty(name) ? node.Path : name;
            }

            ConfigureIconHost(iconHost, baseIcon, decorationPath, isFolder, guid, 16f, false);
            if (iconTint.HasValue)
            {
                var baseImage = iconHost.Q<Image>("baseIcon");
                if (baseImage != null) baseImage.tintColor = iconTint.Value;
            }
            ApplyRowDecorations(element, decorationPath, isFolder, guid, false);
            ConfigureFolderTreeLine(element, node);
        }

        private void OnFolderTreeFoldPointerDown(PointerDownEvent evt)
        {
            if (_disposed || evt.button != 0) return;
            if (!TryGetTreeFoldTarget(evt, out var item, out var row)) return;
            if (row.userData is not FolderNode node || node.TreeId <= 0) return;
            var id = node.TreeId;
            if (_collapsingFolderIds.Contains(id))
            {
                StopFoldEvent(evt);
                return;
            }

            StopFoldEvent(evt);
            if (_folderTree.IsExpanded(id))
            {
                var items = GetSubtreeItemElements(_treeItemRows, item);
                CollapseFolderFoldAsync(id, items, (evt.modifiers & EventModifiers.Alt) != 0).Forget();
            }
            else
            {
                ExpandFolderFoldAsync(id, (evt.modifiers & EventModifiers.Alt) != 0).Forget();
            }
        }

        private void OnFolderTreeFoldMouseDown(MouseDownEvent evt)
        {
            if (_disposed || evt.button != 0) return;
            if (!TryGetTreeFoldTarget(evt, out _, out var row)) return;
            if (row.userData is not FolderNode node || node.TreeId <= 0) return;
            StopFoldEvent(evt);
        }

        private void OnAssetTreeFoldPointerDown(PointerDownEvent evt)
        {
            if (_disposed || evt.button != 0) return;
            if (!TryGetTreeFoldTarget(evt, out var item, out var row)) return;
            if (row.userData is not AssetTreeEntry entry || entry.TreeId <= 0) return;
            var id = entry.TreeId;
            if (_collapsingAssetTreeIds.Contains(id))
            {
                StopFoldEvent(evt);
                return;
            }

            StopFoldEvent(evt);
            if (_assetTree.IsExpanded(id))
            {
                var items = GetSubtreeItemElements(_assetTreeVisibleEntries.Keys, item);
                CollapseAssetTreeFoldAsync(id, items, (evt.modifiers & EventModifiers.Alt) != 0).Forget();
            }
            else
            {
                ExpandAssetTreeFoldAsync(id, (evt.modifiers & EventModifiers.Alt) != 0).Forget();
            }
        }

        private void OnAssetTreeFoldMouseDown(MouseDownEvent evt)
        {
            if (_disposed || evt.button != 0) return;
            if (!TryGetTreeFoldTarget(evt, out _, out var row)) return;
            if (row.userData is not AssetTreeEntry entry || entry.TreeId <= 0) return;
            StopFoldEvent(evt);
        }

        private static bool TryGetTreeFoldTarget(EventBase evt, out VisualElement item, out VisualElement row)
        {
            item = null!;
            row = null!;
            var current = evt.target as VisualElement;
            while (current != null)
            {
                if (current is Toggle && current.ClassListContains("unity-tree-view__item-toggle"))
                {
                    var parent = current.parent;
                    if (parent == null) return false;
                    var foundRow = parent.Q<VisualElement>(className: "utkp-pb-tree-row") ??
                                   parent.Q<VisualElement>(className: "utkp-pb-asset-tree-row");
                    if (foundRow == null) return false;
                    item = parent;
                    row = foundRow;
                    return true;
                }

                if (current.ClassListContains("unity-tree-view__item")) break;
                current = current.parent;
            }

            return false;
        }

        private static void StopFoldEvent(EventBase evt)
        {
            evt.StopImmediatePropagation();
        }

        private static float GetTreeItemIndentWidth(VisualElement item)
        {
            foreach (var child in item.Children())
            {
                if (!child.ClassListContains("unity-tree-view__item-indent")) continue;
                var width = child.layout.width;
                if (float.IsNaN(width) || width <= 0f) width = child.worldBound.width;
                if (float.IsNaN(width) || width <= 0f) return 0f;
                return width;
            }

            return 0f;
        }

        private static List<VisualElement> GetSubtreeItemElements(IEnumerable<VisualElement> rows,
            VisualElement parentItem)
        {
            var candidates = new List<VisualElement>();
            var parentIndent = GetTreeItemIndentWidth(parentItem);
            var parentY = parentItem.worldBound.yMin;
            if (float.IsNaN(parentY)) return candidates;
            foreach (var row in rows)
            {
                if (row == null || row.panel == null) continue;
                var item = FindTreeItemContainer(row);
                if (item == null || ReferenceEquals(item, parentItem) || item.panel == null) continue;
                var bounds = item.worldBound;
                if (float.IsNaN(bounds.yMin) || bounds.yMin <= parentY + 0.5f) continue;
                candidates.Add(item);
            }

            candidates.Sort((left, right) => left.worldBound.yMin.CompareTo(right.worldBound.yMin));
            var result = new List<VisualElement>();
            foreach (var item in candidates)
            {
                if (GetTreeItemIndentWidth(item) <= parentIndent + 0.5f) break;
                result.Add(item);
            }

            return result;
        }

        private VisualElement? FindFolderTreeItem(int id)
        {
            foreach (var row in _treeItemRows)
            {
                if (row == null || row.userData is not FolderNode node || node.TreeId != id) continue;
                return FindTreeItemContainer(row);
            }

            return null;
        }

        private VisualElement? FindAssetTreeItem(int id)
        {
            foreach (var pair in _assetTreeVisibleEntries)
            {
                if (pair.Value == null || pair.Value.TreeId != id) continue;
                return FindTreeItemContainer(pair.Key);
            }

            return null;
        }

        private List<VisualElement> CollectFolderSubtreeItems(int id)
        {
            var parentItem = FindFolderTreeItem(id);
            return parentItem != null
                ? GetSubtreeItemElements(_treeItemRows, parentItem)
                : new List<VisualElement>();
        }

        private List<VisualElement> CollectAssetTreeSubtreeItems(int id)
        {
            var parentItem = FindAssetTreeItem(id);
            return parentItem != null
                ? GetSubtreeItemElements(_assetTreeVisibleEntries.Keys, parentItem)
                : new List<VisualElement>();
        }

        private async UniTaskVoid ExpandFolderFoldAsync(int id, bool expandAllChildren)
        {
            if (_disposed) return;
            _folderTree.ExpandItem(id, expandAllChildren);
            var items = CollectFolderSubtreeItems(id);
            if (items.Count > 0)
            {
                foreach (var item in items) item.AddToClassList("utkp-pb-fold-item--entering");
                try
                {
                    await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            else
            {
                try
                {
                    await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_disposed || !_folderTree.IsExpanded(id)) return;
                items = CollectFolderSubtreeItems(id);
                if (items.Count == 0) return;
                foreach (var item in items) item.AddToClassList("utkp-pb-fold-item--entering");
                try
                {
                    await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            if (_disposed || !_folderTree.IsExpanded(id)) return;
            foreach (var item in items) item.RemoveFromClassList("utkp-pb-fold-item--entering");
            ScheduleTreeLineRefresh();
        }

        private async UniTaskVoid ExpandAssetTreeFoldAsync(int id, bool expandAllChildren)
        {
            if (_disposed) return;
            _assetTree.ExpandItem(id, expandAllChildren);
            var items = CollectAssetTreeSubtreeItems(id);
            if (items.Count > 0)
            {
                foreach (var item in items) item.AddToClassList("utkp-pb-fold-item--entering");
                try
                {
                    await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            else
            {
                try
                {
                    await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_disposed || !_assetTree.IsExpanded(id)) return;
                items = CollectAssetTreeSubtreeItems(id);
                if (items.Count == 0) return;
                foreach (var item in items) item.AddToClassList("utkp-pb-fold-item--entering");
                try
                {
                    await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            if (_disposed || !_assetTree.IsExpanded(id)) return;
            foreach (var item in items) item.RemoveFromClassList("utkp-pb-fold-item--entering");
            ScheduleTreeLineRefresh();
        }

        private async UniTaskVoid CollapseFolderFoldAsync(int id, List<VisualElement> items, bool collapseChildren)
        {
            if (!_collapsingFolderIds.Add(id)) return;
            try
            {
                foreach (var item in items)
                {
                    item.RemoveFromClassList("utkp-pb-fold-item--entering");
                    item.AddToClassList("utkp-pb-fold-item--leaving");
                }

                try
                {
                    await UniTask.Delay(120, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_disposed) return;
                if (_folderTree.IsExpanded(id)) _folderTree.CollapseItem(id, collapseChildren);
                ScheduleTreeLineRefresh();
            }
            finally
            {
                foreach (var item in items)
                {
                    item.RemoveFromClassList("utkp-pb-fold-item--entering");
                    item.RemoveFromClassList("utkp-pb-fold-item--leaving");
                }

                _collapsingFolderIds.Remove(id);
            }
        }

        private async UniTaskVoid CollapseAssetTreeFoldAsync(int id, List<VisualElement> items, bool collapseChildren)
        {
            if (!_collapsingAssetTreeIds.Add(id)) return;
            try
            {
                foreach (var item in items)
                {
                    item.RemoveFromClassList("utkp-pb-fold-item--entering");
                    item.AddToClassList("utkp-pb-fold-item--leaving");
                }

                try
                {
                    await UniTask.Delay(120, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_disposed) return;
                if (_assetTree.IsExpanded(id)) _assetTree.CollapseItem(id, collapseChildren);
                ScheduleTreeLineRefresh();
            }
            finally
            {
                foreach (var item in items)
                {
                    item.RemoveFromClassList("utkp-pb-fold-item--entering");
                    item.RemoveFromClassList("utkp-pb-fold-item--leaving");
                }

                _collapsingAssetTreeIds.Remove(id);
            }
        }

        private void OnTreeSelectedIndicesChanged(IEnumerable<int> indices)
        {
            if (_syncingTreeSelection || _disposed) return;
            var index = indices.DefaultIfEmpty(-1).First();
            if (index < 0) return;
            var node = _folderTree.GetItemDataForIndex<FolderNode>(index);
            if (node == null || node.IsFavoritesRoot || node.IsTagsRoot) return;
            _treePaneActive = true;
            _selectedTreeFolder = !node.IsPathFavorite && !node.IsSaved && !node.IsTagNode &&
                                  !node.IsTaggedItem && IsRealDirectoryPath(node.Path)
                ? node.Path
                : string.Empty;
            if (node.IsTagNode)
            {
                SelectTagFilter(node.TagId);
                return;
            }

            if (node.IsTaggedItem)
            {
                ActivateTaggedItem(node);
                return;
            }

            if (node.IsPathFavorite) OpenFavoritePath(node);
            else if (node.IsSaved && node.Saved != null) ApplySavedSearch(node.Saved);
            else SelectFolder(node.Path, true);
        }

        private void ActivateTreeFolderNode(FolderNode node)
        {
            if (node == null || node.IsFavoritesRoot || node.IsTagsRoot) return;
            if (node.IsTagNode)
            {
                SelectTagFilter(node.TagId);
                return;
            }

            if (node.IsTaggedItem)
            {
                ActivateTaggedItem(node);
                return;
            }

            if (node.IsPathFavorite) OpenFavoritePath(node);
            else if (node.IsSaved && node.Saved != null) ApplySavedSearch(node.Saved);
            else SelectFolder(node.Path, true);
        }

        private void SelectTagFilter(string tagId)
        {
            if (string.IsNullOrEmpty(tagId)) return;
            if (IsSearching) ClearSearchFields();
            _activeTagId = tagId;
            _selectedPath = string.Empty;
            _selectedInstanceId = 0;
            UpdateToolbarStates();
            RefreshBreadcrumbs();
            RefreshAssets();
        }

        private void ActivateTaggedItem(FolderNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.TaggedPath)) return;
            var path = node.TaggedPath;
            if (AssetDatabase.IsValidFolder(path))
            {
                SelectFolder(path);
                return;
            }

            var parent = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "Assets";
            SelectFolder(parent);
            _selectedPath = path;
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            _selectedInstanceId = asset != null ? asset.GetInstanceID() : 0;
            if (asset != null) SetInternalSelection(asset);
            UpdateRowSelection();
            UpdateBottomBar();
            UpdateToolbarStates();
        }

        private static VisualElement? FindTreeItemContainer(VisualElement element)
        {
            for (var current = element; current != null; current = current.parent)
            {
                if (current.ClassListContains("unity-tree-view__item")) return current;
            }

            return null;
        }

        private void OnFolderTreeContextClick(ContextClickEvent evt)
        {
            foreach (var row in _treeItemRows)
            {
                if (row == null || row.panel == null || row.userData is not FolderNode node) continue;
                var item = FindTreeItemContainer(row);
                if (item == null || !item.worldBound.Contains(evt.mousePosition)) continue;
                evt.StopPropagation();
                SelectTreeRowForContextMenu(node);
                ShowTreeContextMenu(row, node, evt.mousePosition);
                return;
            }
        }

        private void OnAssetAreaPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            if (IsAssetAreaInteractiveTarget(evt.target as VisualElement)) return;
            ClearDragState();
            ClearAssetSelection();
            evt.StopPropagation();
        }

        private static bool IsAssetAreaInteractiveTarget(VisualElement? target)
        {
            var current = target;
            while (current != null)
            {
                if (current.ClassListContains("utkp-pb-asset-tree-row") ||
                    current.ClassListContains("utkp-pb-row") ||
                    current.ClassListContains("utkp-pb-grid-cell"))
                    return true;
                var classes = current.GetClasses();
                foreach (var cls in classes)
                {
                    if (cls.Contains("scroller")) return true;
                    if (cls.Contains("foldout")) return true;
                    if (cls.Contains("unity-toggle")) return true;
                    if (cls == "unity-tree-view__item" || cls == "unity-collection-view__item" ||
                        cls == "unity-tree-view__item-content" || cls == "unity-list-view__item" ||
                        cls == "unity-list-view__item-content")
                        return true;
                }

                current = current.parent;
            }

            return false;
        }

        private void ClearAssetSelection()
        {
            var hadSelection = !string.IsNullOrEmpty(_selectedPath) || _selectedInstanceId != 0 ||
                               _treePaneActive || !string.IsNullOrEmpty(_selectedTreeFolder) ||
                               Selection.activeObject != null || Selection.objects.Length > 0;
            _selectedPath = string.Empty;
            _selectedInstanceId = 0;
            _selectionAnchorPath = string.Empty;
            _selectionAnchorInstanceId = 0;
            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            if (Selection.activeObject != null || Selection.objects.Length > 0)
                SetInternalSelection(Array.Empty<Object>());
            UpdateRowSelection();
            UpdateBottomBar();
            UpdateToolbarStates();
            UpdateAssetMarkerButtonState();
            UpdateFavoriteButtonState();
            if (hadSelection) _window.Repaint();
        }

        private void OnAssetTreeContextClick(ContextClickEvent evt)
        {
            evt.StopPropagation();
            foreach (var pair in _assetTreeVisibleEntries)
            {
                var row = pair.Key;
                var entry = pair.Value;
                if (row == null || row.panel == null || entry == null) continue;
                var item = FindTreeItemContainer(row);
                if (item == null || !item.worldBound.Contains(evt.mousePosition)) continue;
                var target = GetAssetTreeEntryObject(entry);
                var targetId = target != null ? target.GetInstanceID() : 0;
                if (target != null && targetId != 0 && Selection.instanceIDs.Contains(targetId))
                {
                    _selectionAnchorPath = entry.Path;
                    _selectionAnchorInstanceId = entry.InstanceId;
                    var selected = Selection.objects.Where(itemObject => itemObject != null).ToList();
                    if (!selected.Contains(target)) selected.Add(target);
                    ApplyAssetSelection(selected, target, entry.Path, entry.InstanceId);
                }
                else
                {
                    SelectAssetTreeEntry(entry);
                }

                ShowAssetsMenuDeferred(evt.mousePosition);
                return;
            }

            ShowCurrentFolderContextMenu(evt.mousePosition);
        }

        private void SelectAssetTreeEntry(AssetTreeEntry entry)
        {
            var target = GetAssetTreeEntryObject(entry);
            _selectionAnchorPath = entry.Path;
            _selectionAnchorInstanceId = entry.InstanceId;
            if (target != null)
            {
                ApplyAssetSelection(new List<Object> { target }, target, entry.Path, entry.InstanceId);
                return;
            }

            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            _selectedPath = entry.Path;
            _selectedInstanceId = entry.InstanceId;
            UpdateRowSelection();
            UpdateBottomBar();
        }

        private void SelectTreeRowForContextMenu(FolderNode node)
        {
            if (node == null || node.IsFavoritesRoot || node.TreeId <= 0) return;
            _treePaneActive = true;
            _selectedTreeFolder = !node.IsPathFavorite && !node.IsSaved && !node.IsTagNode &&
                                  !node.IsTaggedItem && IsRealDirectoryPath(node.Path)
                ? node.Path
                : string.Empty;
            _syncingTreeSelection = true;
            try
            {
                _folderTree.SetSelectionByIdWithoutNotify(new[] { node.TreeId });
            }
            finally
            {
                _syncingTreeSelection = false;
            }
        }

        private void ShowTreeContextMenu(VisualElement row, FolderNode node, Vector2 position)
        {
            if (node.IsFavoritesRoot || node.IsTagsRoot) return;
            if (node.IsTagNode)
            {
                var tagMenu = new GenericMenu();
                var tagId = node.TagId;
                tagMenu.AddItem(new GUIContent("Delete Tag"), false, () =>
                {
                    ProjectTagStore.DeleteTag(tagId);
                    if (string.Equals(_activeTagId, tagId, StringComparison.Ordinal))
                        _activeTagId = string.Empty;
                    RefreshTree();
                    RefreshAssets();
                });
                RunAfterRepaint(tagMenu.ShowAsContext);
                return;
            }
            if (node.IsTaggedItem)
            {
                var taggedPath = node.TaggedPath;
                var taggedMenu = new GenericMenu();
                taggedMenu.AddItem(new GUIContent("Select"), false, () => ActivateTaggedItem(node));
                taggedMenu.AddItem(new GUIContent("Show in Project"), false, () =>
                {
                    if (AssetDatabase.IsValidFolder(taggedPath))
                    {
                        SelectFolder(taggedPath);
                        return;
                    }

                    var parent = Path.GetDirectoryName(taggedPath)?.Replace('\\', '/') ?? "Assets";
                    SelectFolder(parent);
                    _selectedPath = taggedPath;
                    var asset = AssetDatabase.LoadMainAssetAtPath(taggedPath);
                    if (asset != null) SetInternalSelection(asset);
                    UpdateRowSelection();
                    UpdateBottomBar();
                });
                RunAfterRepaint(taggedMenu.ShowAsContext);
                return;
            }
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
                RunAfterRepaint(pathMenu.ShowAsContext);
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
                RunAfterRepaint(menu.ShowAsContext);
                return;
            }

            _selectedPath = node.Path;
            _selectedInstanceId = 0;
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(node.Path);
            if (folderObject != null) SetInternalSelection(folderObject);
            UpdateRowSelection();
            UpdateBottomBar();
            ShowAssetsMenuDeferred(position);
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
                if (!AssetDatabase.IsValidFolder(path) && AssetDatabase.LoadMainAssetAtPath(path) == null) continue;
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
            _activeTagId = string.Empty;
            if (node.FavoriteIsFolder)
            {
                _currentFolder = node.FavoritePath.TrimEnd('/');
                _selectedPath = string.Empty;
                var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_currentFolder);
                if (folderObject != null) SetInternalSelection(folderObject);
            }
            else
            {
                _currentFolder = Path.GetDirectoryName(node.FavoritePath)?.Replace('\\', '/') ?? "Assets";
                _selectedPath = node.FavoritePath;
                var asset = AssetDatabase.LoadMainAssetAtPath(node.FavoritePath);
                if (asset != null) SetInternalSelection(asset);
            }
            UpdateToolbarStates();
            RefreshAssets();
        }

        private void ApplySavedSearch(SavedSearchState saved)
        {
            _activeTagId = string.Empty;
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
            CaptureAssetTreeExpansion();
            _listContent.Clear();
            _rows.Clear();

            var filter = _searchText.Trim();
            var entries = !string.IsNullOrEmpty(_activeTagId)
                ? CollectTagEntries(_activeTagId)
                : IsSearching
                    ? CollectSearchEntries(filter)
                    : CollectFolderEntries(filter);
            AddPendingCreateEntry(entries);
            entries.Sort((left, right) =>
            {
                if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;
                var byName = EditorUtility.NaturalCompare(GetAssetSortName(left.Path, left.IsFolder),
                    GetAssetSortName(right.Path, right.IsFolder));
                if (byName == 0)
                    byName = string.Compare(Path.GetFileName(left.Path), Path.GetFileName(right.Path),
                        StringComparison.OrdinalIgnoreCase);
                return byName != 0
                    ? byName
                    : string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
            });

            _visibleEntries.Clear();
            _visibleEntries.AddRange(entries);
            _emptyLabel.EnableInClassList("utkp-pb-hidden", entries.Count != 0);
            var iconSize = ActiveIconSize;
            _iconSizeSlider.SetValueWithoutNotify(iconSize);
            var gridMode = iconSize > 16f;
            if (gridMode)
            {
                _assetTreeHost.style.display = DisplayStyle.None;
                _assetScroll.style.display = DisplayStyle.Flex;
                _listContent.EnableInClassList("utkp-pb-list-rows--grid", true);
                var rowIndex = 0;
                foreach (var entry in entries)
                    AddAssetRow(entry.Path, entry.IsFolder, ref rowIndex);
            }
            else
            {
                _assetScroll.style.display = DisplayStyle.None;
                _assetTreeHost.style.display = DisplayStyle.Flex;
                _listContent.EnableInClassList("utkp-pb-list-rows--grid", false);
                BuildAssetTree(entries);
            }

            RefreshBreadcrumbs();
            UpdateRowSelection();
            UpdateBottomBar();
            UpdateToolbarStates();
            _callbackOverlay.MarkDirtyRepaint();
            if (_rows.Any(entry => entry.PreviewPending))
                StartPreviewRefreshLoop();
        }

        private bool IsPendingCreatePath(string path)
        {
            return !string.IsNullOrEmpty(_pendingCreatePath) &&
                   string.Equals(_pendingCreatePath, path, StringComparison.OrdinalIgnoreCase);
        }

        private void AddPendingCreateEntry(List<(string Path, bool IsFolder)> entries)
        {
            if (string.IsNullOrEmpty(_pendingCreatePath)) return;
            if (!string.Equals(_pendingCreateFolder, _currentFolder, StringComparison.OrdinalIgnoreCase)) return;
            if (entries.Any(entry => string.Equals(entry.Path, _pendingCreatePath, StringComparison.OrdinalIgnoreCase)))
                return;
            entries.Add((_pendingCreatePath, _pendingCreateIsFolder));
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

        private List<(string Path, bool IsFolder)> CollectTagEntries(string tagId)
        {
            var entries = new List<(string Path, bool IsFolder)>();
            if (string.IsNullOrEmpty(tagId)) return entries;
            foreach (var guid in ProjectTagStore.GetGuidsForTag(tagId))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                var isFolder = AssetDatabase.IsValidFolder(path);
                if (isFolder)
                {
                    if (!Directory.Exists(ToAbsolutePath(path))) continue;
                }
                else if (AssetDatabase.LoadMainAssetAtPath(path) == null ||
                         !File.Exists(ToAbsolutePath(path))) continue;
                if (_skipHiddenPackages && path.StartsWith("Packages/", StringComparison.Ordinal) &&
                    !IsInVisiblePackage(path)) continue;
                entries.Add((path, isFolder));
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
            if (!string.IsNullOrEmpty(_activeTagId))
            {
                var tag = ProjectTagStore.FindTag(_activeTagId);
                var tagLabel = new Label("label.project_tag.breadcrumb".Sf(tag != null ? tag.Name : _activeTagId))
                {
                    pickingMode = PickingMode.Ignore
                };
                tagLabel.AddToClassList("utkp-pb-breadcrumb-label");
                _breadcrumbBar.Add(tagLabel);
                return;
            }

            if (IsSearching)
            {
                var searchLabel = new Label("Search:") { pickingMode = PickingMode.Ignore };
                searchLabel.AddToClassList("utkp-pb-breadcrumb-label");
                _breadcrumbBar.Add(searchLabel);
                AddSearchScopeButton(SearchScope.All, "All");
                AddSearchScopeButton(SearchScope.Packages, "In Packages");
                AddSearchScopeButton(SearchScope.Assets, "In Assets");
                AddSearchScopeButton(SearchScope.SelectedFolder, "Selected folder");
                return;
            }

            var segments = BuildBreadcrumbSegments(_currentFolder);
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                var capturedPath = segment.Path;
                var segmentButton = new Button(() => SelectFolder(capturedPath)) { text = segment.DisplayName };
                segmentButton.userData = new DropTarget { Path = capturedPath, IsFolder = true };
                segmentButton.AddToClassList("utkp-pb-breadcrumb-segment");
                if (index == segments.Count - 1)
                    segmentButton.AddToClassList("utkp-pb-breadcrumb-segment--current");
                _breadcrumbBar.Add(segmentButton);

                if (index + 1 < segments.Count)
                {
                    var nextPath = segments[index + 1].Path;
                    var arrow = new Button { text = ">" };
                    arrow.AddToClassList("utkp-pb-breadcrumb-arrow");
                    arrow.tooltip = "Show sub folders";
                    var capturedParent = capturedPath;
                    var capturedChild = nextPath;
                    arrow.clicked += () => ShowBreadcrumbMenu(capturedParent, capturedChild, arrow.worldBound);
                    _breadcrumbBar.Add(arrow);
                }
            }
        }

        private List<(string DisplayName, string Path)> BuildBreadcrumbSegments(string folder)
        {
            var result = new List<(string DisplayName, string Path)>();
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (string.Equals(folder, "Packages", StringComparison.Ordinal) ||
                folder.StartsWith("Packages/", StringComparison.Ordinal))
            {
                result.Add(("Packages", "Packages"));
                if (folder.Length > "Packages".Length)
                {
                    var rest = folder.Substring("Packages/".Length);
                    var slash = rest.IndexOf('/');
                    var packageName = slash < 0 ? rest : rest.Substring(0, slash);
                    var packagePath = "Packages/" + packageName;
                    var displayName = _folderDisplayNames.TryGetValue(packagePath, out var known) &&
                                      !string.IsNullOrEmpty(known)
                        ? known
                        : packageName;
                    result.Add((displayName, packagePath));
                    if (slash >= 0)
                    {
                        var current = packagePath;
                        foreach (var part in rest.Substring(slash + 1)
                                     .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            current += "/" + part;
                            result.Add((part, current));
                        }
                    }
                }

                return result;
            }

            var accumulated = string.Empty;
            foreach (var part in folder.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                accumulated = accumulated.Length == 0 ? part : accumulated + "/" + part;
                result.Add((part, accumulated));
            }

            return result;
        }

        private void ShowBreadcrumbMenu(string parentFolder, string currentSubFolder, Rect activatorRect)
        {
            var children = GetSubFolders(parentFolder);
            var menu = new GenericMenu { allowDuplicateNames = true };
            if (children.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("No sub folders..."));
            }
            else
            {
                foreach (var child in children)
                {
                    var captured = child;
                    menu.AddItem(new GUIContent(GetAssetDisplayName(child, true)),
                        string.Equals(child, currentSubFolder, StringComparison.OrdinalIgnoreCase),
                        () => SelectFolder(captured));
                }
            }

            menu.DropDown(activatorRect);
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
            button.AddToClassList("utkp-pb-scope-button");
            button.EnableInClassList("utkp-pb-scope-button--active", active);
            _breadcrumbBar.Add(button);
        }

        private void ToggleHiddenPackages()
        {
            _skipHiddenPackages = !_skipHiddenPackages;
            EditorPrefs.SetBool(SkipHiddenPackagesPrefsPrefix + ProjectRoot.GetHashCode(), _skipHiddenPackages);
            _subFolders.Remove("Packages");
            _folderDisplayNames.Clear();
            if (_skipHiddenPackages && IsHiddenPackagePath(_currentFolder))
            {
                _currentFolder = "Assets";
                _selectedPath = string.Empty;
                _selectedInstanceId = 0;
            }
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
            UpdateNavigationButtons();
            SetActive(_typeButton, _typeFilter.Length != 0);
            SetActive(_labelButton, _labelFilter.Length != 0);
            SetActive(_logButton, _logFilter.Length != 0);
            SetActive(_hiddenPackagesButton, _skipHiddenPackages);
            _saveSearchButton.SetEnabled(IsSearching);
            _searchClearButton.EnableInClassList("utkp-pb-hidden", string.IsNullOrEmpty(_searchField.value));
            var count = HiddenPackagesCount != null ? HiddenPackagesCount() : 0;
            _hiddenPackagesLabel.text = count.ToString();
            UpdateAssetMarkerButtonState();
            UpdateFavoriteButtonState();
        }

        private void UpdateAssetMarkerButtonState()
        {
            var hasMarker = false;
            var guids = Selection.assetGUIDs;
            if (guids != null)
            {
                foreach (var guid in guids)
                {
                    if (string.IsNullOrEmpty(guid)) continue;
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!ProjectAssetMarkerStore.TryGetColor(guid, out _)) continue;
                    hasMarker = true;
                    break;
                }
            }

            _assetMarkerButton.EnableInClassList("utkp-pb-marker-button--active", hasMarker);
        }

        private void OpenAssetMarkerPopup()
        {
            var bounds = _assetMarkerButton.worldBound;
            var rect = new Rect(bounds.x, bounds.y, bounds.width, bounds.height);
            var windowPosition = _window.position;
            rect.x += windowPosition.x;
            rect.y += windowPosition.y;
            AssetMarkerPopup.Show(rect);
        }

        private void OpenProjectTagPopup()
        {
            var bounds = _projectTagButton.worldBound;
            var rect = new Rect(bounds.x, bounds.y, bounds.width, bounds.height);
            var windowPosition = _window.position;
            rect.x += windowPosition.x;
            rect.y += windowPosition.y;
            ProjectTagPopup.Show(rect);
        }

        private string GetFavoriteTargetPath()
        {
            var path = string.Empty;
            if (!string.IsNullOrEmpty(_activeTagId) && !string.IsNullOrEmpty(_selectedPath))
                path = _selectedPath;
            else if (!string.IsNullOrEmpty(_selectedPath)) path = _selectedPath;
            else if (_treePaneActive && !string.IsNullOrEmpty(_selectedTreeFolder)) path = _selectedTreeFolder;
            if (string.IsNullOrEmpty(path))
            {
                var active = Selection.activeObject;
                if (active != null) path = AssetDatabase.GetAssetPath(active);
            }

            if (string.IsNullOrEmpty(path)) path = _currentFolder;
            return string.IsNullOrEmpty(path) ? string.Empty : path.Replace('\\', '/').TrimEnd('/');
        }

        private bool IsFavoritePath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   _favoritePaths.Any(item =>
                       string.Equals(item.path, path, StringComparison.OrdinalIgnoreCase));
        }

        private void ToggleSelectedFavorite()
        {
            var path = GetFavoriteTargetPath();
            if (string.IsNullOrEmpty(path)) return;
            var existing = _favoritePaths.FindIndex(item =>
                string.Equals(item.path, path, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                _favoritePaths.RemoveAt(existing);
            }
            else
            {
                _favoritePaths.Add(new FavoritePathState
                {
                    path = path,
                    isFolder = AssetDatabase.IsValidFolder(path)
                });
            }

            PersistFavoritePaths();
            RefreshTree();
            UpdateFavoriteButtonState();
        }

        private void UpdateFavoriteButtonState()
        {
            if (_favoriteButton == null || _favoriteButtonIcon == null) return;
            var path = GetFavoriteTargetPath();
            var enabled = !string.IsNullOrEmpty(path);
            var isFavorite = enabled && IsFavoritePath(path);
            _favoriteButton.SetEnabled(enabled);
            _favoriteButtonIcon.image = GetFavoriteIcon(isFavorite);
            _favoriteButtonIcon.tintColor = isFavorite
                ? new Color(1f, 0.82f, 0.32f, 1f)
                : new Color(0.68f, 0.68f, 0.68f, 1f);
            _favoriteButton.EnableInClassList("utkp-pb-favorite-button--active", isFavorite);
            _favoriteButton.tooltip = (isFavorite ? "label.project_favorite.remove" : "label.project_favorite.add").S();
        }

        private static Texture2D GetFavoriteIcon(bool filled)
        {
            if (filled)
            {
                if (_favoriteIconFilled != null) return _favoriteIconFilled;
                _favoriteIconFilled = CreateFavoriteIcon(true);
                return _favoriteIconFilled;
            }

            if (_favoriteIconOutline != null) return _favoriteIconOutline;
            _favoriteIconOutline = CreateFavoriteIcon(false);
            return _favoriteIconOutline;
        }

        private static Texture2D CreateFavoriteIcon(bool filled)
        {
            const int size = 16;
            const float center = 7.5f;
            var outer = new Vector2[10];
            var inner = new Vector2[10];
            for (var i = 0; i < 10; i++)
            {
                var angle = Mathf.PI / 2f + i * Mathf.PI / 5f;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                var radius = i % 2 == 0 ? 6.5f : 2.9f;
                outer[i] = new Vector2(center, center) + direction * radius;
                inner[i] = new Vector2(center, center) + direction * (radius * 0.55f);
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = filled ? "UITPFavoriteFilled" : "UITPFavoriteOutline",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var covered = 0;
                    const int samples = 4;
                    for (var sy = 0; sy < samples; sy++)
                    {
                        for (var sx = 0; sx < samples; sx++)
                        {
                            var point = new Vector2(x + (sx + 0.5f) / samples, y + (sy + 0.5f) / samples);
                            if (!InsidePolygon(point, outer)) continue;
                            if (!filled && InsidePolygon(point, inner)) continue;
                            covered++;
                        }
                    }

                    var alpha = Mathf.RoundToInt(255f * covered / (samples * samples));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)alpha);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static bool InsidePolygon(Vector2 point, Vector2[] polygon)
        {
            var inside = false;
            var count = polygon.Length;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                if (((polygon[i].y > point.y) != (polygon[j].y > point.y)) &&
                    (point.x < (polygon[j].x - polygon[i].x) * (point.y - polygon[i].y) /
                        (polygon[j].y - polygon[i].y) + polygon[i].x))
                    inside = !inside;
            }

            return inside;
        }

#if UITP_LIL_EDITOR_TOOLBOX
        private void ShowUnityPackageMenu()
        {
            if (_unityPackageButton == null) return;
            var names = LilEditorToolboxProjectData.LoadUnitypackageNames();
            var selected = LilEditorToolboxProjectData.GetSelectedUnitypackageName();
            if (string.IsNullOrEmpty(selected)) selected = "None";
            var menu = new GenericDropdownMenu();
            var width = 160f;
            foreach (var name in names)
            {
                var captured = name;
                menu.AddItem(name, string.Equals(name, selected, StringComparison.Ordinal), () =>
                {
                    if (!LilEditorToolboxProjectData.SelectUnitypackage(captured)) return;
                    ReloadDecorationData();
                    RefreshTree();
                    RefreshAssets();
                });
                try
                {
                    var measured = EditorStyles.label.CalcSize(new GUIContent(name)).x + 48f;
                    if (measured > width) width = measured;
                }
                catch (Exception)
                {
                    // Best-effort menu width; the label still renders at the default width.
                }
            }

            var rect = _unityPackageButton.worldBound;
            rect.width = Mathf.Clamp(width, 160f, 360f);
            menu.DropDown(rect, _unityPackageButton, anchored: true);
        }
#endif

        private string GetAssetSortName(string path, bool isFolder)
        {
            if (isFolder) return GetAssetDisplayName(path, true);
            var name = Path.GetFileNameWithoutExtension(path);
            return string.IsNullOrEmpty(name) ? Path.GetFileName(path) : name;
        }

        private string GetAssetDisplayName(string path, bool isFolder)
        {
            if (isFolder)
            {
                if (_folderDisplayNames.TryGetValue(path, out var displayName) &&
                    !string.IsNullOrEmpty(displayName)) return displayName;
                var folderName = Path.GetFileName(path);
                return string.IsNullOrEmpty(folderName) ? path : folderName;
            }

            var fileName = UiToolkitPatchesPreferences.ProjectBrowserShowSuffix
                ? Path.GetFileName(path)
                : Path.GetFileNameWithoutExtension(path);
            return string.IsNullOrEmpty(fileName) ? path : fileName;
        }

        internal static void RefreshAll()
        {
            if (Views.Count == 0) return;
            foreach (var view in Views.Values)
            {
                if (view._disposed) continue;
                view.ApplyRefreshAll();
            }
        }

        private void ApplyRefreshAll()
        {
            _folderOverlayIcons.Clear();
            _folderPackageHighlights.Clear();
            ReloadDecorationData();
            ApplyTreeBackgroundPreference();
            RefreshTree();
            RefreshAssets();
        }

        private void AddAssetRow(string path, bool isFolder, ref int rowIndex)
        {
            var currentRowIndex = rowIndex++;
            var asset = LoadAssetObject(path, isFolder);
            var pendingCreate = IsPendingCreatePath(path);
            var instanceId = asset != null ? asset.GetInstanceID() : pendingCreate ? _pendingCreateInstanceId : 0;
            var guid = AssetDatabase.AssetPathToGUID(path);
            var iconSize = ActiveIconSize;
            var icon = isFolder ? GetFolderIcon(path) : GetFileIcon(path, asset);
            if (pendingCreate && _pendingCreateIcon != null) icon = _pendingCreateIcon;
            var row = new VisualElement { tooltip = path };
            row.userData = new DropTarget { Path = path, IsFolder = isFolder };
            row.AddToClassList("utkp-pb-row");
            row.AddToClassList("utkp-pb-grid-cell");
            if (UiToolkitPatchesPreferences.ProjectBrowserAlternatingBackground && currentRowIndex % 2 == 1)
                row.AddToClassList("utkp-pb-row--odd");
            var selected = string.Equals(path, _selectedPath, StringComparison.Ordinal) &&
                           (_selectedInstanceId == 0 || instanceId == _selectedInstanceId);
            if (selected) row.AddToClassList("utkp-pb-row--selected");
            row.style.width = Mathf.Max(76f, iconSize + 44f);
            row.style.height = iconSize + 30f;
            row.Add(CreateTintLayer("markerTint"));
            row.Add(CreateTintLayer("packageTint"));
            row.Add(CreateStripeLayer("packageStripeLeft", false));
            row.Add(CreateStripeLayer("packageStripeRight", true));

            var iconHost = CreateIconHost();
            iconHost.style.width = iconSize;
            iconHost.style.height = iconSize;
            row.Add(iconHost);
            var baseImage = iconHost.Q<Image>("baseIcon")!;

            ConfigureIconHost(iconHost, icon, path, isFolder, guid, iconSize, true);
            var previewPending = false;
            if (!isFolder && asset != null)
            {
                var preview = AssetPreview.GetAssetPreview(asset);
                if (preview != null) baseImage.image = preview;
                else previewPending = true;
            }

            ApplyRowDecorations(row, path, isFolder, guid, true);

            var label = new Label(GetAssetDisplayName(path, isFolder));
            label.AddToClassList("utkp-pb-row-label");
            label.style.maxWidth = Mathf.Max(72f, iconSize + 40f);
            row.Add(label);

            var capturedPath = path;
            var capturedFolder = isFolder;
            var capturedAsset = asset;
            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                BeginDragCandidate(capturedPath, capturedFolder, evt.position);
            });
            var capturedVisibleIndex = currentRowIndex;
            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                var ctrl = evt.ctrlKey || evt.commandKey;
                var shift = evt.shiftKey;
                if (capturedAsset != null)
                {
                    HandleGridAssetClick(capturedVisibleIndex, capturedAsset, capturedPath, ctrl, shift);
                }
                else
                {
                    _treePaneActive = false;
                    _selectedTreeFolder = string.Empty;
                    _selectedPath = capturedPath;
                    _selectedInstanceId = 0;
                    _selectionAnchorPath = capturedPath;
                    _selectionAnchorInstanceId = 0;
                    SetInternalSelection(Array.Empty<Object>());
                    UpdateRowSelection();
                    UpdateBottomBar();
                }

                if (evt.clickCount >= 2 && !ctrl && !shift)
                {
                    if (capturedFolder) SelectFolder(capturedPath);
                    else if (capturedAsset != null) AssetDatabase.OpenAsset(capturedAsset);
                }
            });
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                var capturedId = capturedAsset != null ? capturedAsset.GetInstanceID() : 0;
                if (capturedAsset != null)
                {
                    if (capturedId != 0 && Selection.instanceIDs.Contains(capturedId))
                    {
                        _selectionAnchorPath = capturedPath;
                        _selectionAnchorInstanceId = capturedId;
                        var selected = GetSelectedVisibleAssets();
                        if (!selected.Contains(capturedAsset)) selected.Add(capturedAsset);
                        ApplyAssetSelection(selected, capturedAsset, capturedPath, capturedId);
                    }
                    else
                    {
                        _selectionAnchorPath = capturedPath;
                        _selectionAnchorInstanceId = capturedId;
                        ApplyAssetSelection(new List<Object> { capturedAsset }, capturedAsset, capturedPath, capturedId);
                    }
                }
                else
                {
                    _treePaneActive = false;
                    _selectedTreeFolder = string.Empty;
                    _selectedPath = capturedPath;
                    _selectedInstanceId = 0;
                    _selectionAnchorPath = capturedPath;
                    _selectionAnchorInstanceId = 0;
                    SetInternalSelection(Array.Empty<Object>());
                    UpdateRowSelection();
                    UpdateBottomBar();
                }

                ShowAssetsMenuDeferred(evt.mousePosition);
            });

            _listContent.Add(row);
            _rows.Add(new RowData
            {
                Row = row,
                Image = baseImage,
                Path = path,
                Guid = guid,
                InstanceId = instanceId,
                RowIndex = currentRowIndex,
                PreviewAsset = !isFolder ? asset : null,
                PreviewPending = previewPending,
                AssetObject = asset,
                IsSubAsset = false,
                ExtensionIndent = 0
            });
        }

        private static string AssetTreeKey(string path, int instanceId) => path + "|" + instanceId;

        private static string GetAssetLocation(string path, bool isFolder)
        {
            return isFolder
                ? path.Substring(0, Mathf.Max(0, path.LastIndexOf('/')))
                : Path.GetDirectoryName(path)?.Replace('\\', '/') ?? string.Empty;
        }

        private void BuildAssetTree(List<(string Path, bool IsFolder)> entries)
        {
            _assetTreeEntriesById.Clear();
            _assetTreeIdsByKey.Clear();
            _assetTreeRootIdsByPath.Clear();
            _assetTreeFileIdsByPath.Clear();
            _assetTreeVisibleEntries.Clear();

            var roots = new List<TreeViewItemData<AssetTreeEntry>>();
            var nextId = 1;
            foreach (var item in entries)
            {
                var path = item.Path;
                var isFolder = item.IsFolder;
                var pendingCreate = IsPendingCreatePath(path);
                var asset = LoadAssetObject(path, isFolder);
                var instanceId = asset != null ? asset.GetInstanceID() : pendingCreate ? _pendingCreateInstanceId : 0;
                var guid = AssetDatabase.AssetPathToGUID(path);
                var subAssets = !isFolder && !IsSearching && !pendingCreate
                    ? GetSubAssets(path)
                    : Array.Empty<Object>();
                var children = new List<TreeViewItemData<AssetTreeEntry>>();
                var subAssetIndex = 0;
                foreach (var subAsset in subAssets)
                {
                    if (subAsset == null) continue;
                    var childId = nextId++;
                    var childEntry = new AssetTreeEntry
                    {
                        Path = path,
                        DisplayName = string.IsNullOrEmpty(subAsset.name) ? subAsset.GetType().Name : subAsset.name,
                        IsSubAsset = true,
                        SubAsset = subAsset,
                        InstanceId = subAsset.GetInstanceID(),
                        Guid = guid,
                        TreeId = childId,
                        SubAssetCount = subAssets.Length,
                        IsLastSubAsset = subAssetIndex == subAssets.Length - 1
                    };
                    subAssetIndex++;
                    _assetTreeEntriesById[childId] = childEntry;
                    _assetTreeIdsByKey[AssetTreeKey(path, childEntry.InstanceId)] = childId;
                    children.Add(new TreeViewItemData<AssetTreeEntry>(childId, childEntry));
                }

                var rootId = nextId++;
                var rootEntry = new AssetTreeEntry
                {
                    Path = path,
                    DisplayName = GetAssetDisplayName(path, isFolder),
                    Location = IsSearching ? GetAssetLocation(path, isFolder) : string.Empty,
                    Guid = guid,
                    IsFolder = isFolder,
                    IsSubAsset = false,
                    AssetObject = asset,
                    InstanceId = instanceId,
                    TreeId = rootId,
                    SubAssetCount = children.Count
                };
                _assetTreeEntriesById[rootId] = rootEntry;
                _assetTreeIdsByKey[AssetTreeKey(path, instanceId)] = rootId;
                _assetTreeRootIdsByPath[path] = rootId;
                if (children.Count > 0) _assetTreeFileIdsByPath[path] = rootId;
                roots.Add(new TreeViewItemData<AssetTreeEntry>(rootId, rootEntry, children));
            }

            _assetTree.SetRootItems(roots);
            _assetTree.Rebuild();
            _restoringAssetTreeExpansion = true;
            try
            {
                foreach (var path in _expandedSubAssets)
                {
                    if (_assetTreeFileIdsByPath.TryGetValue(path, out var fileId))
                        _assetTree.ExpandItem(fileId, false);
                }
            }
            finally
            {
                _restoringAssetTreeExpansion = false;
            }

            SyncAssetTreeSelection();
        }

        private void CaptureAssetTreeExpansion()
        {
            if (_disposed || _restoringAssetTreeExpansion || _assetTree == null || _assetTreeFileIdsByPath.Count == 0)
                return;
            try
            {
                foreach (var pair in _assetTreeFileIdsByPath)
                {
                    if (_assetTree.IsExpanded(pair.Value)) _expandedSubAssets.Add(pair.Key);
                    else _expandedSubAssets.Remove(pair.Key);
                }
            }
            catch (Exception)
            {
                // Expansion persistence is best-effort.
            }
        }

        private VisualElement MakeAssetTreeItem()
        {
            var row = new VisualElement();
            row.AddToClassList("utkp-pb-asset-tree-row");
            row.Add(CreateTintLayer("markerTint"));
            row.Add(CreateTintLayer("packageTint"));
            row.Add(CreateStripeLayer("packageStripeLeft", false));
            row.Add(CreateIconHost());
            var label = new Label { name = "nameLabel" };
            label.AddToClassList("utkp-pb-row-label");
            row.Add(label);
            var location = new Label { name = "locationLabel" };
            location.AddToClassList("utkp-pb-row-location");
            location.AddToClassList("utkp-pb-hidden");
            row.Add(location);
            var badges = new VisualElement { name = "badges", pickingMode = PickingMode.Ignore };
            badges.AddToClassList("utkp-pb-badges");
            badges.AddToClassList("utkp-pb-hidden");
            row.Add(badges);

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0 || evt.clickCount < 2) return;
                if (row.userData is not AssetTreeEntry entry) return;
                if (entry.IsSubAsset)
                {
                    if (entry.SubAsset != null) AssetDatabase.OpenAsset(entry.SubAsset);
                }
                else if (entry.IsFolder)
                {
                    SelectFolder(entry.Path);
                }
                else if (entry.AssetObject != null)
                {
                    AssetDatabase.OpenAsset(entry.AssetObject);
                }
            });
            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (row.userData is not AssetTreeEntry entry) return;
                _pendingAssetTreeEntry = entry;
                if (!entry.IsSubAsset)
                    BeginDragCandidate(entry.Path, entry.IsFolder, evt.position);
            });
            return row;
        }

        private void BindAssetTreeItem(VisualElement element, int index)
        {
            var entry = _assetTree.GetItemDataForIndex<AssetTreeEntry>(index);
            if (entry == null) return;
            element.userData = entry;
            _assetTreeVisibleEntries[element] = entry;
            var label = element.Q<Label>("nameLabel");
            var iconHost = element.Q<VisualElement>("iconHost");
            var location = element.Q<Label>("locationLabel");
            var badges = element.Q<VisualElement>("badges");
            if (label == null || iconHost == null) return;
            element.tooltip = entry.Path;
            Texture? baseIcon;
            if (entry.IsSubAsset)
            {
                baseIcon = GetSubAssetIcon(entry.SubAsset);
                label.text = entry.DisplayName;
            }
            else if (entry.IsFolder)
            {
                baseIcon = GetFolderIcon(entry.Path);
                label.text = entry.DisplayName;
            }
            else
            {
                baseIcon = GetFileIcon(entry.Path, entry.AssetObject);
                if (IsPendingCreatePath(entry.Path) && _pendingCreateIcon != null) baseIcon = _pendingCreateIcon;
                label.text = entry.DisplayName;
            }

            ConfigureIconHost(iconHost, baseIcon, entry.Path, entry.IsFolder && !entry.IsSubAsset,
                entry.Guid, 16f, false);
            ApplyRowDecorations(element, entry.Path, entry.IsFolder && !entry.IsSubAsset, entry.Guid, false);
            if (location != null)
            {
                location.text = string.IsNullOrEmpty(entry.Location) ? string.Empty : "   " + entry.Location;
                location.EnableInClassList("utkp-pb-hidden", string.IsNullOrEmpty(entry.Location));
            }

            if (badges != null) BindAssetBadges(badges, entry);
            ConfigureAssetTreeLine(element, entry);
        }

        private void OnAssetTreeSelectedIndicesChanged(IEnumerable<int> indices)
        {
            if (_syncingAssetTreeSelection || _disposed) return;
            var pendingEntry = _pendingAssetTreeEntry;
            _pendingAssetTreeEntry = null;
            var entries = new List<AssetTreeEntry>();
            foreach (var index in indices)
            {
                if (index < 0) continue;
                var entry = _assetTree.GetItemDataForIndex<AssetTreeEntry>(index);
                if (entry != null && !entries.Contains(entry)) entries.Add(entry);
            }

            if (entries.Count == 0)
            {
                if (pendingEntry != null) ClearAssetSelection();
                return;
            }

            AssetTreeEntry? activeEntry = pendingEntry != null && entries.Contains(pendingEntry)
                ? pendingEntry
                : entries[0];
            var activeObject = GetAssetTreeEntryObject(activeEntry);
            if (activeObject == null)
            {
                foreach (var entry in entries)
                {
                    var candidate = GetAssetTreeEntryObject(entry);
                    if (candidate == null) continue;
                    activeEntry = entry;
                    activeObject = candidate;
                    break;
                }
            }

            if (activeObject == null) return;
            var selectedObjects = new List<Object>();
            foreach (var entry in entries)
            {
                var target = GetAssetTreeEntryObject(entry);
                if (target != null && !selectedObjects.Contains(target)) selectedObjects.Add(target);
            }

            if (selectedObjects.Count == 0) return;
            _selectionAnchorPath = activeEntry.Path;
            _selectionAnchorInstanceId = activeEntry.InstanceId;
            ApplyAssetSelection(selectedObjects, activeObject, activeEntry.Path, activeEntry.InstanceId);
        }

        private void SyncAssetTreeSelection()
        {
            if (_assetTree == null || _syncingAssetTreeSelection) return;
            var ids = new List<int>();
            var selectedObjects = Selection.objects;
            if (selectedObjects != null)
            {
                foreach (var obj in selectedObjects)
                {
                    if (obj == null) continue;
                    var path = AssetDatabase.GetAssetPath(obj);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!_assetTreeIdsByKey.TryGetValue(AssetTreeKey(path, obj.GetInstanceID()), out var treeId))
                        continue;
                    if (!ids.Contains(treeId)) ids.Add(treeId);
                }
            }

            if (ids.Count == 0 && !string.IsNullOrEmpty(_selectedPath))
            {
                if (_assetTreeIdsByKey.TryGetValue(AssetTreeKey(_selectedPath, _selectedInstanceId), out var exact))
                    ids.Add(exact);
                else if (_selectedInstanceId == 0 &&
                         _assetTreeRootIdsByPath.TryGetValue(_selectedPath, out var rootId))
                    ids.Add(rootId);
            }

            _syncingAssetTreeSelection = true;
            try
            {
                _assetTree.SetSelectionByIdWithoutNotify(ids);
            }
            finally
            {
                _syncingAssetTreeSelection = false;
            }
        }

        private static Texture GetSubAssetIcon(Object? subAsset)
        {
            if (subAsset == null) return EditorGUIUtility.IconContent("DefaultAsset Icon")?.image!;
            Texture? icon = AssetPreview.GetMiniThumbnail(subAsset);
            icon ??= EditorGUIUtility.ObjectContent(subAsset, subAsset.GetType()).image;
            icon ??= EditorGUIUtility.IconContent("DefaultAsset Icon")?.image;
            return icon!;
        }

        private Object[] GetSubAssets(string path)
        {
            if (_subAssetCache.TryGetValue(path, out var cached)) return cached;
            Object[] result;
            try
            {
                var representations = AssetDatabase.LoadAllAssetRepresentationsAtPath(path);
                result = representations == null
                    ? Array.Empty<Object>()
                    : representations.Where(item => item != null).ToArray();
            }
            catch (Exception)
            {
                result = Array.Empty<Object>();
            }

            _subAssetCache[path] = result;
            return result;
        }

        private static Object? GetAssetTreeEntryObject(AssetTreeEntry? entry) =>
            entry == null ? null : entry.IsSubAsset ? entry.SubAsset : entry.AssetObject;

        private HashSet<int> GetSelectedInstanceIdSet()
        {
            var result = new HashSet<int>();
            var ids = Selection.instanceIDs;
            if (ids == null) return result;
            foreach (var id in ids) result.Add(id);
            return result;
        }

        private List<Object> GetSelectedVisibleAssets()
        {
            var selectedIds = GetSelectedInstanceIdSet();
            var result = new List<Object>();
            if (selectedIds.Count == 0) return result;
            foreach (var entry in _visibleEntries)
            {
                var asset = LoadAssetObject(entry.Path, entry.IsFolder);
                if (asset == null || !selectedIds.Contains(asset.GetInstanceID())) continue;
                if (!result.Contains(asset)) result.Add(asset);
            }

            return result;
        }

        private void ApplyAssetSelection(List<Object> selectedObjects, Object? activeObject, string activePath,
            int activeInstanceId)
        {
            if (_disposed) return;
            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            var unique = new List<Object>();
            var seen = new HashSet<int>();
            foreach (var item in selectedObjects)
            {
                if (item == null || !seen.Add(item.GetInstanceID())) continue;
                unique.Add(item);
            }

            if (unique.Count == 0)
            {
                _selectedPath = string.Empty;
                _selectedInstanceId = 0;
                SetInternalSelection(Array.Empty<Object>());
            }
            else
            {
                if (activeObject == null || !unique.Contains(activeObject)) activeObject = unique[0];
                unique.Remove(activeObject);
                unique.Insert(0, activeObject);
                _selectedPath = activePath;
                _selectedInstanceId = activeInstanceId;
                if (unique.Count == 1) SetInternalSelection(activeObject);
                else SetInternalSelection(unique.ToArray());
            }

            UpdateRowSelection();
            UpdateBottomBar();
            UpdateToolbarStates();
            UpdateAssetMarkerButtonState();
            UpdateFavoriteButtonState();
        }

        private void HandleGridAssetClick(int visibleIndex, Object asset, string path, bool ctrl, bool shift)
        {
            if (_disposed || visibleIndex < 0 || visibleIndex >= _visibleEntries.Count) return;
            var assetId = asset.GetInstanceID();
            if (shift)
            {
                var anchorPath = string.IsNullOrEmpty(_selectionAnchorPath) ? _selectedPath : _selectionAnchorPath;
                var anchorIndex = FindVisibleEntryIndex(anchorPath);
                if (anchorIndex < 0) anchorIndex = visibleIndex;
                var selected = ctrl ? GetSelectedVisibleAssets() : new List<Object>();
                var start = Mathf.Min(anchorIndex, visibleIndex);
                var end = Mathf.Max(anchorIndex, visibleIndex);
                for (var index = start; index <= end; index++)
                {
                    var entry = _visibleEntries[index];
                    var rangeAsset = LoadAssetObject(entry.Path, entry.IsFolder);
                    if (rangeAsset != null && !selected.Contains(rangeAsset)) selected.Add(rangeAsset);
                }

                ApplyAssetSelection(selected, asset, path, assetId);
                return;
            }

            if (ctrl)
            {
                var selected = GetSelectedVisibleAssets();
                var existingIndex = selected.FindIndex(item => item.GetInstanceID() == assetId);
                if (existingIndex >= 0) selected.RemoveAt(existingIndex);
                else selected.Add(asset);
                _selectionAnchorPath = path;
                _selectionAnchorInstanceId = assetId;
                if (selected.Count == 0)
                {
                    ApplyAssetSelection(selected, null, string.Empty, 0);
                    return;
                }

                var active = selected[0];
                var activePath = AssetDatabase.GetAssetPath(active);
                var activeId = active.GetInstanceID();
                if (selected.Contains(asset))
                {
                    active = asset;
                    activePath = path;
                    activeId = assetId;
                }
                else if (_selectedInstanceId != assetId)
                {
                    var previous = selected.Find(item => item.GetInstanceID() == _selectedInstanceId);
                    if (previous != null)
                    {
                        active = previous;
                        activePath = _selectedPath;
                        activeId = _selectedInstanceId;
                    }
                }

                ApplyAssetSelection(selected, active, activePath, activeId);
                return;
            }

            _selectionAnchorPath = path;
            _selectionAnchorInstanceId = assetId;
            ApplyAssetSelection(new List<Object> { asset }, asset, path, assetId);
        }

        private void UpdateRowSelection()
        {
            if (ActiveIconSize <= 16f) SyncAssetTreeSelection();
            var selectedIds = GetSelectedInstanceIdSet();
            var hasExactActiveMatch = _selectedInstanceId != 0 && _rows.Any(entry =>
                string.Equals(entry.Path, _selectedPath, StringComparison.Ordinal) &&
                entry.InstanceId == _selectedInstanceId);
            foreach (var entry in _rows)
            {
                if (entry.Row == null) continue;
                var samePath = string.Equals(entry.Path, _selectedPath, StringComparison.Ordinal);
                var selected = selectedIds.Contains(entry.InstanceId) ||
                               (samePath && (_selectedInstanceId == 0 || entry.InstanceId == _selectedInstanceId ||
                                             !hasExactActiveMatch));
                entry.Row.EnableInClassList("utkp-pb-row--selected", selected);
            }

            UpdateFavoriteButtonState();
        }

        private bool IsOverSplitter(Vector2 panelPosition)
        {
            if (_splitter == null) return false;
            var bounds = _splitter.worldBound;
            return panelPosition.x >= bounds.xMin - 2f && panelPosition.x <= bounds.xMax + 2f &&
                   panelPosition.y >= bounds.yMin && panelPosition.y <= bounds.yMax;
        }

        private void OnOverlayPointerDownForSplitter(PointerDownEvent evt)
        {
            if (evt.button == 0 && !_resizingTree) ClearDragState();
            if (evt.button != 0 || _resizingTree) return;
            if (!IsOverSplitter(evt.position)) return;
            _resizingTree = true;
            var bounds = _splitter!.worldBound;
            _splitterDragOffset = Mathf.Clamp(evt.position.x - bounds.xMin, 0f, Mathf.Max(1f, bounds.width));
            _splitterHovered = true;
            try
            {
                _overlay.CapturePointer(evt.pointerId);
            }
            catch (Exception)
            {
                // Pointer capture is best-effort; trickle callbacks still track the drag inside the window.
            }

            evt.StopPropagation();
            _window.Repaint();
        }

        private void OnSplitterPointerMove(PointerMoveEvent evt)
        {
            if (_disposed) return;
            if (_resizingTree)
            {
                var localX = evt.position.x - _overlay.worldBound.x;
                _treeWidth = Mathf.Clamp(localX - _splitterDragOffset, 140f, 600f);
                _treePane.style.width = _treeWidth;
                _splitterHovered = true;
                _window.Repaint();
                return;
            }

            var hovered = IsOverSplitter(evt.position);
            if (hovered == _splitterHovered) return;
            _splitterHovered = hovered;
            _window.Repaint();
        }

        private void OnSplitterPointerLeave(PointerLeaveEvent evt)
        {
            if (_resizingTree || !_splitterHovered) return;
            _splitterHovered = false;
            _window.Repaint();
        }

        private void EndSplitterResize(int pointerId)
        {
            if (!_resizingTree) return;
            _resizingTree = false;
            EditorPrefs.SetFloat(TreeWidthPrefsPrefix + ProjectRoot.GetHashCode(), _treeWidth);
            try
            {
                if (_overlay.HasPointerCapture(pointerId)) _overlay.ReleasePointer(pointerId);
            }
            catch (Exception)
            {
                // Pointer capture may already be released.
            }

            _window.Repaint();
        }

        private void DrawSplitterCursor()
        {
            if (_disposed || _splitter == null || _overlay == null) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            var splitterBounds = _splitter.worldBound;
            var overlayBounds = _overlay.worldBound;
            var rect = new Rect(splitterBounds.xMin - overlayBounds.xMin - 2f, 0f,
                splitterBounds.width + 4f, Mathf.Max(1f, overlayBounds.height));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);
        }

        private void RunAfterRepaint(Action action)
        {
            // The native context menu blocks UI Toolkit repainting while it is open. Queue it for an IMGUI repaint
            // callback after one full repaint so the clicked row is already highlighted on screen underneath the menu.
            _pendingContextMenu = action;
            _pendingContextMenuRepaints = 1;
            _pendingContextMenuHandledFrame = -1;
            _window.Repaint();
        }

        private void FlushPendingContextMenu()
        {
            if (_pendingContextMenu == null) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            var frame = Time.frameCount;
            if (frame == _pendingContextMenuHandledFrame) return;
            _pendingContextMenuHandledFrame = frame;
            if (_pendingContextMenuRepaints > 0)
            {
                _pendingContextMenuRepaints--;
                _window.Repaint();
                return;
            }

            var action = _pendingContextMenu;
            _pendingContextMenu = null;
            action?.Invoke();
        }

        private void ShowAssetsMenuDeferred(Vector2 position)
        {
            ShowNativeMenuDeferred(new Rect(position.x, position.y, 0f, 0f), "Assets/");
        }

        private void ShowNativeMenuDeferred(Rect panelRect, string menuPath)
        {
            if (_disposed) return;
            // The native menu is async and blocks UI Toolkit repainting while open, so let the clicked row highlight
            // repaint first. The screen position is computed explicitly because EditorUtility.DisplayPopupMenu
            // converts GUI coordinates through the current GUIView, which is stale outside the window's own events.
            // Suppress row background transitions for this selection change so the old row cannot freeze mid-fade
            // under the menu while the new row fades in.
            _overlay.AddToClassList("utkp-pb--suppress-row-transition");
            _pendingNativeMenu = true;
            _pendingNativeMenuRect = panelRect;
            _pendingNativeMenuPath = menuPath;
            _pendingNativeMenuReadyAt = EditorApplication.timeSinceStartup + 0.04;
            _pendingNativeMenuPainted = false;
            _window.Repaint();
            if (_pendingNativeMenuPolling) return;
            _pendingNativeMenuPolling = true;
            PollPendingNativeMenuAsync().Forget();
        }

        private async UniTaskVoid PollPendingNativeMenuAsync()
        {
            var token = _lifetimeCts.Token;
            try
            {
                while (!token.IsCancellationRequested && _pendingNativeMenu)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, token);
                    if (_disposed || !_pendingNativeMenu) break;
                    var now = EditorApplication.timeSinceStartup;
                    if (now < _pendingNativeMenuReadyAt ||
                        (!_pendingNativeMenuPainted && now < _pendingNativeMenuReadyAt + 0.15))
                    {
                        _window.Repaint();
                        continue;
                    }

                    _pendingNativeMenu = false;
                    _pendingNativeMenuPolling = false;
                    var panelRect = _pendingNativeMenuRect;
                    var menuPath = _pendingNativeMenuPath;
                    var windowPosition = _window.position;
                    var screenRect = new Rect(windowPosition.x + panelRect.x, windowPosition.y + panelRect.y,
                        panelRect.width, panelRect.height);
                    try
                    {
                        Reflect.For(typeof(EditorUtility))
                            .Method("Internal_DisplayPopupMenu", screenRect, menuPath, null, 0, false)
                            .TryInvoke(out _);
                    }
                    finally
                    {
                        ResetNativeMenuMouseState();
                        _overlay.RemoveFromClassList("utkp-pb--suppress-row-transition");
                    }

                    return;
                }
            }
            catch (OperationCanceledException)
            {
                // The Project Browser view was detached.
            }
            finally
            {
                _pendingNativeMenuPolling = false;
            }
        }

        private void NotePendingNativeMenuRepaint()
        {
            if (!_pendingNativeMenu) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            _pendingNativeMenuPainted = true;
        }

        private static void ResetNativeMenuMouseState()
        {
            GUIUtility.hotControl = 0;
            var toolsType = ReflectionUtils.FindType("UnityEditor.Tools");
            if (toolsType != null) Reflect.For(toolsType).Field("s_ButtonDown").Set(-1);
        }

        private void ShowCurrentFolderContextMenu(Vector2 position)
        {
            _selectedPath = string.Empty;
            _selectedInstanceId = 0;
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_currentFolder);
            if (folderObject != null) SetInternalSelection(folderObject);
            UpdateRowSelection();
            UpdateBottomBar();
            ShowAssetsMenuDeferred(position);
        }

        private void ShowCreateMenu()
        {
            ShowNativeMenuDeferred(_createButton.worldBound, "Assets/Create");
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
            if (PopupListType == null || PopupListInputDataType == null || PopupListListElementType == null) return;
            var data = CreatePopupInputData(closeOnSelection: false, allowCustom: false, enableAutoCompletion: true,
                sortAlphabetically: false, maxCount: 0);
            if (data == null) return;
            foreach (var item in PopupTypeItems)
            {
                var selected = _typeFilter.Length != 0 &&
                               item.Types.Contains(_typeFilter, StringComparer.Ordinal);
                AddPopupElement(data, item.Label, item.Types, selected, 0f);
            }

            ShowPopupList(data, PopupMenuKind.Type, _typeButton.worldBound);
        }

        private void ShowLabelMenu()
        {
            if (PopupListType == null || PopupListInputDataType == null || PopupListListElementType == null) return;
            var data = CreatePopupInputData(closeOnSelection: false, allowCustom: true, enableAutoCompletion: true,
                sortAlphabetically: true, maxCount: 15);
            if (data == null) return;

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

            var filterPresent = false;
            foreach (var pair in labels)
            {
                var selected = string.Equals(_labelFilter, pair.Key, StringComparison.OrdinalIgnoreCase);
                filterPresent |= selected;
                AddPopupElement(data, pair.Key, new[] { pair.Key }, selected, pair.Value);
            }

            if (_labelFilter.Length != 0 && !filterPresent)
                AddPopupElement(data, _labelFilter, new[] { _labelFilter }, true, 0f);

            ShowPopupList(data, PopupMenuKind.Label, _labelButton.worldBound);
        }

        private void ShowLogMenu()
        {
            if (PopupListType == null || PopupListInputDataType == null || PopupListListElementType == null) return;
            var data = CreatePopupInputData(closeOnSelection: false, allowCustom: false, enableAutoCompletion: true,
                sortAlphabetically: true, maxCount: 2);
            if (data == null) return;
            AddPopupElement(data, "Warnings", new[] { "Warning" }, _logFilter == "Warnings", 0f);
            AddPopupElement(data, "Errors", new[] { "Error" }, _logFilter == "Errors", 0f);
            ShowPopupList(data, PopupMenuKind.Log, _logButton.worldBound);
        }

        private static object? CreatePopupInputData(bool closeOnSelection, bool allowCustom,
            bool enableAutoCompletion, bool sortAlphabetically, int maxCount)
        {
            if (PopupListInputDataType == null) return null;
            try
            {
                if (!ReflectionUtils.TryInstantiate<object>(PopupListInputDataType, null, out var data) ||
                    data == null) return null;
                var access = Reflect.For(data);
                access.Field("m_CloseOnSelection").Set(closeOnSelection);
                access.Field("m_AllowCustom").Set(allowCustom);
                access.Field("m_EnableAutoCompletion").Set(enableAutoCompletion);
                access.Field("m_SortAlphabetically").Set(sortAlphabetically);
                access.Field("m_MaxCount").Set(maxCount);
                return data;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void AddPopupElement(object data, string label, string[] types, bool selected, float score)
        {
            if (PopupListListElementType == null) return;
            try
            {
                if (!ReflectionUtils.TryInstantiate<object>(PopupListListElementType,
                        new object?[] { label, types, selected, score }, out var element) || element == null)
                    return;
                if (!Reflect.For(data).Field("m_ListElements").TryGet<IList>(out var list) || list == null) return;
                list.Add(element);
            }
            catch (Exception)
            {
                // A malformed menu item is skipped.
            }
        }

        private void ShowPopupList(object data, PopupMenuKind kind, Rect windowLocalRect)
        {
            if (PopupListType == null || PopupListSelectCallbackType == null) return;
            _popupMenuKind = kind;
            _popupInputData = data;
            try
            {
                var method = ReflectionUtils.FindMethod(typeof(ProjectBrowserRewriteView),
                    nameof(OnPopupListSelect));
                if (method == null) return;
                _popupSelectCallback = Delegate.CreateDelegate(PopupListSelectCallbackType, this, method, false);
                if (_popupSelectCallback == null) return;
                Reflect.For(data).Field("m_OnSelectCallback").Set(_popupSelectCallback);
                if (!ReflectionUtils.TryInstantiate<PopupWindowContent>(PopupListType, new object?[] { data },
                        out var popup) || popup == null) return;

                var activatorRect = windowLocalRect;
                var windowPosition = _window.position;
                activatorRect.x += windowPosition.x;
                activatorRect.y += windowPosition.y;
                try
                {
                    var guiOffset = GUIUtility.GUIToScreenPoint(Vector2.zero);
                    activatorRect.x -= guiOffset.x;
                    activatorRect.y -= guiOffset.y;
                }
                catch (Exception)
                {
                    // If no IMGUI view is active, keep the window-local rect as a best effort.
                }

                UnityEditor.PopupWindow.Show(activatorRect, popup);
            }
            catch (Exception)
            {
                // Keep the Project window usable if Unity changes its internal PopupList API.
            }
        }

        private void OnPopupListSelect(object element)
        {
            if (_popupInputData == null || element == null) return;
            try
            {
                var selectedProperty = Reflect.For(element).Property("selected");
                var wasSelected = selectedProperty.TryGet<bool>(out var current) && current;
                if (Reflect.For(_popupInputData).Field("m_ListElements").TryGet<IList>(out var elements) &&
                    elements != null)
                {
                    foreach (var other in elements)
                    {
                        if (other == null || ReferenceEquals(other, element)) continue;
                        Reflect.For(other).Property("selected").Set(false);
                    }
                }

                var selected = !wasSelected;
                selectedProperty.Set(selected);
                var text = Reflect.For(element).Property("text").TryGet<string>(out var label)
                    ? label ?? string.Empty
                    : string.Empty;
                var types = Reflect.For(element).Property("types").TryGet<IEnumerable<string>>(out var typeValues)
                    ? (typeValues ?? Enumerable.Empty<string>()).Where(value => !string.IsNullOrEmpty(value)).ToArray()
                    : Array.Empty<string>();
                switch (_popupMenuKind)
                {
                    case PopupMenuKind.Type:
                        _typeFilter = selected ? types.FirstOrDefault() ?? string.Empty : string.Empty;
                        break;
                    case PopupMenuKind.Label:
                        _labelFilter = selected ? types.FirstOrDefault() ?? text : string.Empty;
                        break;
                    case PopupMenuKind.Log:
                        _logFilter = selected ? text : string.Empty;
                        break;
                }

                UpdateToolbarStates();
                RefreshAssets();
            }
            catch (Exception)
            {
                // Ignore malformed PopupList elements.
            }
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

        private static void AttachButtonIcon(Button button, string iconName, string? extraClass = null)
        {
            var image = new Image
            {
                image = EditorGUIUtility.IconContent(iconName).image,
                pickingMode = PickingMode.Ignore
            };
            image.AddToClassList("utkp-pb-button-icon");
            image.AddToClassList(extraClass ?? "utkp-pb-toolbar-icon");
            button.Add(image);
        }

        private static void AttachEmbeddedIcon(Button button, string iconName)
        {
            var image = new Image
            {
                image = EditorGUIUtility.IconContent(iconName).image,
                pickingMode = PickingMode.Ignore
            };
            image.AddToClassList("utkp-pb-button-icon");
            image.AddToClassList("utkp-pb-embedded-icon");
            button.Add(image);
        }

        private static void StyleIcon(Image image, float size)
        {
            image.style.width = size;
            image.style.height = size;
            image.scaleMode = ScaleMode.ScaleToFit;
        }

        private static void SetActive(Button button, bool active)
        {
            button.EnableInClassList("utkp-pb-button--active", active);
        }

        private void SetInternalSelection(Object? selected)
        {
            _internalSelectionIds.Clear();
            if (selected != null) _internalSelectionIds.Add(selected.GetInstanceID());
            Selection.activeObject = selected;
        }

        private void SetInternalSelection(Object[] selected)
        {
            _internalSelectionIds.Clear();
            foreach (var item in selected)
                if (item != null) _internalSelectionIds.Add(item.GetInstanceID());
            Selection.objects = selected;
        }

        private bool ConsumeInternalSelection()
        {
            if (_internalSelectionIds.Count == 0) return false;
            var ids = Selection.instanceIDs;
            if (ids.Length == 0)
            {
                _internalSelectionIds.Clear();
                return false;
            }

            foreach (var id in ids)
            {
                if (_internalSelectionIds.Contains(id)) continue;
                _internalSelectionIds.Clear();
                return false;
            }

            return true;
        }

        internal void HandleEditorSelectionChanged() => OnSelectionChanged();

        private void PollExternalSelection()
        {
            if (_disposed) return;
            var ids = Selection.instanceIDs;
            var hash = 17;
            if (ids != null)
            {
                foreach (var id in ids) hash = unchecked(hash * 31 + id);
                hash = unchecked(hash * 31 + ids.Length);
            }

            hash = unchecked(hash * 31 + Selection.activeInstanceID);
            if (hash == _lastPolledSelectionHash) return;
            _lastPolledSelectionHash = hash;
            OnSelectionChanged();
        }

        private void OnSelectionChanged()
        {
            if (_disposed) return;
            if (!string.IsNullOrEmpty(_pendingCreatePath))
            {
                UpdateRowSelection();
                UpdateAssetMarkerButtonState();
                UpdateFavoriteButtonState();
                return;
            }

            var active = Selection.activeObject;
            var path = active != null ? AssetDatabase.GetAssetPath(active) : string.Empty;
            var instanceId = active != null ? active.GetInstanceID() : 0;
            if (ConsumeInternalSelection())
            {
                UpdateRowSelection();
                UpdateAssetMarkerButtonState();
                UpdateFavoriteButtonState();
                return;
            }

            if (string.IsNullOrEmpty(path))
            {
                if (!string.IsNullOrEmpty(_selectedPath) || _selectedInstanceId != 0 || _treePaneActive ||
                    !string.IsNullOrEmpty(_selectedTreeFolder))
                {
                    _selectedPath = string.Empty;
                    _selectedInstanceId = 0;
                    _selectionAnchorPath = string.Empty;
                    _selectionAnchorInstanceId = 0;
                    _treePaneActive = false;
                    _selectedTreeFolder = string.Empty;
                    UpdateRowSelection();
                    UpdateBottomBar();
                }

                UpdateAssetMarkerButtonState();
                UpdateFavoriteButtonState();
                return;
            }

            if ((string.Equals(_selectedPath, path, StringComparison.Ordinal) &&
                 _selectedInstanceId == instanceId) ||
                (_treePaneActive && !string.IsNullOrEmpty(_selectedTreeFolder) &&
                 string.Equals(_selectedTreeFolder, path, StringComparison.OrdinalIgnoreCase)))
            {
                UpdateRowSelection();
                UpdateAssetMarkerButtonState();
                UpdateFavoriteButtonState();
                return;
            }

            if (IsSearching)
            {
                _treePaneActive = false;
                _selectedTreeFolder = string.Empty;
                _selectedPath = path;
                _selectedInstanceId = instanceId;
                if (FindVisibleEntryIndex() >= 0)
                {
                    UpdateRowSelection();
                    UpdateBottomBar();
                    UpdateAssetMarkerButtonState();
                    UpdateFavoriteButtonState();
                    ScheduleAssetReveal(path, instanceId, false);
                    return;
                }
            }

            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            _selectedPath = path;
            _selectedInstanceId = instanceId;
            RevealAssetPath(path, instanceId, false, true);
        }

        private void OnWindowKeyDown(KeyDownEvent evt)
        {
            if (_disposed || _renameField != null) return;
            var control = evt.ctrlKey || evt.commandKey;
            if (control && evt.keyCode == KeyCode.F)
            {
                _searchField.Focus();
                _searchField.SelectAll();
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if (IsTextInputFocused()) return;

            if (control && evt.keyCode == KeyCode.LeftBracket)
            {
                NavigateHistory(-1);
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if (control && evt.keyCode == KeyCode.RightBracket)
            {
                NavigateHistory(1);
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if (evt.keyCode == KeyCode.Backspace && !evt.altKey && !control)
            {
                evt.StopPropagation();
                evt.PreventDefault();
                NavigateToParentFolder();
                return;
            }

            if (!evt.altKey && (evt.keyCode == KeyCode.UpArrow || evt.keyCode == KeyCode.DownArrow ||
                                evt.keyCode == KeyCode.LeftArrow || evt.keyCode == KeyCode.RightArrow))
            {
                if (TryMoveKeyboardSelection(evt.keyCode))
                {
                    evt.StopPropagation();
                    evt.PreventDefault();
                    return;
                }
            }

            if (!control && evt.shiftKey && evt.keyCode == KeyCode.D)
            {
                evt.StopPropagation();
                evt.PreventDefault();
                ClearAssetSelection();
                return;
            }

            if (evt.keyCode == KeyCode.F2)
            {
                evt.StopPropagation();
                BeginInlineRename();
                return;
            }

            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                if (OpenSelectedItem()) evt.StopPropagation();
                return;
            }

            if (evt.keyCode == KeyCode.Delete)
            {
                if (HasProjectSelection() && ExecuteNativeDelete()) evt.StopPropagation();
                return;
            }

            if (!control) return;
            switch (evt.keyCode)
            {
                case KeyCode.A:
                    evt.StopPropagation();
                    evt.PreventDefault();
                    SelectAllVisibleAssets();
                    break;
                case KeyCode.R:
                    evt.StopPropagation();
                    evt.PreventDefault();
                    AssetDatabase.Refresh();
                    break;
                case KeyCode.D:
                    if (!HasProjectSelection()) return;
                    evt.StopPropagation();
                    EditorApplication.ExecuteMenuItem("Edit/Duplicate");
                    break;
                case KeyCode.C:
                    if (!HasProjectSelection()) return;
                    evt.StopPropagation();
                    EditorApplication.ExecuteMenuItem("Edit/Copy");
                    break;
                case KeyCode.V:
                    evt.StopPropagation();
                    EditorApplication.ExecuteMenuItem("Edit/Paste");
                    break;
                case KeyCode.X:
                    if (!HasProjectSelection()) return;
                    evt.StopPropagation();
                    EditorApplication.ExecuteMenuItem("Edit/Cut");
                    break;
            }
        }

        private bool IsTextInputFocused()
        {
            var focused = _window.rootVisualElement.focusController?.focusedElement as VisualElement;
            for (var current = focused; current != null; current = current.parent)
            {
                if (current is TextField) return true;
            }

            return false;
        }

        private bool HasProjectSelection()
        {
            return !string.IsNullOrEmpty(_selectedPath) ||
                   (!string.IsNullOrEmpty(_selectedTreeFolder) && IsRealDirectoryPath(_selectedTreeFolder));
        }

        private bool OpenSelectedItem()
        {
            if (_treePaneActive && !string.IsNullOrEmpty(_selectedTreeFolder))
            {
                if (AssetDatabase.IsValidFolder(_selectedTreeFolder))
                {
                    SelectFolder(_selectedTreeFolder, true);
                    return true;
                }
            }

            var path = _selectedPath;
            if (string.IsNullOrEmpty(path)) return false;
            if (AssetDatabase.IsValidFolder(path))
            {
                SelectFolder(path);
                return true;
            }

            var active = Selection.activeObject;
            if (active != null)
            {
                AssetDatabase.OpenAsset(active);
                return true;
            }

            var main = AssetDatabase.LoadMainAssetAtPath(path);
            if (main == null) return false;
            AssetDatabase.OpenAsset(main);
            return true;
        }

        private static bool ExecuteNativeDelete()
        {
            var type = ReflectionUtils.FindType("UnityEditor.ProjectBrowser");
            if (type == null) return false;
            try
            {
                if (Reflect.For(type).Method("CanDeleteSelectedAssets").TryInvoke(out var result) &&
                    result is bool canDelete && canDelete)
                {
                    return Reflect.For(type).Method("DeleteSelectedAssets", true).TryInvoke(out _);
                }
            }
            catch (Exception)
            {
                // Fall back to Unity's Edit menu command below.
            }

            return EditorApplication.ExecuteMenuItem("Edit/Delete");
        }

        internal void BeginCreateAsset(int instanceID, EndNameEditAction endAction, string pathName, Texture2D icon,
            string resourceFile, bool selectAssetBeingCreated)
        {
            if (_disposed) return;
            if (_renameField != null) EndInlineRename(true);
            if (!string.IsNullOrEmpty(_pendingCreatePath)) CancelPendingCreate();
            if (string.IsNullOrEmpty(pathName)) return;

            if (IsSearching) ClearSearchFields();
            _activeTagId = string.Empty;
            var normalized = pathName.Replace('\\', '/');
            var dueFolderSuffix = normalized.EndsWith("/", StringComparison.Ordinal);
            var isFolder = dueFolderSuffix ||
                           (endAction != null &&
                            endAction.GetType().Name.IndexOf("Folder", StringComparison.Ordinal) >= 0);
            normalized = normalized.TrimEnd('/');
            var isAbsolute = normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                             normalized.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase);
            if (!isAbsolute)
            {
                var baseFolder = string.IsNullOrEmpty(_currentFolder)
                    ? "Assets"
                    : _currentFolder.Replace('\\', '/').TrimEnd('/');
                normalized = baseFolder + "/" + normalized.TrimStart('/');
            }

            var targetFolder = GetContainingFolderForPath(normalized);
            if (string.IsNullOrEmpty(targetFolder) || !FolderExists(targetFolder)) targetFolder = "Assets";
            var candidateName = Path.GetFileName(normalized);
            if (string.IsNullOrEmpty(candidateName)) return;
            var candidatePath = targetFolder + "/" + candidateName;
            var uniquePath = AssetDatabase.GenerateUniqueAssetPath(candidatePath);
            if (isFolder && Directory.Exists(ToAbsolutePath(uniquePath)))
            {
                var baseName = Path.GetFileName(uniquePath);
                for (var suffix = 1; suffix < 10000; suffix++)
                {
                    var next = targetFolder + "/" + baseName + " " + suffix;
                    if (Directory.Exists(ToAbsolutePath(next))) continue;
                    uniquePath = next;
                    break;
                }
            }

            _pendingCreatePath = uniquePath;
            _pendingCreateFolder = targetFolder;
            _pendingCreateExtension = isFolder ? string.Empty : Path.GetExtension(uniquePath);
            _pendingCreateResourceFile = resourceFile ?? string.Empty;
            _pendingCreateInstanceId = instanceID;
            _pendingCreateAction = endAction;
            _pendingCreateIcon = icon;
            _pendingCreateIsFolder = isFolder;

            var folderChanged = !string.Equals(_currentFolder, targetFolder, StringComparison.Ordinal);
            _currentFolder = targetFolder;
            if (!_navigatingHistory && folderChanged) RecordFolderHistory(targetFolder);
            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            _selectedPath = uniquePath;
            _selectedInstanceId = instanceID;
            _selectionAnchorPath = uniquePath;
            _selectionAnchorInstanceId = instanceID;
            if (selectAssetBeingCreated)
                Selection.activeObject = instanceID == 0 ? null : EditorUtility.InstanceIDToObject(instanceID);
            SyncTreeSelection(targetFolder);
            RefreshTree();
            RefreshAssets();
            SchedulePendingCreateRename(uniquePath);
            _window.Repaint();
        }

        private void SchedulePendingCreateRename(string path)
        {
            if (_disposed || string.IsNullOrEmpty(path)) return;
            ScheduleAssetReveal(path, _pendingCreateInstanceId, false);
            var attempts = 0;
            IVisualElementScheduledItem? item = null;
            item = _overlay.schedule.Execute(() =>
            {
                if (_disposed || !IsPendingCreatePath(path) || _renameField != null) return;
                if (BeginInlineRename()) return;
                if (++attempts >= 6) return;
                item?.ExecuteLater(16);
            });
            item.ExecuteLater(0);
        }

        private void CompletePendingCreate(string value)
        {
            if (string.IsNullOrEmpty(_pendingCreatePath) || _pendingCreateAction == null)
            {
                ClearPendingCreateState();
                return;
            }

            var name = (value ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name) || name == "." || name == ".." ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                CancelPendingCreate();
                return;
            }

            var extension = _pendingCreateExtension;
            var fileName = _pendingCreateIsFolder || string.IsNullOrEmpty(extension) ||
                           name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                ? name
                : name + extension;
            var pathName = _pendingCreateFolder.TrimEnd('/') + "/" + fileName;
            var action = _pendingCreateAction;
            var instanceId = _pendingCreateInstanceId;
            var resourceFile = _pendingCreateResourceFile;
            ClearPendingCreateState();
            InvokeEndNameEditAction(action, instanceId, pathName, resourceFile, true);
            RefreshAfterCreateAction(pathName);
        }

        private void CancelPendingCreate()
        {
            if (string.IsNullOrEmpty(_pendingCreatePath))
            {
                ClearPendingCreateState();
                return;
            }

            var pathName = _pendingCreatePath;
            var action = _pendingCreateAction;
            var instanceId = _pendingCreateInstanceId;
            var resourceFile = _pendingCreateResourceFile;
            ClearPendingCreateState();
            if (action != null) InvokeEndNameEditAction(action, instanceId, pathName, resourceFile, false);
            _selectedPath = string.Empty;
            _selectedInstanceId = 0;
            _selectionAnchorPath = string.Empty;
            _selectionAnchorInstanceId = 0;
            RefreshTree();
            RefreshAssets();
            _window.Repaint();
        }

        private void ClearPendingCreateState()
        {
            _pendingCreatePath = string.Empty;
            _pendingCreateFolder = string.Empty;
            _pendingCreateExtension = string.Empty;
            _pendingCreateResourceFile = string.Empty;
            _pendingCreateInstanceId = 0;
            _pendingCreateAction = null;
            _pendingCreateIcon = null;
            _pendingCreateIsFolder = false;
        }

        private static bool InvokeEndNameEditAction(EndNameEditAction action, int instanceId, string pathName,
            string resourceFile, bool accepted)
        {
            try
            {
                if (Reflect.For(typeof(ProjectWindowUtil))
                    .Method("EndNameEditAction", action, instanceId, pathName, resourceFile, accepted)
                    .TryInvoke(out _)) return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("UI Toolkit Patches: failed to finish asset creation: " + exception);
            }

            var uniquePath = AssetDatabase.GenerateUniqueAssetPath(pathName);
            try
            {
                if (accepted) action.Action(instanceId, uniquePath, resourceFile);
                else action.Cancelled(instanceId, uniquePath, resourceFile);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                return false;
            }
            finally
            {
                try
                {
                    action.CleanUp();
                }
                catch (Exception)
                {
                    // The callback may already have been cleaned up by Unity.
                }
            }
        }

        private void RefreshAfterCreateAction(string requestedPath)
        {
            var active = Selection.activeObject;
            var activePath = active != null ? AssetDatabase.GetAssetPath(active) : string.Empty;
            var createdPath = !string.IsNullOrEmpty(activePath)
                ? activePath.Replace('\\', '/').TrimEnd('/')
                : requestedPath.Replace('\\', '/').TrimEnd('/');
            var folder = GetContainingFolderForPath(createdPath);
            if (!string.IsNullOrEmpty(folder) && FolderExists(folder))
            {
                var folderChanged = !string.Equals(_currentFolder, folder, StringComparison.Ordinal);
                _currentFolder = folder;
                if (!_navigatingHistory && folderChanged) RecordFolderHistory(folder);
            }

            _treePaneActive = false;
            _selectedTreeFolder = string.Empty;
            _selectedPath = createdPath;
            _selectedInstanceId = active != null ? active.GetInstanceID() : 0;
            _selectionAnchorPath = createdPath;
            _selectionAnchorInstanceId = _selectedInstanceId;
            _subFolders.Clear();
            _folderDisplayNames.Clear();
            _folderIcons.Clear();
            _folderOverlayIcons.Clear();
            _folderPackageHighlights.Clear();
            _subAssetCache.Clear();
            SyncTreeSelection(_currentFolder);
            RefreshTree();
            RefreshAssets();
            _window.Repaint();
        }

        internal static bool TryBeginInlineRename(EditorWindow? window)
        {
            if (Views.Count == 0) return false;
            ProjectBrowserRewriteView? view = null;
            if (window != null && Views.TryGetValue(window, out var exact)) view = exact;
            if (view == null) view = Views.Values.FirstOrDefault(item => !item._disposed);
            if (view == null) return false;
            view.BeginInlineRename();
            return true;
        }

        private bool BeginInlineRename()
        {
            if (_disposed || _renameField != null) return false;
            if (!TryResolveRenameTarget(out var targetPath, out var label) || label == null) return false;
            if (label.panel == null || _overlay.panel == null) return false;

            var fileName = Path.GetFileName(targetPath.Replace('\\', '/'));
            if (string.IsNullOrEmpty(fileName)) return false;
            var pendingCreate = IsPendingCreatePath(targetPath);
            var initialName = pendingCreate && !_pendingCreateIsFolder
                ? Path.GetFileNameWithoutExtension(fileName)
                : fileName;
            if (string.IsNullOrEmpty(initialName)) initialName = fileName;
            var overlayBounds = _overlay.worldBound;
            var labelBounds = label.worldBound;
            if (labelBounds.xMax < overlayBounds.xMin || labelBounds.xMin > overlayBounds.xMax ||
                labelBounds.yMax < overlayBounds.yMin || labelBounds.yMin > overlayBounds.yMax) return false;

            _renamePath = targetPath;
            _renameIsFolder = AssetDatabase.IsValidFolder(targetPath);
            _renameHiddenLabel = label;
            label.style.visibility = Visibility.Hidden;
            label.RegisterCallback<GeometryChangedEvent>(OnRenameLabelGeometryChanged);

            _renameField = new TextField { name = "renameField", value = initialName };
            _renameField.AddToClassList("utkp-pb-rename-field");
            _renameField.style.position = Position.Absolute;
            _renameField.style.height = 18f;
            PositionInlineRenameField();
            _renameField.RegisterCallback<KeyDownEvent>(OnRenameFieldKeyDown, TrickleDown.TrickleDown);
            _renameField.RegisterCallback<FocusOutEvent>(OnRenameFieldFocusOut);
            _overlay.Add(_renameField);
            _overlay.schedule.Execute(() =>
            {
                if (!_disposed && _renameField != null) PositionInlineRenameField();
            }).ExecuteLater(0);
            FocusRenameFieldAsync().Forget();
            return true;
        }

        private void OnRenameLabelGeometryChanged(GeometryChangedEvent evt)
        {
            if (_disposed || _renameField == null) return;
            PositionInlineRenameField();
        }

        private void PositionInlineRenameField()
        {
            if (_disposed || _renameField == null || _renameHiddenLabel == null) return;
            if (_renameHiddenLabel.panel == null || _overlay.panel == null) return;
            var overlayBounds = _overlay.worldBound;
            var labelBounds = _renameHiddenLabel.worldBound;
            if (float.IsNaN(labelBounds.width) || float.IsNaN(labelBounds.height) ||
                labelBounds.width <= 0f || labelBounds.height <= 0f) return;
            var left = labelBounds.x - overlayBounds.x - 2f;
            var top = labelBounds.y - overlayBounds.y - 1f;
            var availableWidth = overlayBounds.xMax - labelBounds.x - 6f;
            var width = Mathf.Max(90f, Mathf.Min(labelBounds.width + 46f, availableWidth));
            _renameField.style.left = left;
            _renameField.style.top = top;
            _renameField.style.width = width;
        }

        private bool TryResolveRenameTarget(out string targetPath, out Label? label)
        {
            targetPath = string.Empty;
            label = null;
            if (_treePaneActive)
            {
                var folder = _selectedTreeFolder.Replace('\\', '/').TrimEnd('/');
                if (string.IsNullOrEmpty(folder) || folder == "Assets" || folder == "Packages" ||
                    folder.StartsWith("Packages/", StringComparison.Ordinal) ||
                    !Directory.Exists(ToAbsolutePath(folder))) return false;
                targetPath = folder;
                foreach (var row in _treeItemRows)
                {
                    if (row == null || row.panel == null || row.userData is not FolderNode node) continue;
                    if (!string.Equals(node.Path, folder, StringComparison.OrdinalIgnoreCase)) continue;
                    label = row.Q<Label>("nameLabel");
                    return label != null;
                }

                return false;
            }

            var selected = _selectedPath.Replace('\\', '/').TrimEnd('/');
            if (string.IsNullOrEmpty(selected) || selected == "Assets" || selected == "Packages" ||
                selected.StartsWith("Packages/", StringComparison.Ordinal)) return false;
            var isFolder = AssetDatabase.IsValidFolder(selected);
            if (!isFolder && !IsPendingCreatePath(selected) && !File.Exists(ToAbsolutePath(selected))) return false;
            targetPath = selected;

            if (ActiveIconSize > 16f)
            {
                foreach (var row in _rows)
                {
                    if (row == null || row.IsSubAsset || row.Row == null || row.Row.panel == null) continue;
                    if (!string.Equals(row.Path, selected, StringComparison.Ordinal)) continue;
                    label = row.Row.Q<Label>(className: "utkp-pb-row-label");
                    return label != null;
                }

                return false;
            }

            foreach (var pair in _assetTreeVisibleEntries)
            {
                var row = pair.Key;
                var entry = pair.Value;
                if (row == null || row.panel == null || entry == null || entry.IsSubAsset) continue;
                if (!string.Equals(entry.Path, selected, StringComparison.Ordinal)) continue;
                label = row.Q<Label>("nameLabel");
                return label != null;
            }

            return false;
        }

        private void OnRenameFieldKeyDown(KeyDownEvent evt)
        {
            if (_renameField == null) return;
            if (evt.keyCode == KeyCode.Escape)
            {
                evt.StopPropagation();
                CancelInlineRename();
                return;
            }

            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                evt.StopPropagation();
                EndInlineRename(true);
            }
        }

        private void OnRenameFieldFocusOut(FocusOutEvent evt)
        {
            if (_renameField == null || _renameFinishing) return;
            EndInlineRename(true);
        }

        private void CancelInlineRename()
        {
            if (_renameFinishing) return;
            EndInlineRename(false);
        }

        private void EndInlineRename(bool commit)
        {
            if (_renameFinishing) return;
            if (_renameField == null && _renameHiddenLabel == null) return;
            _renameFinishing = true;
            var field = _renameField;
            var path = _renamePath;
            var isFolder = _renameIsFolder;
            var value = field?.value ?? string.Empty;
            var hidden = _renameHiddenLabel;
            _renameField = null;
            _renameHiddenLabel = null;
            _renamePath = string.Empty;
            _renameIsFolder = false;
            if (hidden != null)
            {
                hidden.UnregisterCallback<GeometryChangedEvent>(OnRenameLabelGeometryChanged);
                hidden.style.visibility = Visibility.Visible;
            }
            try
            {
                field?.RemoveFromHierarchy();
            }
            catch (Exception)
            {
                // The overlay may already be detached.
            }
            _renameFinishing = false;
            if (IsPendingCreatePath(path))
            {
                if (commit) CompletePendingCreate(value);
                else CancelPendingCreate();
            }
            else if (commit && !string.IsNullOrEmpty(path))
            {
                PerformInlineRename(path, isFolder, value);
            }

            RestoreInlineRenameFocus();
        }

        private void RestoreInlineRenameFocus()
        {
            if (_disposed) return;
            RestoreInlineRenameFocusAsync().Forget();
        }

        private void PerformInlineRename(string path, bool isFolder, string value)
        {
            value = value.Trim();
            if (string.IsNullOrEmpty(value)) return;
            if (value == "." || value == ".." || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
            var normalized = path.Replace('\\', '/').TrimEnd('/');
            var existingName = Path.GetFileName(normalized);
            if (string.IsNullOrEmpty(existingName) || string.Equals(existingName, value, StringComparison.Ordinal))
                return;
            var parent = Path.GetDirectoryName(normalized)?.Replace('\\', '/') ?? string.Empty;
            var extension = isFolder ? string.Empty : Path.GetExtension(normalized);
            string renameName;
            string newFileName;
            string? moveDestination = null;
            if (isFolder || string.IsNullOrEmpty(extension))
            {
                newFileName = value;
                renameName = value;
            }
            else if (value.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                newFileName = value;
                renameName = Path.GetFileNameWithoutExtension(value);
            }
            else if (!Path.HasExtension(value))
            {
                newFileName = value + extension;
                renameName = value;
            }
            else
            {
                newFileName = value;
                renameName = string.Empty;
                moveDestination = (string.IsNullOrEmpty(parent) ? string.Empty : parent + "/") + newFileName;
            }

            var error = moveDestination != null
                ? AssetDatabase.MoveAsset(normalized, moveDestination)
                : AssetDatabase.RenameAsset(normalized, renameName);
            if (!string.IsNullOrEmpty(error))
            {
                Debug.LogWarning("UI Toolkit Patches: rename failed: " + error);
                return;
            }

            var newPath = (string.IsNullOrEmpty(parent) ? string.Empty : parent + "/") + newFileName;
            if (string.Equals(_selectedPath, path, StringComparison.Ordinal)) _selectedPath = newPath;
            if (string.Equals(_selectedTreeFolder, path, StringComparison.OrdinalIgnoreCase))
                _selectedTreeFolder = newPath;
            if (string.Equals(_currentFolder, path, StringComparison.OrdinalIgnoreCase)) _currentFolder = newPath;
            _subFolders.Clear();
            _folderDisplayNames.Clear();
            _folderIcons.Clear();
            _folderOverlayIcons.Clear();
            _subAssetCache.Clear();
            RefreshTree();
            RefreshAssets();
        }

        private void UpdateWindowFocusVisual()
        {
            if (_disposed) return;
            var focused = EditorApplication.isFocused && ReferenceEquals(EditorWindow.focusedWindow, _window);
            if (focused == _lastWindowFocused) return;
            _lastWindowFocused = focused;
            _overlay.EnableInClassList("utkp-pb--unfocused", !focused);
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
            if ((evt.pressedButtons & 1) == 0)
            {
                ClearDragState();
                return;
            }

            var position = new Vector2(evt.position.x, evt.position.y);
            if (!_dragging)
            {
                if ((position - _dragStartPosition).sqrMagnitude < 25f) return;
                _dragging = true;
                EnsureDragGhost();
                StartNativeDrag();
            }

            UpdateDragVisual(position);
        }

        private void EnsureDragGhost()
        {
            if (_dragGhost != null) return;
            _dragGhost = new VisualElement { pickingMode = PickingMode.Ignore };
            _dragGhost.AddToClassList("utkp-pb-drag-ghost");
            _dragGhostLabel = new Label(GetAssetDisplayName(_dragCandidatePath, _dragCandidateIsFolder));
            _dragGhostLabel.AddToClassList("utkp-pb-drag-ghost-label");
            _dragGhost.Add(_dragGhostLabel);
            _overlay.Add(_dragGhost);
        }

        private void StartNativeDrag()
        {
            if (_nativeDragActive || string.IsNullOrEmpty(_dragCandidatePath)) return;
            var asset = LoadAssetObject(_dragCandidatePath, _dragCandidateIsFolder);
            if (asset == null) return;
            try
            {
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new[] { asset };
                DragAndDrop.paths = new[] { _dragCandidatePath };
                var currentEvent = Event.current;
                if (currentEvent != null &&
                    (currentEvent.type == EventType.MouseDown || currentEvent.type == EventType.MouseDrag))
                {
                    DragAndDrop.StartDrag(GetAssetDisplayName(_dragCandidatePath, _dragCandidateIsFolder));
                    _nativeDragActive = true;
                }
            }
            catch (Exception)
            {
                _nativeDragActive = false;
            }
        }

        private void UpdateDragVisual(Vector2 panelPosition)
        {
            var overlayBounds = _overlay.worldBound;
            if (_dragGhost != null)
            {
                _dragGhost.style.display = DisplayStyle.Flex;
                _dragGhost.style.left = panelPosition.x - overlayBounds.x + 10f;
                _dragGhost.style.top = panelPosition.y - overlayBounds.y + 8f;
            }

            var target = FindDropTarget(panelPosition);
            if (_dragGhostLabel != null)
            {
                var sourceName = GetAssetDisplayName(_dragCandidatePath, _dragCandidateIsFolder);
                _dragGhostLabel.text = string.IsNullOrEmpty(target)
                    ? sourceName
                    : "Move " + sourceName + " to " + GetAssetDisplayName(target.TrimEnd('/'), true);
            }
        }

        private static bool TryGetExternalObjectDrop(out Object[] references)
        {
            references = Array.Empty<Object>();
            var objects = DragAndDrop.objectReferences;
            if (objects == null || objects.Length == 0) return false;
            var valid = objects.Where(item => item != null).ToArray();
            if (valid.Length == 0) return false;
            references = valid;
            return true;
        }

        private bool TryGetExternalObjectDropTarget(Vector2 panelPosition, out string targetPath,
            out int targetInstanceId)
        {
            targetPath = string.Empty;
            targetInstanceId = 0;
            var panel = _overlay.panel;
            if (panel == null) return false;
            var picked = panel.Pick(panelPosition);
            for (var current = picked; current != null && !ReferenceEquals(current, _overlay);
                 current = current.parent)
            {
                if (current.userData is DropTarget dropTarget && !string.IsNullOrEmpty(dropTarget.Path))
                {
                    targetPath = dropTarget.Path;
                    break;
                }

                if (current.userData is FolderNode node && !node.IsSaved && !string.IsNullOrEmpty(node.Path) &&
                    Directory.Exists(ToAbsolutePath(node.Path)))
                {
                    targetPath = node.Path;
                    break;
                }

                if (current.userData is AssetTreeEntry entry && !string.IsNullOrEmpty(entry.Path))
                {
                    targetPath = entry.Path;
                    break;
                }

                if (ReferenceEquals(current, _rightPane))
                {
                    targetPath = _currentFolder;
                    break;
                }
            }

            if (string.IsNullOrEmpty(targetPath)) return false;
            targetPath = targetPath.Replace('\\', '/').TrimEnd('/');
            var isFolder = AssetDatabase.IsValidFolder(targetPath) || targetPath == "Assets" ||
                           targetPath == "Packages" || Directory.Exists(ToAbsolutePath(targetPath));
            var targetObject = isFolder
                ? AssetDatabase.LoadAssetAtPath<DefaultAsset>(targetPath)
                : AssetDatabase.LoadMainAssetAtPath(targetPath);
            targetObject ??= AssetDatabase.LoadMainAssetAtPath(targetPath);
            if (targetObject == null) return false;
            targetInstanceId = targetObject.GetInstanceID();
            return true;
        }

        private static DragAndDropVisualMode EvaluateNativeProjectDrop(int targetInstanceId, string targetPath,
            bool perform)
        {
            if (ProjectBrowserDropMethod == null || string.IsNullOrEmpty(targetPath))
                return DragAndDropVisualMode.None;
            try
            {
                var result = ProjectBrowserDropMethod.Invoke(null,
                    new object[] { targetInstanceId, targetPath, perform });
                return result is DragAndDropVisualMode mode ? mode : DragAndDropVisualMode.None;
            }
            catch (Exception exception)
            {
                if (perform)
                {
                    Debug.LogWarning("UI Toolkit Patches: project browser drop failed: " +
                                     exception.GetBaseException().Message);
                }

                return DragAndDropVisualMode.Rejected;
            }
        }

        private static string GetExternalDragReferenceName(Object[] references)
        {
            if (references.Length != 1) return references.Length + " items";
            var reference = references[0];
            var path = AssetDatabase.GetAssetPath(reference);
            if (!string.IsNullOrEmpty(path)) return Path.GetFileName(path);
            return string.IsNullOrEmpty(reference.name) ? reference.GetType().Name : reference.name;
        }

        private void UpdateExternalObjectDragVisual(Vector2 panelPosition, Object[] references,
            string targetPath, DragAndDropVisualMode mode)
        {
            if (references.Length == 0 || string.IsNullOrEmpty(targetPath) ||
                mode == DragAndDropVisualMode.None || mode == DragAndDropVisualMode.Rejected)
            {
                ClearExternalDragVisual();
                return;
            }

            var targetIsFolder = AssetDatabase.IsValidFolder(targetPath) ||
                                 Directory.Exists(ToAbsolutePath(targetPath));
            var sourceName = GetExternalDragReferenceName(references);
            var targetName = GetAssetDisplayName(targetPath.TrimEnd('/'), targetIsFolder);
            string text;
            if (targetIsFolder)
            {
                var allSceneObjects = references.All(item =>
                    item is GameObject && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(item)));
                if (allSceneObjects)
                {
                    text = references.Length == 1
                        ? "Create " + sourceName + ".prefab in " + targetName
                        : "Create " + references.Length + " prefabs in " + targetName;
                }
                else
                {
                    var action = mode == DragAndDropVisualMode.Copy ? "Copy " : "Move ";
                    text = action + sourceName + " to " + targetName;
                }
            }
            else if (targetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                     references.Any(item => item is GameObject))
            {
                text = "Replace " + targetName + " with " + sourceName;
            }
            else
            {
                text = "Drop " + sourceName + " on " + targetName;
            }

            ShowExternalDragGhost(panelPosition, text);
        }

        private DragAndDropVisualMode ProcessExternalObjectDrop(Vector2 panelPosition, Object[] references,
            bool perform)
        {
            if (references.Length == 0) return DragAndDropVisualMode.None;
            if (!TryGetExternalObjectDropTarget(panelPosition, out var targetPath, out var targetInstanceId))
            {
                if (!perform) ClearExternalDragVisual();
                return DragAndDropVisualMode.None;
            }

            var mode = EvaluateNativeProjectDrop(targetInstanceId, targetPath, perform);
            if (!perform)
            {
                UpdateExternalObjectDragVisual(panelPosition, references, targetPath, mode);
                return mode;
            }

            ClearExternalDragVisual();
            if (mode == DragAndDropVisualMode.None || mode == DragAndDropVisualMode.Rejected) return mode;
            try
            {
                DragAndDrop.AcceptDrag();
            }
            catch (Exception)
            {
                // Ignore drag state cleanup failures outside editor callbacks.
            }

            if (!_disposed)
            {
                RefreshTree();
                RefreshAssets();
            }

            return mode;
        }

        private static bool TryGetExternalImportPaths(out List<string> paths)
        {
            paths = new List<string>();
            var rawPaths = DragAndDrop.paths;
            if (rawPaths == null || rawPaths.Length == 0) return false;
            foreach (var rawPath in rawPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathRooted(rawPath)) continue;
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(rawPath);
                }
                catch (Exception)
                {
                    continue;
                }

                var isFile = File.Exists(fullPath);
                var isDirectory = !isFile && Directory.Exists(fullPath);
                if (!isFile && !isDirectory) continue;
                if (IsPathUnderDirectory(fullPath, ProjectRoot)) continue;
                if (isFile && fullPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                paths.Add(fullPath);
            }

            return paths.Count > 0;
        }

        private bool IsWritableImportFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            folder = folder.Replace('\\', '/').TrimEnd('/');
            return (folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal)) &&
                   Directory.Exists(ToAbsolutePath(folder));
        }

        private string FindImportTarget(Vector2 panelPosition)
        {
            var target = FindDropTarget(panelPosition);
            if (!string.IsNullOrEmpty(target)) return target;
            var panel = _overlay.panel;
            if (panel == null) return string.Empty;
            var picked = panel.Pick(panelPosition);
            for (var current = picked; current != null && !ReferenceEquals(current, _overlay);
                 current = current.parent)
            {
                if (ReferenceEquals(current, _rightPane)) return _currentFolder;
            }

            return string.Empty;
        }

        private void EnsureExternalDragGhost()
        {
            if (_externalDragGhost != null) return;
            _externalDragGhost = new VisualElement { pickingMode = PickingMode.Ignore };
            _externalDragGhost.AddToClassList("utkp-pb-drag-ghost");
            _externalDragGhostLabel = new Label();
            _externalDragGhostLabel.AddToClassList("utkp-pb-drag-ghost-label");
            _externalDragGhost.Add(_externalDragGhostLabel);
            _overlay.Add(_externalDragGhost);
        }

        private void ShowExternalDragGhost(Vector2 panelPosition, string text)
        {
            EnsureExternalDragGhost();
            if (_externalDragGhost == null || _externalDragGhostLabel == null) return;
            var overlayBounds = _overlay.worldBound;
            _externalDragGhost.style.display = DisplayStyle.Flex;
            _externalDragGhost.style.left = panelPosition.x - overlayBounds.x + 10f;
            _externalDragGhost.style.top = panelPosition.y - overlayBounds.y + 8f;
            _externalDragGhostLabel.text = text;
        }

        private void UpdateImportDragVisual(Vector2 panelPosition, List<string> sourcePaths, string targetFolder)
        {
            if (sourcePaths == null || sourcePaths.Count == 0 || string.IsNullOrEmpty(targetFolder))
            {
                ClearExternalDragVisual();
                return;
            }

            var sourceName = sourcePaths.Count == 1
                ? Path.GetFileName(sourcePaths[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : sourcePaths.Count + " items";
            if (string.IsNullOrEmpty(sourceName)) sourceName = sourcePaths.Count == 1 ? sourcePaths[0] : "items";
            ShowExternalDragGhost(panelPosition, "Import " + sourceName + " to " +
                                                 GetAssetDisplayName(targetFolder.TrimEnd('/'), true));
        }

        private void ClearExternalDragVisual()
        {
            try
            {
                _externalDragGhost?.RemoveFromHierarchy();
            }
            catch (Exception)
            {
                // The overlay may already be detached.
            }

            _externalDragGhost = null;
            _externalDragGhostLabel = null;
        }

        private void RegisterRootDragCallbacks()
        {
            var root = _window.rootVisualElement;
            root.RegisterCallback<DragEnterEvent>(OnOverlayDragEnter, TrickleDown.TrickleDown);
            root.RegisterCallback<DragLeaveEvent>(OnOverlayDragLeave, TrickleDown.TrickleDown);
            root.RegisterCallback<DragUpdatedEvent>(OnOverlayDragUpdated, TrickleDown.TrickleDown);
            root.RegisterCallback<DragPerformEvent>(OnOverlayDragPerform, TrickleDown.TrickleDown);
            root.RegisterCallback<DragExitedEvent>(OnOverlayDragExited, TrickleDown.TrickleDown);
        }

        private void UnregisterRootDragCallbacks()
        {
            if (_window == null) return;
            var root = _window.rootVisualElement;
            if (root == null) return;
            root.UnregisterCallback<DragEnterEvent>(OnOverlayDragEnter, TrickleDown.TrickleDown);
            root.UnregisterCallback<DragLeaveEvent>(OnOverlayDragLeave, TrickleDown.TrickleDown);
            root.UnregisterCallback<DragUpdatedEvent>(OnOverlayDragUpdated, TrickleDown.TrickleDown);
            root.UnregisterCallback<DragPerformEvent>(OnOverlayDragPerform, TrickleDown.TrickleDown);
            root.UnregisterCallback<DragExitedEvent>(OnOverlayDragExited, TrickleDown.TrickleDown);
        }

        private void OnOverlayDragEnter(DragEnterEvent evt)
        {
            if (_disposed) return;
            var position = new Vector2(evt.mousePosition.x, evt.mousePosition.y);
            if (_nativeDragActive)
            {
                UpdateDragVisual(position);
                return;
            }

            if (!TryGetExternalImportPaths(out var paths))
            {
                if (!TryGetExternalObjectDrop(out var references)) return;
                DragAndDrop.visualMode = ProcessExternalObjectDrop(position, references, false);
                evt.StopPropagation();
                return;
            }

            var target = FindImportTarget(position);
            if (IsWritableImportFolder(target))
            {
                UpdateImportDragVisual(position, paths, target);
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            }
            else
            {
                ClearExternalDragVisual();
                DragAndDrop.visualMode = DragAndDropVisualMode.None;
            }

            evt.StopPropagation();
        }

        private void OnOverlayDragLeave(DragLeaveEvent evt)
        {
            if (_disposed) return;
            if (_nativeDragActive)
            {
                if (_dragGhost != null) _dragGhost.style.display = DisplayStyle.None;
            }
            else
            {
                ClearExternalDragVisual();
            }
        }

        private void OnOverlayDragUpdated(DragUpdatedEvent evt)
        {
            if (_disposed) return;
            var position = new Vector2(evt.mousePosition.x, evt.mousePosition.y);
            if (_nativeDragActive)
            {
                UpdateDragVisual(position);
                var target = FindDropTarget(position);
                DragAndDrop.visualMode = string.IsNullOrEmpty(target)
                    ? DragAndDropVisualMode.None
                    : DragAndDropVisualMode.Move;
                evt.StopPropagation();
                return;
            }

            if (!TryGetExternalImportPaths(out var paths))
            {
                if (!TryGetExternalObjectDrop(out var references)) return;
                DragAndDrop.visualMode = ProcessExternalObjectDrop(position, references, false);
                evt.StopPropagation();
                return;
            }

            var importTarget = FindImportTarget(position);
            var writable = IsWritableImportFolder(importTarget);
            if (writable) UpdateImportDragVisual(position, paths, importTarget);
            else ClearExternalDragVisual();
            DragAndDrop.visualMode = writable ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.None;
            evt.StopPropagation();
        }

        private void OnOverlayDragPerform(DragPerformEvent evt)
        {
            if (_disposed) return;
            var position = new Vector2(evt.mousePosition.x, evt.mousePosition.y);
            if (_nativeDragActive)
            {
                var target = FindDropTarget(position);
                if (!string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(_dragCandidatePath))
                {
                    PerformDrop(_dragCandidatePath, target);
                    DragAndDrop.AcceptDrag();
                }

                ClearDragState();
                evt.StopPropagation();
                return;
            }

            if (!TryGetExternalImportPaths(out var paths))
            {
                if (TryGetExternalObjectDrop(out var references))
                {
                    ProcessExternalObjectDrop(position, references, true);
                    evt.StopPropagation();
                    return;
                }

                ClearExternalDragVisual();
                return;
            }

            var importTarget = FindImportTarget(position);
            var writable = IsWritableImportFolder(importTarget);
            if (writable) DragAndDrop.AcceptDrag();
            ClearExternalDragVisual();
            if (writable) ImportExternalPaths(paths, importTarget);
            evt.StopPropagation();
        }

        private void OnOverlayDragExited(DragExitedEvent evt)
        {
            if (_disposed) return;
            if (!_nativeDragActive)
            {
                ClearExternalDragVisual();
                return;
            }

            if (DragAndDrop.objectReferences == null || DragAndDrop.objectReferences.Length == 0)
                ClearDragState();
            else if (_dragGhost != null) _dragGhost.style.display = DisplayStyle.None;
        }

        private void SyncNativeDragState()
        {
            if (_disposed || !_nativeDragActive) return;
            if (DragAndDrop.objectReferences == null || DragAndDrop.objectReferences.Length == 0)
                ClearDragState();
        }

        private void OnOverlayPointerUp(PointerUpEvent evt)
        {
            if (_resizingTree)
            {
                EndSplitterResize(evt.pointerId);
                return;
            }

            if (!_dragPointerDown && !_dragging) return;
            if (_dragging)
            {
                if (_nativeDragActive) return;
                var target = FindDropTarget(new Vector2(evt.position.x, evt.position.y));
                if (!string.IsNullOrEmpty(target))
                    PerformDrop(_dragCandidatePath, target);
            }
            ClearDragState();
        }

        private void OnOverlayPointerCancel(PointerCancelEvent evt)
        {
            EndSplitterResize(evt.pointerId);
            ClearDragState();
        }

        private void ClearDragState()
        {
            _dragPointerDown = false;
            _dragging = false;
            _nativeDragActive = false;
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
            ClearExternalDragVisual();
            try
            {
                DragAndDrop.objectReferences = Array.Empty<Object>();
                DragAndDrop.paths = Array.Empty<string>();
                DragAndDrop.visualMode = DragAndDropVisualMode.None;
            }
            catch (Exception)
            {
                // DragAndDrop state can only be cleared during editor callbacks.
            }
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
                if (current.userData is AssetTreeEntry entry && entry.IsFolder && !entry.IsSubAsset &&
                    IsRealDirectoryPath(entry.Path)) return entry.Path;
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

        private void ImportExternalPaths(List<string> sourcePaths, string targetFolder)
        {
            if (sourcePaths == null || sourcePaths.Count == 0) return;
            var targetAbsolute = ToAbsolutePath(targetFolder);
            if (!Directory.Exists(targetAbsolute)) return;
            var importedAssets = false;
            foreach (var sourcePath in sourcePaths)
            {
                if (string.IsNullOrEmpty(sourcePath)) continue;
                if (File.Exists(sourcePath) &&
                    sourcePath.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        AssetDatabase.ImportPackage(sourcePath, true);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("UI Toolkit Patches: failed to import unitypackage: " + exception.Message);
                    }

                    continue;
                }

                try
                {
                    if (Directory.Exists(sourcePath))
                    {
                        var name = Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar,
                            Path.AltDirectorySeparatorChar));
                        if (string.IsNullOrEmpty(name)) continue;
                        var destination = GetUniqueDestinationPath(Path.Combine(targetAbsolute, name), true);
                        CopyDirectory(sourcePath, destination);
                        importedAssets = true;
                    }
                    else if (File.Exists(sourcePath))
                    {
                        var name = Path.GetFileName(sourcePath);
                        if (string.IsNullOrEmpty(name) || ShouldSkipImportFile(name)) continue;
                        var destination = GetUniqueDestinationPath(Path.Combine(targetAbsolute, name), false);
                        File.Copy(sourcePath, destination, false);
                        importedAssets = true;
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("UI Toolkit Patches: failed to import " + sourcePath + ": " + exception.Message);
                }
            }

            if (!importedAssets) return;
            AssetDatabase.Refresh();
            if (_disposed) return;
            RefreshTree();
            RefreshAssets();
        }

        private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
        {
            Directory.CreateDirectory(destinationDirectory);
            foreach (var file in Directory.GetFiles(sourceDirectory))
            {
                var name = Path.GetFileName(file);
                if (ShouldSkipImportFile(name)) continue;
                File.Copy(file, Path.Combine(destinationDirectory, name), false);
            }

            foreach (var directory in Directory.GetDirectories(sourceDirectory))
            {
                var name = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(name) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                CopyDirectory(directory, Path.Combine(destinationDirectory, name));
            }
        }

        private static bool ShouldSkipImportFile(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            return name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetUniqueDestinationPath(string path, bool isDirectory)
        {
            if (isDirectory)
            {
                if (!Directory.Exists(path) && !File.Exists(path)) return path;
                var parent = Path.GetDirectoryName(path) ?? string.Empty;
                var name = Path.GetFileName(path);
                for (var index = 1; index < 10000; index++)
                {
                    var candidate = Path.Combine(parent, name + " (" + index + ")");
                    if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
                }

                return path;
            }

            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            var directoryPath = Path.GetDirectoryName(path) ?? string.Empty;
            var fileName = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            for (var index = 1; index < 10000; index++)
            {
                var candidate = Path.Combine(directoryPath, fileName + " (" + index + ")" + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }

            return path;
        }

        private static bool IsPathUnderDirectory(string path, string directory)
        {
            try
            {
                var fullPath = Path.GetFullPath(path)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var fullDirectory = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(fullPath, fullDirectory, StringComparison.OrdinalIgnoreCase)) return true;
                return fullPath.StartsWith(fullDirectory + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void RefreshGridPreviews()
        {
            if (_disposed) return;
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

                if (!AssetPreview.IsLoadingAssetPreview(entry.PreviewAsset.GetInstanceID()))
                    entry.PreviewPending = false;
            }
        }

        private static int GetFolderTreeDepth(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            var depth = 0;
            foreach (var character in path)
            {
                if (character == '/') depth++;
            }
            return depth;
        }

        private void DrawTreeExtensionCallbacks()
        {
            FlushPendingContextMenu();
            NotePendingNativeMenuRepaint();
            if (_disposed) return;
            var onItem = EditorApplication.projectWindowItemOnGUI;
            var onInstance = EditorApplication.projectWindowItemInstanceOnGUI;
            if (onItem == null && onInstance == null) return;

            var overlayRect = _treeCallbackOverlay.worldBound;
            var viewRect = _folderTree.worldBound;
            if (overlayRect.width <= 0f || overlayRect.height <= 0f) return;

            var entries = new List<(string Guid, int InstanceId, string Path, Rect WorldRect)>();
            foreach (var row in _treeItemRows)
            {
                if (row == null || row.panel == null || !(row.userData is FolderNode node)) continue;
                if (node.IsSaved || node.IsFavoritesRoot || node.IsTagsRoot || node.IsTagNode ||
                    node.IsTaggedItem) continue;
                var worldRect = row.worldBound;
                if (worldRect.width < 1f || worldRect.height < 1f) continue;
                if (worldRect.yMax < viewRect.yMin || worldRect.yMin > viewRect.yMax) continue;
                var guid = AssetDatabase.AssetPathToGUID(node.Path);
                if (string.IsNullOrEmpty(guid)) continue;
                var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(node.Path);
                var instanceId = folderObject != null ? folderObject.GetInstanceID() : 0;
                entries.Add((guid, instanceId, node.Path, worldRect));
            }

            entries.Sort((left, right) => left.WorldRect.y.CompareTo(right.WorldRect.y));
            foreach (var entry in entries)
            {
                if (entry.WorldRect.width < 1f || entry.WorldRect.height < 1f) continue;
                var depth = GetFolderTreeDepth(entry.Path);
                var callbackX = 16f + depth * 14f;
                var rightEdge = entry.WorldRect.xMax - overlayRect.x;
                var localRect = new Rect(callbackX, entry.WorldRect.y - overlayRect.y,
                    Mathf.Max(1f, rightEdge - callbackX), entry.WorldRect.height);
                if (localRect.width < 1f || localRect.height < 1f) continue;
                onItem?.Invoke(entry.Guid, localRect);
                onInstance?.Invoke(entry.InstanceId, localRect);
            }
        }

        private void DrawExtensionCallbacks()
        {
            FlushPendingContextMenu();
            NotePendingNativeMenuRepaint();
            if (_disposed) return;
            var onItem = EditorApplication.projectWindowItemOnGUI;
            var onInstance = EditorApplication.projectWindowItemInstanceOnGUI;
            if (onItem == null && onInstance == null) return;

            var overlayRect = _callbackOverlay.worldBound;
            var gridMode = ActiveIconSize > 16f;
            var viewRect = gridMode ? _assetScroll.worldBound : _assetTreeHost.worldBound;
            if (overlayRect.width <= 0f || overlayRect.height <= 0f) return;

            if (gridMode)
            {
                foreach (var entry in _rows)
                {
                    if (entry.IsSubAsset || string.IsNullOrEmpty(entry.Guid)) continue;
                    var row = entry.Row;
                    if (row == null || row.panel == null) continue;
                    var rowRect = row.worldBound;
                    if (rowRect.width < 1f || rowRect.height < 1f) continue;
                    if (rowRect.yMax < viewRect.yMin || rowRect.yMin > viewRect.yMax) continue;
                    var localRect = new Rect(rowRect.x - overlayRect.x + entry.ExtensionIndent,
                        rowRect.y - overlayRect.y, rowRect.width - entry.ExtensionIndent, rowRect.height);
                    if (localRect.width < 1f || localRect.height < 1f) continue;
                    if (localRect.yMax < 0f || localRect.yMin > overlayRect.height) continue;
                    onItem?.Invoke(entry.Guid, localRect);
                    onInstance?.Invoke(entry.InstanceId, localRect);
                }

                return;
            }

            var treeEntries = new List<(string Guid, int InstanceId, bool IsSubAsset, Rect WorldRect)>();
            foreach (var pair in _assetTreeVisibleEntries)
            {
                var row = pair.Key;
                var entry = pair.Value;
                if (entry == null || string.IsNullOrEmpty(entry.Guid)) continue;
                if (row == null || row.panel == null) continue;
                var rowRect = row.worldBound;
                if (rowRect.width < 1f || rowRect.height < 1f) continue;
                if (rowRect.yMax < viewRect.yMin || rowRect.yMin > viewRect.yMax) continue;
                treeEntries.Add((entry.Guid, entry.InstanceId, entry.IsSubAsset, rowRect));
            }

            treeEntries.Sort((left, right) => left.WorldRect.y.CompareTo(right.WorldRect.y));
            foreach (var entry in treeEntries)
            {
                var depth = entry.IsSubAsset ? 1 : 0;
                var callbackX = 16f + depth * 14f;
                var rightEdge = entry.WorldRect.xMax - overlayRect.x;
                var localRect = new Rect(callbackX, entry.WorldRect.y - overlayRect.y,
                    Mathf.Max(1f, rightEdge - callbackX), entry.WorldRect.height);
                if (localRect.width < 1f || localRect.height < 1f) continue;
                if (localRect.yMax < 0f || localRect.yMin > overlayRect.height) continue;
                onItem?.Invoke(entry.Guid, localRect);
                onInstance?.Invoke(entry.InstanceId, localRect);
            }
        }

        private void ReloadDecorationData()
        {
            _assetMarkers = UiToolkitPatchesPreferences.ProjectBrowserAssetMarker
                ? ProjectAssetMarkerStore.LoadAll()
                : new Dictionary<string, Color>(StringComparer.Ordinal);
            _iconOverlays = UiToolkitPatchesPreferences.ProjectBrowserIconOverlay
                ? LilEditorToolboxProjectData.LoadIconOverlays()
                : new Dictionary<string, Texture>(StringComparer.Ordinal);
            if (UiToolkitPatchesPreferences.ProjectBrowserUnitypackageHighlight)
            {
                LilEditorToolboxProjectData.LoadUnitypackageHighlight(out _unitypackageTarget, out _unitypackageGuids);
            }
            else
            {
                _unitypackageTarget = string.Empty;
                _unitypackageGuids.Clear();
            }

            _polledUnitypackageTarget = _unitypackageTarget;
            _folderPackageHighlights.Clear();
        }

        private void PollDecorationData()
        {
            if (_disposed) return;
            LilEditorToolboxProjectData.SyncAssetMarkerToolbar(true);
            var changed = false;
            var overlays = UiToolkitPatchesPreferences.ProjectBrowserIconOverlay
                ? LilEditorToolboxProjectData.LoadIconOverlays()
                : new Dictionary<string, Texture>(StringComparer.Ordinal);
            if (!SameTextures(_iconOverlays, overlays))
            {
                _iconOverlays = overlays;
                changed = true;
            }

            var highlightEnabled = UiToolkitPatchesPreferences.ProjectBrowserUnitypackageHighlight;
            var target = highlightEnabled ? LilEditorToolboxProjectData.GetSelectedUnitypackageName() : string.Empty;
            if (!string.Equals(target, _polledUnitypackageTarget, StringComparison.Ordinal))
            {
                _polledUnitypackageTarget = target;
                if (highlightEnabled)
                {
                    LilEditorToolboxProjectData.LoadUnitypackageHighlight(out _unitypackageTarget,
                        out _unitypackageGuids);
                }
                else
                {
                    _unitypackageTarget = string.Empty;
                    _unitypackageGuids.Clear();
                }

                _folderPackageHighlights.Clear();
                changed = true;
            }

            if (!changed) return;
            RefreshTree();
            RefreshAssets();
        }

        private static bool SameTextures(Dictionary<string, Texture> left, Dictionary<string, Texture> right)
        {
            if (left.Count != right.Count) return false;
            foreach (var pair in left)
            {
                if (!right.TryGetValue(pair.Key, out var texture) ||
                    !ReferenceEquals(texture, pair.Value)) return false;
            }

            return true;
        }

        private void ApplyTreeBackgroundPreference()
        {
            var mode = UiToolkitPatchesPreferences.ProjectBrowserAlternatingBackground
                ? AlternatingRowBackground.All
                : AlternatingRowBackground.None;
            if (_folderTree != null && _folderTree.showAlternatingRowBackgrounds != mode)
                _folderTree.showAlternatingRowBackgrounds = mode;
            if (_assetTree != null && _assetTree.showAlternatingRowBackgrounds != mode)
                _assetTree.showAlternatingRowBackgrounds = mode;
        }

        private static VisualElement CreateTintLayer(string name)
        {
            var layer = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            layer.AddToClassList("utkp-pb-row-layer");
            layer.AddToClassList("utkp-pb-hidden");
            return layer;
        }

        private static VisualElement CreateStripeLayer(string name, bool right)
        {
            var stripe = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            stripe.AddToClassList("utkp-pb-row-stripe");
            stripe.AddToClassList(right ? "utkp-pb-row-stripe--right" : "utkp-pb-row-stripe--left");
            stripe.AddToClassList("utkp-pb-hidden");
            return stripe;
        }

        private static VisualElement CreateIconHost()
        {
            var host = new VisualElement { name = "iconHost" };
            host.AddToClassList("utkp-pb-icon-host");
            host.AddToClassList("utkp-pb-row-icon");
            var baseImage = new Image
            {
                name = "baseIcon", pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit
            };
            baseImage.AddToClassList("utkp-pb-icon-base");
            host.Add(baseImage);
            var customOverlay = new Image
            {
                name = "customOverlay", pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit
            };
            customOverlay.AddToClassList("utkp-pb-icon-custom-overlay");
            customOverlay.AddToClassList("utkp-pb-hidden");
            host.Add(customOverlay);
            var folderOverlay = new Image
            {
                name = "folderOverlay", pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit
            };
            folderOverlay.AddToClassList("utkp-pb-icon-folder-overlay");
            folderOverlay.AddToClassList("utkp-pb-hidden");
            host.Add(folderOverlay);
            return host;
        }

        private void ConfigureIconHost(VisualElement iconHost, Texture? baseIcon, string path, bool isFolder,
            string guid, float iconSize, bool gridMode)
        {
            var baseImage = iconHost.Q<Image>("baseIcon");
            var customOverlay = iconHost.Q<Image>("customOverlay");
            var folderOverlay = iconHost.Q<Image>("folderOverlay");
            if (baseImage != null)
            {
                baseImage.image = baseIcon;
                baseImage.tintColor = Color.white;
            }

            if (customOverlay != null)
            {
                Texture? overlayTexture = null;
                if (UiToolkitPatchesPreferences.ProjectBrowserIconOverlay && !string.IsNullOrEmpty(guid))
                    _iconOverlays.TryGetValue(guid, out overlayTexture);
                if (overlayTexture != null)
                {
                    customOverlay.image = overlayTexture;
                    customOverlay.RemoveFromClassList("utkp-pb-hidden");
                }
                else
                {
                    customOverlay.image = null;
                    customOverlay.AddToClassList("utkp-pb-hidden");
                }
            }

            if (folderOverlay != null)
            {
                Texture? overlayTexture = null;
                if (UiToolkitPatchesPreferences.ProjectBrowserFolderContentOverlay && isFolder &&
                    IsRealDirectoryPath(path)) overlayTexture = GetFolderOverlayIcon(path);
                if (overlayTexture != null)
                {
                    folderOverlay.image = overlayTexture;
                    var size = iconSize <= 16f ? 10f : Mathf.Max(10f, iconSize * 0.45f);
                    folderOverlay.style.width = size;
                    folderOverlay.style.height = size;
                    folderOverlay.RemoveFromClassList("utkp-pb-hidden");
                }
                else
                {
                    folderOverlay.image = null;
                    folderOverlay.AddToClassList("utkp-pb-hidden");
                }
            }

            if (gridMode && baseImage != null && UiToolkitPatchesPreferences.ProjectBrowserAssetMarker &&
                !string.IsNullOrEmpty(guid) && _assetMarkers.TryGetValue(guid, out var markerColor))
                baseImage.tintColor = markerColor;
        }

        private void ApplyRowDecorations(VisualElement row, string path, bool isFolder, string guid, bool gridMode)
        {
            var markerTint = row.Q<VisualElement>("markerTint");
            var packageTint = row.Q<VisualElement>("packageTint");
            var stripeLeft = row.Q<VisualElement>("packageStripeLeft");
            var stripeRight = row.Q<VisualElement>("packageStripeRight");
            var hasMarker = false;
            var markerColor = default(Color);
            if (UiToolkitPatchesPreferences.ProjectBrowserAssetMarker && !string.IsNullOrEmpty(guid))
                hasMarker = _assetMarkers.TryGetValue(guid, out markerColor);
            if (markerTint != null)
            {
                if (hasMarker && !gridMode)
                {
                    markerTint.style.backgroundColor = new Color(markerColor.r, markerColor.g, markerColor.b, 0.25f);
                    markerTint.RemoveFromClassList("utkp-pb-hidden");
                }
                else
                {
                    markerTint.AddToClassList("utkp-pb-hidden");
                }
            }

            var packageFile = false;
            var packageFolder = false;
            if (UiToolkitPatchesPreferences.ProjectBrowserUnitypackageHighlight &&
                _unitypackageGuids.Count > 0 && !string.IsNullOrEmpty(path))
            {
                if (isFolder && IsRealDirectoryPath(path))
                    packageFolder = FolderContainsUnitypackageItem(path);
                else if (!isFolder && !string.IsNullOrEmpty(guid) && _unitypackageGuids.Contains(guid))
                    packageFile = true;
            }

            if (packageTint != null)
            {
                if (packageFile)
                {
                    packageTint.style.backgroundColor = UnitypackageHighlightColor;
                    packageTint.RemoveFromClassList("utkp-pb-hidden");
                }
                else
                {
                    packageTint.AddToClassList("utkp-pb-hidden");
                }
            }

            if (stripeLeft != null)
            {
                if (packageFolder)
                {
                    stripeLeft.style.backgroundColor = UnitypackageHighlightColor;
                    stripeLeft.RemoveFromClassList("utkp-pb-hidden");
                }
                else
                {
                    stripeLeft.AddToClassList("utkp-pb-hidden");
                }
            }

            if (stripeRight != null)
            {
                if (packageFolder)
                {
                    stripeRight.style.backgroundColor = UnitypackageHighlightColor;
                    stripeRight.RemoveFromClassList("utkp-pb-hidden");
                }
                else
                {
                    stripeRight.AddToClassList("utkp-pb-hidden");
                }
            }
        }

        private static void AddBadge(VisualElement badges, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.AddToClassList("utkp-pb-badge");
            badges.Add(label);
        }

        private void BindAssetBadges(VisualElement badges, AssetTreeEntry entry)
        {
            badges.Clear();
            if (entry.IsSubAsset)
            {
                badges.AddToClassList("utkp-pb-hidden");
                return;
            }

            AddTagBadges(badges, entry.Guid);
            var extension = Path.GetExtension(entry.Path).ToLowerInvariant();
            if (entry.IsFolder)
            {
                if (badges.childCount == 0) badges.AddToClassList("utkp-pb-hidden");
                else badges.RemoveFromClassList("utkp-pb-hidden");
                return;
            }

            if (extension == ".prefab" && UiToolkitPatchesPreferences.ProjectBrowserPrefabInfo &&
                entry.AssetObject != null)
            {
                var prefabType = PrefabUtility.GetPrefabAssetType(entry.AssetObject);
                var label = prefabType.ToString();
                if (prefabType == PrefabAssetType.Variant)
                {
                    var parent = PrefabUtility.GetCorrespondingObjectFromSource(entry.AssetObject);
                    if (parent != null) label = "Variant: " + parent.name;
                }

                AddBadge(badges, label);
            }

            if (extension == ".mat" && entry.AssetObject is Material material)
            {
                if (UiToolkitPatchesPreferences.ProjectBrowserMaterialVariant && material.isVariant &&
                    material.parent != null)
                    AddBadge(badges, "Variant: " + material.parent.name);
                if (UiToolkitPatchesPreferences.ProjectBrowserMaterialQueue)
                    AddBadge(badges, "Q: " + material.renderQueue);
                if (UiToolkitPatchesPreferences.ProjectBrowserMaterialShader)
                {
                    var shader = material.shader;
                    AddBadge(badges, shader != null && shader.isSupported ? shader.name : "ERROR MATERIAL");
                }
            }

            if (badges.childCount == 0) badges.AddToClassList("utkp-pb-hidden");
            else badges.RemoveFromClassList("utkp-pb-hidden");
        }

        private void AddTagBadges(VisualElement badges, string guid)
        {
            if (string.IsNullOrEmpty(guid)) return;
            foreach (var tag in ProjectTagStore.GetTagsForGuid(guid))
            {
                var label = new Label(tag.Name) { pickingMode = PickingMode.Ignore, tooltip = tag.Name };
                label.AddToClassList("utkp-pb-badge");
                label.AddToClassList("utkp-pb-tag-badge");
                label.style.backgroundColor = tag.Color;
                label.style.color = tag.Color.grayscale > 0.58f
                    ? new Color(0.08f, 0.08f, 0.08f, 1f)
                    : new Color(0.96f, 0.96f, 0.96f, 1f);
                badges.Add(label);
            }
        }

        private static bool IsRealDirectoryPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   (path == "Assets" || path == "Packages" ||
                    path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    path.StartsWith("Packages/", StringComparison.Ordinal));
        }

        private Texture? GetFolderOverlayIcon(string folder)
        {
            if (_folderOverlayIcons.TryGetValue(folder, out var cached)) return cached;
            Texture? texture = null;
            try
            {
                var absolutePath = ToAbsolutePath(folder);
                if (Directory.Exists(absolutePath))
                {
                    var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var examples = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in Directory.GetFiles(absolutePath))
                    {
                        var name = Path.GetFileName(file);
                        if (name.StartsWith(".", StringComparison.Ordinal) ||
                            name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                        var extension = Path.GetExtension(file);
                        if (string.IsNullOrEmpty(extension)) continue;
                        counts.TryGetValue(extension, out var count);
                        counts[extension] = count + 1;
                        if (!examples.ContainsKey(extension)) examples[extension] = folder + "/" + name;
                    }

                    string? bestExtension = null;
                    var bestCount = 0;
                    foreach (var pair in counts)
                    {
                        if (pair.Value < bestCount) continue;
                        if (pair.Value == bestCount && bestExtension != null &&
                            string.Compare(pair.Key, bestExtension, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        bestCount = pair.Value;
                        bestExtension = pair.Key;
                    }

                    if (bestExtension != null && examples.TryGetValue(bestExtension, out var examplePath))
                    {
                        texture = AssetDatabase.GetCachedIcon(examplePath);
                        if (texture == null)
                        {
                            var asset = AssetDatabase.LoadMainAssetAtPath(examplePath);
                            if (asset != null) texture = AssetPreview.GetMiniThumbnail(asset);
                        }

                        if (texture == null)
                            texture = EditorGUIUtility.IconContent("DefaultAsset Icon")?.image;
                    }
                }
            }
            catch (Exception)
            {
                // Unreadable folders simply have no overlay icon.
            }

            _folderOverlayIcons[folder] = texture;
            return texture;
        }

        private bool FolderContainsUnitypackageItem(string folder)
        {
            if (_folderPackageHighlights.TryGetValue(folder, out var cached)) return cached;
            var found = false;
            try
            {
                var absolutePath = ToAbsolutePath(folder);
                if (Directory.Exists(absolutePath))
                {
                    foreach (var file in Directory.GetFiles(absolutePath))
                    {
                        var name = Path.GetFileName(file);
                        if (name.StartsWith(".", StringComparison.Ordinal) ||
                            name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                        var guid = AssetDatabase.AssetPathToGUID(folder + "/" + name);
                        if (!string.IsNullOrEmpty(guid) && _unitypackageGuids.Contains(guid))
                        {
                            found = true;
                            break;
                        }
                    }

                    if (!found)
                    {
                        foreach (var directory in Directory.GetDirectories(absolutePath))
                        {
                            var name = Path.GetFileName(directory);
                            if (name.StartsWith(".", StringComparison.Ordinal) ||
                                name.EndsWith("~", StringComparison.Ordinal)) continue;
                            if (FolderContainsUnitypackageItem(folder + "/" + name))
                            {
                                found = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                found = false;
            }

            _folderPackageHighlights[folder] = found;
            return found;
        }

        private TreeRowLineState? GetTreeLineState(VisualElement row)
        {
            var item = FindTreeItemContainer(row);
            if (item == null) return null;
            if (_treeLineStates.TryGetValue(item, out var existing))
            {
                existing.Row = row;
                return existing;
            }

            var state = new TreeRowLineState(item, row);
            _treeLineStates.Add(item, state);
            item.generateVisualContent += state.Draw;
            return state;
        }

        private void ClearTreeLine(VisualElement row)
        {
            var item = FindTreeItemContainer(row);
            if (item != null && _treeLineStates.TryGetValue(item, out var state)) state.Clear();
        }

        private bool FolderHasNextSibling(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath)) return false;
            var slash = folderPath.LastIndexOf('/');
            if (slash <= 0) return false;
            var parent = folderPath.Substring(0, slash);
            var siblings = GetSubFolders(parent);
            for (var index = 0; index < siblings.Count; index++)
            {
                if (!string.Equals(siblings[index], folderPath, StringComparison.OrdinalIgnoreCase)) continue;
                return index + 1 < siblings.Count;
            }

            return false;
        }

        private void ConfigureFolderTreeLine(VisualElement row, FolderNode node)
        {
            if (!UiToolkitPatchesPreferences.ProjectBrowserHierarchyLines || node == null ||
                node.IsFavoritesRoot || node.IsSaved || node.IsPathFavorite ||
                !IsRealDirectoryPath(node.Path))
            {
                ClearTreeLine(row);
                return;
            }

            var path = node.Path;
            var depth = GetFolderTreeDepth(path);
            if (depth < 1)
            {
                ClearTreeLine(row);
                return;
            }

            var state = GetTreeLineState(row);
            if (state == null) return;
            var hasSubFolders = GetSubFolders(path).Count > 0;
            var currentExpanded = node.TreeId > 0 && _folderTree.IsExpanded(node.TreeId) &&
                                  hasSubFolders;
            var deepestSiblingDepth = -1;
            if (!currentExpanded)
            {
                var parts = path.Split('/');
                var prefix = parts[0];
                for (var index = 1; index < parts.Length; index++)
                {
                    prefix += "/" + parts[index];
                    if (FolderHasNextSibling(prefix)) deepestSiblingDepth = index;
                }
            }

            var fullUpToLevel = currentExpanded ? depth - 1 : deepestSiblingDepth - 1;
            // An expandable row has an arrow to keep clear, and its branch ends just before it. A leaf has no arrow,
            // so the branch runs on through the reserved arrow column to the icon instead of leaving it blank.
            var branchEnd = hasSubFolders ? 15f * depth + 2f : 15f * depth + 16f;
            state.Configure(depth, fullUpToLevel, branchEnd);
        }

        private void ConfigureAssetTreeLine(VisualElement row, AssetTreeEntry entry)
        {
            if (!UiToolkitPatchesPreferences.ProjectBrowserHierarchyLines || entry == null)
            {
                ClearTreeLine(row);
                return;
            }

            if (!entry.IsSubAsset)
            {
                ClearTreeLine(row);
                return;
            }

            var state = GetTreeLineState(row);
            if (state == null) return;
            // Sub-assets have no children, so there is no arrow to clear and the branch reaches towards the icon.
            state.Configure(1, entry.IsLastSubAsset ? -1 : 0, 15f + 14f);
        }

        private void ScheduleTreeLineRefresh()
        {
            if (_disposed || _treeLineRefreshQueued) return;
            _treeLineRefreshQueued = true;
            DeferredTreeLineRefreshAsync().Forget();
        }

        private async UniTaskVoid DeferredTreeLineRefreshAsync()
        {
            try
            {
                await UniTask.Yield(PlayerLoopTiming.Update, _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                _treeLineRefreshQueued = false;
                return;
            }

            DeferredTreeLineRefresh();
        }

        private void DeferredTreeLineRefresh()
        {
            _treeLineRefreshQueued = false;
            if (_disposed) return;
            foreach (var row in _treeItemRows)
            {
                if (row != null && row.userData is FolderNode node) ConfigureFolderTreeLine(row, node);
            }

            foreach (var pair in _assetTreeVisibleEntries)
            {
                if (pair.Key != null) ConfigureAssetTreeLine(pair.Key, pair.Value);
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
            if (folder == "Packages") return GetPackageRootFolders();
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

            folders.Sort((left, right) =>
            {
                var compare = EditorUtility.NaturalCompare(GetAssetDisplayName(left, true),
                    GetAssetDisplayName(right, true));
                return compare != 0 ? compare : string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            });
            _subFolders[folder] = folders;
            return folders;
        }

        private List<string> GetFiles(string folder)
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

        private List<string> GetPackageRootFolders()
        {
            if (_subFolders.TryGetValue("Packages", out var cached)) return cached;
            var folders = new List<string>();
            foreach (var package in GetVisiblePackages(_skipHiddenPackages))
            {
                if (package == null || string.IsNullOrEmpty(package.name)) continue;
                var path = string.IsNullOrEmpty(package.assetPath)
                    ? "Packages/" + package.name
                    : package.assetPath.Replace('\\', '/').TrimEnd('/');
                if (!path.StartsWith("Packages/", StringComparison.Ordinal))
                    path = "Packages/" + package.name;
                var displayName = string.IsNullOrEmpty(package.displayName) ? package.name : package.displayName;
                _folderDisplayNames[path] = displayName;
                if (!folders.Contains(path, StringComparer.OrdinalIgnoreCase)) folders.Add(path);
            }

            _subFolders["Packages"] = folders;
            return folders;
        }

        private string ToAbsolutePath(string folder)
        {
            if (folder.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var rest = folder.Substring("Packages/".Length);
                var slash = rest.IndexOf('/');
                var packageName = slash < 0 ? rest : rest.Substring(0, slash);
                if (_packagesByName.TryGetValue(packageName, out var package) &&
                    !string.IsNullOrEmpty(package.resolvedPath))
                {
                    var subPath = slash < 0 ? string.Empty : rest.Substring(slash + 1);
                    return string.IsNullOrEmpty(subPath)
                        ? package.resolvedPath
                        : Path.Combine(package.resolvedPath, subPath.Replace('/', Path.DirectorySeparatorChar));
                }
            }

            return Path.Combine(ProjectRoot, folder.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
