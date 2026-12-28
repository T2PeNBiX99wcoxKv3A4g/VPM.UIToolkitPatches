using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using io.github.ykysnk.utils.NonUdon.ReflectionDelegate;
using io.github.ykysnk.UIToolkitPatches.Editor.Patches;
using UnityEditor;
using UnityEditor.PackageManager;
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
        private const float DefaultBrowseIconSize = 16f;
        private const float DefaultSearchIconSize = 32f;
        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();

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

        private string _currentFolder;
        private string _selectedPath = string.Empty;
        private int _selectedInstanceId;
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
        private bool _syncingTreeSelection;
        private bool _hasStoredTreeExpansion;
        private bool _restoringTreeExpansion;
        private bool _restoringAssetTreeExpansion;
        private bool _syncingAssetTreeSelection;
        private bool _nativeDragActive;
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
        private PopupMenuKind _popupMenuKind;
        private object? _popupInputData;
        private Delegate? _popupSelectCallback;
        private Action? _pendingContextMenu;
        private int _pendingContextMenuRepaints;
        private int _pendingContextMenuHandledFrame = -1;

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

        private ProjectBrowserRewriteView(EditorWindow window)
        {
            _window = window;
            RefreshPackageRegistry();
            LoadExpandedFolders();
            _skipHiddenPackages = EditorPrefs.GetBool(
                SkipHiddenPackagesPrefsPrefix + ProjectRoot.GetHashCode(), false);
            _favoritesExpanded = EditorPrefs.GetBool(
                FavoritesExpandedPrefsPrefix + ProjectRoot.GetHashCode(), true);
            _browseIconSize = Mathf.Clamp(EditorPrefs.GetFloat(
                BrowseIconSizePrefsPrefix + ProjectRoot.GetHashCode(), DefaultBrowseIconSize), 16f, 64f);
            _searchIconSize = Mathf.Clamp(EditorPrefs.GetFloat(
                SearchIconSizePrefsPrefix + ProjectRoot.GetHashCode(), DefaultSearchIconSize), 16f, 64f);
            _currentFolder = ResolveInitialFolder();
            LoadSavedSearches();
            LoadFavoritePaths();

            var template = EditorUiAssets.InstantiateByGuid(UxmlGuid);
            if (template == null)
                throw new InvalidOperationException("ProjectBrowser.uxml not found for GUID " + UxmlGuid);
            _overlay = template;
            var root = _overlay;

            _createButton = root.Q<Button>("createButton")!;
            AttachButtonIcon(_createButton, "CreateAddNew", "utkp-pb-create-plus");
            AttachButtonIcon(_createButton, "Dropdown", "utkp-pb-create-arrow");
            _createButton.clicked += ShowCreateMenu;

            var searchIcon = root.Q<Image>("searchIcon")!;
            searchIcon.image = EditorGUIUtility.IconContent("Search Icon").image;
            searchIcon.scaleMode = ScaleMode.ScaleToFit;
            _searchField = root.Q<TextField>("searchField")!;
            _searchField.tooltip = "Search the project (or filter the current folder when empty)";
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                UpdateToolbarStates();
                ScheduleSearch();
            });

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

            var splitter = root.Q<VisualElement>("splitter")!;
            splitter.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _resizingTree = true;
                evt.StopPropagation();
            });
            _overlay.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 || _resizingTree) return;
                var boundary = _treePane.worldBound.xMax;
                if (Mathf.Abs(evt.position.x - boundary) > 4f) return;
                _resizingTree = true;
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            _overlay.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!_resizingTree) return;
                var localX = evt.position.x - _overlay.worldBound.x;
                _treeWidth = Mathf.Clamp(localX, 140f, 600f);
                _treePane.style.width = _treeWidth;
            });
            _overlay.RegisterCallback<PointerUpEvent>(_ => { _resizingTree = false; });

            _rightPane = root.Q<VisualElement>("assets")!;
            _breadcrumbBar = root.Q<VisualElement>("breadcrumb")!;
            _assetTreeHost = root.Q<VisualElement>("assetTreeHost")!;
            _assetTree = new TreeView(16, MakeAssetTreeItem, BindAssetTreeItem)
            {
                name = "utkp-project-browser-asset-tree"
            };
            _assetTree.AddToClassList("utkp-pb-asset-treeview");
            _assetTree.showAlternatingRowBackgrounds = AlternatingRowBackground.All;
            _assetTree.selectionType = SelectionType.Single;
            _assetTree.selectedIndicesChanged += OnAssetTreeSelectedIndicesChanged;
            _assetTree.destroyItem = element =>
            {
                if (element != null) _assetTreeVisibleEntries.Remove(element);
            };
            _assetTreeHost.Add(_assetTree);
            _assetTreeHost.RegisterCallback<ContextClickEvent>(OnAssetTreeContextClick, TrickleDown.TrickleDown);
            _folderTree.RegisterCallback<ContextClickEvent>(OnFolderTreeContextClick, TrickleDown.TrickleDown);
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

            _bottomPathIcon = root.Q<Image>("bottomPathIcon")!;
            _bottomPathIcon.scaleMode = ScaleMode.ScaleToFit;
            _bottomPathLabel = root.Q<Label>("bottomPathLabel")!;
            _iconSizeSlider = root.Q<Slider>("iconSizeSlider")!;
            _iconSizeSlider.SetValueWithoutNotify(ActiveIconSize);
            _iconSizeSlider.tooltip = "Icon size";
            _iconSizeSlider.RegisterValueChangedCallback(evt =>
            {
                var size = Mathf.Round(evt.newValue);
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

                RefreshAssets();
            });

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
            _overlay.RegisterCallback<DragEnterEvent>(OnOverlayDragEnter);
            _overlay.RegisterCallback<DragLeaveEvent>(OnOverlayDragLeave);
            _overlay.RegisterCallback<DragUpdatedEvent>(OnOverlayDragUpdated);
            _overlay.RegisterCallback<DragPerformEvent>(OnOverlayDragPerform);
            _overlay.RegisterCallback<DragExitedEvent>(OnOverlayDragExited);
            _overlay.schedule.Execute(CaptureTreeExpansion).Every(250);
            _overlay.schedule.Execute(CaptureAssetTreeExpansion).Every(250);
            _overlay.schedule.Execute(SyncNativeDragState).Every(100);
            EditorApplication.projectChanged += OnProjectChanged;
            Selection.selectionChanged += OnSelectionChanged;
            Events.registeredPackages += OnRegisteredPackages;

            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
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
            _pendingContextMenu = null;
            _disposed = true;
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
            _pendingContextMenu = null;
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

        private void OnProjectChanged()
        {
            if (_disposed || _refreshQueued) return;
            _refreshQueued = true;
            EditorApplication.delayCall += DeferredRefresh;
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
            _subAssetCache.Clear();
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
            _subAssetCache.Clear();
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
            _searchSchedule?.Pause();
            _searchSchedule = _overlay.schedule.Execute(RefreshAssets).StartingIn(180);
        }

        private float ActiveIconSize => IsSearching ? _searchIconSize : _browseIconSize;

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
            _selectedInstanceId = 0;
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
            _selectedInstanceId = 0;
        }

        private void RefreshTree()
        {
            if (_disposed) return;
            CaptureTreeExpansion();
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
            }
            finally
            {
                _restoringTreeExpansion = false;
            }

            SyncTreeSelection(_currentFolder, !_hasStoredTreeExpansion);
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
            var icon = new Image();
            StyleIcon(icon, 16f);
            icon.AddToClassList("utkp-pb-row-icon");
            row.Add(icon);
            var label = new Label();
            label.AddToClassList("utkp-pb-tree-label");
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
                var name = string.IsNullOrEmpty(node.DisplayName) ? Path.GetFileName(node.Path) : node.DisplayName;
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
                SelectAssetTreeEntry(entry);
                ShowAssetsMenuDeferred(evt.mousePosition);
                return;
            }

            ShowCurrentFolderContextMenu(evt.mousePosition);
        }

        private void SelectAssetTreeEntry(AssetTreeEntry entry)
        {
            _selectedPath = entry.Path;
            _selectedInstanceId = entry.InstanceId;
            var target = entry.IsSubAsset ? entry.SubAsset : entry.AssetObject;
            if (target != null) Selection.activeObject = target;
            UpdateRowSelection();
            UpdateBottomBar();
        }

        private void SelectTreeRowForContextMenu(FolderNode node)
        {
            if (node == null || node.IsFavoritesRoot || node.TreeId <= 0) return;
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
            if (folderObject != null) Selection.activeObject = folderObject;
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
            CaptureAssetTreeExpansion();
            _listContent.Clear();
            _rows.Clear();

            var filter = _searchText.Trim();
            var entries = IsSearching
                ? CollectSearchEntries(filter)
                : CollectFolderEntries(filter);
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
            SetActive(_typeButton, _typeFilter.Length != 0);
            SetActive(_labelButton, _labelFilter.Length != 0);
            SetActive(_logButton, _logFilter.Length != 0);
            SetActive(_hiddenPackagesButton, _skipHiddenPackages);
            _saveSearchButton.SetEnabled(IsSearching);
            _searchClearButton.EnableInClassList("utkp-pb-hidden", string.IsNullOrEmpty(_searchField.value));
            var count = HiddenPackagesCount != null ? HiddenPackagesCount() : 0;
            _hiddenPackagesLabel.text = count.ToString();
        }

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
                view.RefreshAssets();
            }
        }

        private void AddAssetRow(string path, bool isFolder, ref int rowIndex)
        {
            var currentRowIndex = rowIndex++;
            var asset = LoadAssetObject(path, isFolder);
            var instanceId = asset != null ? asset.GetInstanceID() : 0;
            var guid = AssetDatabase.AssetPathToGUID(path);
            var iconSize = ActiveIconSize;
            var icon = isFolder ? GetFolderIcon(path) : GetFileIcon(path, asset);
            var row = new VisualElement { tooltip = path };
            row.userData = new DropTarget { Path = path, IsFolder = isFolder };
            row.AddToClassList("utkp-pb-row");
            row.AddToClassList("utkp-pb-grid-cell");
            if (currentRowIndex % 2 == 1) row.AddToClassList("utkp-pb-row--odd");
            var selected = string.Equals(path, _selectedPath, StringComparison.Ordinal) &&
                           (_selectedInstanceId == 0 || instanceId == _selectedInstanceId);
            if (selected) row.AddToClassList("utkp-pb-row--selected");
            row.style.width = Mathf.Max(76f, iconSize + 44f);
            row.style.height = iconSize + 30f;

            var image = new Image { image = icon };
            StyleIcon(image, iconSize);
            image.AddToClassList("utkp-pb-row-icon");
            row.Add(image);

            var previewPending = false;
            if (!isFolder && asset != null)
            {
                var preview = AssetPreview.GetAssetPreview(asset);
                if (preview != null) image.image = preview;
                else previewPending = true;
            }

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
            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _selectedPath = capturedPath;
                _selectedInstanceId = capturedAsset != null ? capturedAsset.GetInstanceID() : 0;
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
                _selectedInstanceId = capturedAsset != null ? capturedAsset.GetInstanceID() : 0;
                if (capturedAsset != null) Selection.activeObject = capturedAsset;
                UpdateRowSelection();
                UpdateBottomBar();
                ShowAssetsMenuDeferred(evt.mousePosition);
            });

            _listContent.Add(row);
            _rows.Add(new RowData
            {
                Row = row,
                Image = image,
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
                var asset = LoadAssetObject(path, isFolder);
                var instanceId = asset != null ? asset.GetInstanceID() : 0;
                var guid = AssetDatabase.AssetPathToGUID(path);
                var subAssets = !isFolder && !IsSearching ? GetSubAssets(path) : Array.Empty<Object>();
                var children = new List<TreeViewItemData<AssetTreeEntry>>();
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
                        Guid = guid
                    };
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
                    InstanceId = instanceId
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
            var icon = new Image();
            StyleIcon(icon, 16f);
            icon.AddToClassList("utkp-pb-row-icon");
            row.Add(icon);
            var label = new Label();
            label.AddToClassList("utkp-pb-row-label");
            row.Add(label);
            var location = new Label();
            location.AddToClassList("utkp-pb-row-location");
            location.AddToClassList("utkp-pb-hidden");
            row.Add(location);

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
                if (row.userData is AssetTreeEntry entry && !entry.IsSubAsset)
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
            var icon = element.ElementAt(0) as Image;
            var label = element.ElementAt(1) as Label;
            var location = element.ElementAt(2) as Label;
            if (icon == null || label == null) return;
            element.tooltip = entry.Path;
            if (entry.IsSubAsset)
            {
                icon.image = GetSubAssetIcon(entry.SubAsset);
                label.text = entry.DisplayName;
            }
            else if (entry.IsFolder)
            {
                icon.image = GetFolderIcon(entry.Path);
                label.text = entry.DisplayName;
            }
            else
            {
                icon.image = GetFileIcon(entry.Path, entry.AssetObject);
                label.text = entry.DisplayName;
            }

            if (location != null)
            {
                location.text = string.IsNullOrEmpty(entry.Location) ? string.Empty : "   " + entry.Location;
                location.EnableInClassList("utkp-pb-hidden", string.IsNullOrEmpty(entry.Location));
            }
        }

        private void OnAssetTreeSelectedIndicesChanged(IEnumerable<int> indices)
        {
            if (_syncingAssetTreeSelection || _disposed) return;
            var index = indices.DefaultIfEmpty(-1).First();
            if (index < 0) return;
            var entry = _assetTree.GetItemDataForIndex<AssetTreeEntry>(index);
            if (entry == null) return;
            _selectedPath = entry.Path;
            _selectedInstanceId = entry.InstanceId;
            var target = entry.IsSubAsset ? entry.SubAsset : entry.AssetObject;
            if (target != null) Selection.activeObject = target;
            UpdateBottomBar();
        }

        private void SyncAssetTreeSelection()
        {
            if (_assetTree == null || _syncingAssetTreeSelection) return;
            var id = 0;
            if (!string.IsNullOrEmpty(_selectedPath))
            {
                if (_assetTreeIdsByKey.TryGetValue(AssetTreeKey(_selectedPath, _selectedInstanceId), out var exact))
                    id = exact;
                else if (_selectedInstanceId == 0 &&
                         _assetTreeRootIdsByPath.TryGetValue(_selectedPath, out var rootId))
                    id = rootId;
            }

            _syncingAssetTreeSelection = true;
            try
            {
                _assetTree.SetSelectionByIdWithoutNotify(id != 0 ? new[] { id } : Array.Empty<int>());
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

        private void UpdateRowSelection()
        {
            if (ActiveIconSize <= 16f) SyncAssetTreeSelection();
            foreach (var entry in _rows)
            {
                if (entry.Row == null) continue;
                var selected = string.Equals(entry.Path, _selectedPath, StringComparison.Ordinal) &&
                               (_selectedInstanceId == 0 || entry.InstanceId == _selectedInstanceId);
                entry.Row.EnableInClassList("utkp-pb-row--selected", selected);
            }
        }

        private void ShowAssetsMenu(Vector2 position)
        {
            EditorUtility.DisplayPopupMenu(new Rect(position.x, position.y, 0f, 0f), "Assets/", null);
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
            RunAfterRepaint(() => ShowAssetsMenu(position));
        }

        private void ShowCurrentFolderContextMenu(Vector2 position)
        {
            _selectedPath = string.Empty;
            _selectedInstanceId = 0;
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_currentFolder);
            if (folderObject != null) Selection.activeObject = folderObject;
            UpdateRowSelection();
            UpdateBottomBar();
            ShowAssetsMenuDeferred(position);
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

        private void OnSelectionChanged()
        {
            if (_disposed) return;
            var active = Selection.activeObject;
            var path = active != null ? AssetDatabase.GetAssetPath(active) : string.Empty;
            if (string.IsNullOrEmpty(path)) return;
            var instanceId = active != null ? active.GetInstanceID() : 0;
            if (string.Equals(_selectedPath, path, StringComparison.Ordinal) &&
                _selectedInstanceId == instanceId) return;
            _selectedPath = path;
            _selectedInstanceId = instanceId;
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

        private void OnOverlayDragEnter(DragEnterEvent evt)
        {
            if (_disposed || !_nativeDragActive) return;
            UpdateDragVisual(new Vector2(evt.mousePosition.x, evt.mousePosition.y));
        }

        private void OnOverlayDragLeave(DragLeaveEvent evt)
        {
            if (_disposed || !_nativeDragActive || _dragGhost == null) return;
            _dragGhost.style.display = DisplayStyle.None;
        }

        private void OnOverlayDragUpdated(DragUpdatedEvent evt)
        {
            if (_disposed || !_nativeDragActive) return;
            var position = new Vector2(evt.mousePosition.x, evt.mousePosition.y);
            UpdateDragVisual(position);
            var target = FindDropTarget(position);
            DragAndDrop.visualMode = string.IsNullOrEmpty(target)
                ? DragAndDropVisualMode.None
                : DragAndDropVisualMode.Move;
            evt.StopPropagation();
        }

        private void OnOverlayDragPerform(DragPerformEvent evt)
        {
            if (_disposed || !_nativeDragActive) return;
            var position = new Vector2(evt.mousePosition.x, evt.mousePosition.y);
            var target = FindDropTarget(position);
            if (!string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(_dragCandidatePath))
            {
                PerformDrop(_dragCandidatePath, target);
                DragAndDrop.AcceptDrag();
            }

            ClearDragState();
            evt.StopPropagation();
        }

        private void OnOverlayDragExited(DragExitedEvent evt)
        {
            if (_disposed || !_nativeDragActive) return;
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
                if (node.IsSaved || node.IsFavoritesRoot) continue;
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

            var treeEntries = new List<(string Guid, int InstanceId, bool IsSubAsset, Rect WorldRect, float LocationEndX)>();
            foreach (var pair in _assetTreeVisibleEntries)
            {
                var row = pair.Key;
                var entry = pair.Value;
                if (entry == null || string.IsNullOrEmpty(entry.Guid)) continue;
                if (row == null || row.panel == null) continue;
                var rowRect = row.worldBound;
                if (rowRect.width < 1f || rowRect.height < 1f) continue;
                if (rowRect.yMax < viewRect.yMin || rowRect.yMin > viewRect.yMax) continue;
                var locationEndX = 0f;
                if (IsSearching && !entry.IsSubAsset && !string.IsNullOrEmpty(entry.Location) &&
                    row.ElementAt(2) is VisualElement locationLabel)
                    locationEndX = locationLabel.worldBound.xMax - overlayRect.x;
                treeEntries.Add((entry.Guid, entry.InstanceId, entry.IsSubAsset, rowRect, locationEndX));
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
                SearchResultBadgeLayout.SetLocationEndX(entry.LocationEndX);
                try
                {
                    onItem?.Invoke(entry.Guid, localRect);
                    onInstance?.Invoke(entry.InstanceId, localRect);
                }
                finally
                {
                    SearchResultBadgeLayout.Clear();
                }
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
