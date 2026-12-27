using System;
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
        private const float RowMinHeight = 22f;
        private const float DefaultTreeWidth = 215f;
        private const float SplitterWidth = 4f;
        private const float BottomBarHeight = 20f;

        private static readonly Color Background = new Color32(56, 56, 56, 255);
        private static readonly Color ToolbarBackground = new Color32(50, 50, 50, 255);
        private static readonly Color BorderColor = new Color32(34, 34, 34, 255);
        private static readonly Color TextColor = new Color32(210, 210, 210, 255);
        private static readonly Color MutedTextColor = new Color32(150, 150, 150, 255);
        private static readonly Color SelectedColor = new Color32(44, 93, 135, 255);
        private static readonly Color ActiveButtonColor = new Color32(70, 110, 145, 255);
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
        private static readonly PropertyGetter<int>? HiddenPackagesCount = CreateHiddenPackagesCountGetter();
        private static readonly Func<Dictionary<string, float>>? GetAllLabelsDelegate =
            ReflectionWrapper.TryGetDelegate<Func<Dictionary<string, float>>>(typeof(AssetDatabase), "GetAllLabels");

        private readonly EditorWindow _window;
        private readonly VisualElement _overlay;
        private readonly VisualElement _treePane;
        private readonly VisualElement _treeRows;
        private readonly VisualElement _rightPane;
        private readonly VisualElement _breadcrumbBar;
        private readonly VisualElement _listContent;
        private readonly VisualElement _emptyLabel;
        private readonly ScrollView _assetScroll;
        private readonly IMGUIContainer _callbackOverlay;
        private readonly TextField _searchField;
        private readonly Label _bottomPathLabel;
        private readonly Button _createButton;
        private readonly Button _typeButton;
        private readonly Button _labelButton;
        private readonly Button _logButton;
        private readonly Button _saveSearchButton;
        private readonly VisualElement _hiddenPackagesButton;
        private readonly Label _hiddenPackagesLabel;
        private readonly Slider _iconSizeSlider;
        private readonly List<RowData> _rows = new();
        private readonly List<SavedSearchState> _savedSearches = new();
        private readonly Dictionary<string, List<string>> _subFolders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture> _folderIcons = new(StringComparer.Ordinal);
        private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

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
        private IVisualElementScheduledItem? _searchSchedule;

        private delegate bool ImportLogCountsDelegate(GUID guid, out int errors, out int warnings);
        private static readonly ImportLogCountsDelegate? ImportLogCounts = CreateImportLogCounts();

        private sealed class RowData
        {
            public VisualElement Row = null!;
            public string Path = string.Empty;
            public string Guid = string.Empty;
            public int InstanceId;
        }

        [Serializable]
        private sealed class SavedSearchState
        {
            public string name = string.Empty;
            public string query = string.Empty;
            public string type = string.Empty;
            public string label = string.Empty;
            public string log = string.Empty;
        }

        [Serializable]
        private sealed class SavedSearchCollection
        {
            public SavedSearchState[] items = Array.Empty<SavedSearchState>();
        }

        private ProjectBrowserRewriteView(EditorWindow window)
        {
            _window = window;
            _currentFolder = ResolveInitialFolder();
            ExpandAncestors(_currentFolder);
            LoadSavedSearches();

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
            toolbar.style.paddingLeft = 4f;
            toolbar.style.paddingRight = 4f;
            toolbar.style.backgroundColor = ToolbarBackground;
            toolbar.style.borderBottomWidth = 1f;
            toolbar.style.borderBottomColor = BorderColor;
            _overlay.Add(toolbar);

            _createButton = CreateIconButton(EditorGUIUtility.IconContent("CreateAddNew").image, "Create",
                26f, ShowCreateMenu);
            toolbar.Add(_createButton);

            var toolbarSpacer = new VisualElement();
            toolbarSpacer.style.flexGrow = 1f;
            toolbar.Add(toolbarSpacer);

            _searchField = new TextField();
            _searchField.style.width = 300f;
            _searchField.style.height = 18f;
            _searchField.style.marginRight = 2f;
            _searchField.tooltip = "Search the project (or filter the current folder when empty)";
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                ScheduleSearch();
            });
            toolbar.Add(_searchField);

            var searchJumpButton = CreateIconButton(
                EditorGUIUtility.IconContent("SearchJump Icon").image, "Open in Search", 22f, OpenAdvancedSearch);
            toolbar.Add(searchJumpButton);

            _typeButton = CreateIconButton(EditorGUIUtility.IconContent("FilterByType").image, "Search by Type",
                22f, ShowTypeMenu);
            toolbar.Add(_typeButton);

            _labelButton = CreateIconButton(EditorGUIUtility.IconContent("FilterByLabel").image, "Search by Label",
                22f, ShowLabelMenu);
            toolbar.Add(_labelButton);

            _logButton = CreateIconButton(EditorGUIUtility.IconContent("d_console.erroricon.inactive.sml").image,
                "Search by Import Log Type", 22f, ShowLogMenu);
            toolbar.Add(_logButton);

            _saveSearchButton = CreateIconButton(EditorGUIUtility.IconContent("Favorite").image, "Save search",
                22f, SaveCurrentSearch);
            toolbar.Add(_saveSearchButton);

            _hiddenPackagesButton = new VisualElement { tooltip = "Number of hidden packages, click to toggle hidden packages visibility" };
            _hiddenPackagesButton.style.flexDirection = FlexDirection.Row;
            _hiddenPackagesButton.style.alignItems = Align.Center;
            _hiddenPackagesButton.style.height = 20f;
            _hiddenPackagesButton.style.paddingLeft = 4f;
            _hiddenPackagesButton.style.paddingRight = 4f;
            _hiddenPackagesButton.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _skipHiddenPackages = !_skipHiddenPackages;
                _subFolders.Clear();
                UpdateToolbarStates();
                RefreshTree();
                RefreshAssets();
                evt.StopPropagation();
            });
            var visibilityIcon = new Image { image = EditorGUIUtility.IconContent("SceneViewVisibility").image };
            visibilityIcon.style.width = 16f;
            visibilityIcon.style.height = 16f;
            visibilityIcon.style.marginRight = 3f;
            _hiddenPackagesButton.Add(visibilityIcon);
            _hiddenPackagesLabel = new Label();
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
            _treePane.style.borderRightWidth = 1f;
            _treePane.style.borderRightColor = BorderColor;
            main.Add(_treePane);

            var treeScroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal);
            treeScroll.style.flexGrow = 1f;
            _treeRows = new VisualElement { name = "utkp-project-browser-tree-rows" };
            treeScroll.Add(_treeRows);
            _treePane.Add(treeScroll);

            var splitter = new VisualElement { name = "utkp-project-browser-splitter" };
            splitter.style.width = SplitterWidth;
            splitter.style.flexShrink = 0f;
            splitter.style.backgroundColor = BorderColor;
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
            EditorApplication.projectChanged += OnProjectChanged;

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
            if (Views.TryGetValue(_window, out var view) && ReferenceEquals(view, this)) Views.Remove(_window);
            _rows.Clear();
        }

        private void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _searchSchedule?.Pause();
            _searchSchedule = null;
            if (_refreshQueued)
            {
                _refreshQueued = false;
                EditorApplication.delayCall -= DeferredRefresh;
            }

            EditorApplication.projectChanged -= OnProjectChanged;
            if (Views.TryGetValue(_window, out var view) && ReferenceEquals(view, this)) Views.Remove(_window);
            try
            {
                _overlay.RemoveFromHierarchy();
            }
            catch (Exception)
            {
                // The window can already be closing; nothing else to detach.
            }

            _rows.Clear();
            _treeRows.Clear();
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
            if (!Directory.Exists(ToAbsolutePath(_currentFolder)))
            {
                _currentFolder = "Assets";
                ExpandAncestors(_currentFolder);
            }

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

        private void ExpandAncestors(string folder)
        {
            var current = folder;
            while (!string.IsNullOrEmpty(current))
            {
                _expanded.Add(current);
                var index = current.LastIndexOf('/');
                if (index <= 0) break;
                current = current.Substring(0, index);
            }
        }

        private void SelectFolder(string folder)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (!Directory.Exists(ToAbsolutePath(folder))) return;

            _currentFolder = folder;
            _selectedPath = string.Empty;
            ExpandAncestors(folder);
            var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder);
            if (folderObject != null) Selection.activeObject = folderObject;
            RefreshTree();
            RefreshAssets();
        }

        private void ToggleExpanded(string folder)
        {
            if (!_expanded.Remove(folder)) _expanded.Add(folder);
            RefreshTree();
        }

        private void RefreshTree()
        {
            if (_disposed) return;
            _treeRows.Clear();
            AddTreeRow("Assets", 0);
            if (Directory.Exists(ToAbsolutePath("Packages"))) AddTreeRow("Packages", 0);
            foreach (var saved in _savedSearches)
                AddSavedSearchRow(saved);
        }

        private void AddTreeRow(string folder, int depth)
        {
            var expanded = _expanded.Contains(folder);
            var children = GetSubFolders(folder);
            var row = new VisualElement { tooltip = folder };
            row.style.height = RowMinHeight;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = depth * 14f + 4f;
            row.style.backgroundColor = string.Equals(folder, _currentFolder, StringComparison.Ordinal) &&
                                        !IsSearching
                ? SelectedColor
                : Transparent;

            var arrow = new Button(() => ToggleExpanded(folder)) { text = expanded ? "▾" : "▸" };
            StyleSmallButton(arrow);
            arrow.style.width = 16f;
            if (children.Count == 0) arrow.style.visibility = Visibility.Hidden;
            arrow.RegisterCallback<MouseDownEvent>(evt => evt.StopPropagation());
            row.Add(arrow);

            var icon = new Image { image = GetFolderIcon(folder) };
            StyleIcon(icon, 16f);
            row.Add(icon);

            var label = new Label(Path.GetFileName(folder));
            label.style.color = TextColor;
            label.style.fontSize = 12f;
            row.Add(label);

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button == 0 && evt.clickCount == 1) SelectFolder(folder);
                else if (evt.button == 0 && evt.clickCount >= 2) ToggleExpanded(folder);
            });
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                SelectFolder(folder);
                ShowAssetsMenu(evt.mousePosition);
            });
            _treeRows.Add(row);

            if (!expanded) return;
            foreach (var child in children)
                AddTreeRow(child, depth + 1);
        }

        private void AddSavedSearchRow(SavedSearchState saved)
        {
            var row = new VisualElement { tooltip = saved.query };
            row.style.height = RowMinHeight;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 4f;
            var icon = new Image { image = EditorGUIUtility.IconContent("Favorite").image };
            StyleIcon(icon, 16f);
            row.Add(icon);
            var label = new Label(saved.name);
            label.style.color = TextColor;
            label.style.fontSize = 12f;
            row.Add(label);
            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                ApplySavedSearch(saved);
            });
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("Delete"), false, () =>
                {
                    _savedSearches.Remove(saved);
                    PersistSavedSearches();
                    RefreshTree();
                });
                menu.ShowAsContext();
            });
            _treeRows.Add(row);
        }

        private void ApplySavedSearch(SavedSearchState saved)
        {
            _searchField.SetValueWithoutNotify(saved.query ?? string.Empty);
            _searchText = saved.query ?? string.Empty;
            _typeFilter = saved.type ?? string.Empty;
            _labelFilter = saved.label ?? string.Empty;
            _logFilter = saved.log ?? string.Empty;
            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
        }

        private void RefreshAssets()
        {
            if (_disposed) return;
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

            foreach (var entry in entries)
                AddAssetRow(entry.Path, entry.IsFolder);

            _emptyLabel.style.display = entries.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshBreadcrumbs();
            UpdateBottomBar();
            UpdateToolbarStates();
            _callbackOverlay.MarkDirtyRepaint();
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
                guids = AssetDatabase.FindAssets(query);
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
                var searchLabel = new Label("Search: " + (string.IsNullOrWhiteSpace(_searchText) ? "Filters" : _searchText));
                searchLabel.style.color = TextColor;
                searchLabel.style.fontSize = 12f;
                _breadcrumbBar.Add(searchLabel);
                var clearButton = new Button(() => ClearSearch()) { text = "Clear" };
                StyleSmallButton(clearButton);
                clearButton.style.width = 40f;
                clearButton.style.marginLeft = 6f;
                _breadcrumbBar.Add(clearButton);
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
            _searchField.SetValueWithoutNotify(string.Empty);
            _searchText = string.Empty;
            _typeFilter = string.Empty;
            _labelFilter = string.Empty;
            _logFilter = string.Empty;
            UpdateToolbarStates();
            RefreshTree();
            RefreshAssets();
        }

        private void UpdateBottomBar()
        {
            _bottomPathLabel.text = string.IsNullOrEmpty(_selectedPath) ? _currentFolder : _selectedPath;
            _bottomPathLabel.tooltip = _bottomPathLabel.text;
        }

        private void UpdateToolbarStates()
        {
            SetActive(_typeButton, _typeFilter.Length != 0);
            SetActive(_labelButton, _labelFilter.Length != 0);
            SetActive(_logButton, _logFilter.Length != 0);
            SetActive(_hiddenPackagesButton, _skipHiddenPackages);
            _saveSearchButton.SetEnabled(IsSearching);
            var count = HiddenPackagesCount != null ? HiddenPackagesCount() : 0;
            _hiddenPackagesLabel.text = count.ToString();
        }

        private void AddAssetRow(string path, bool isFolder)
        {
            var asset = LoadAssetObject(path, isFolder);
            var instanceId = asset != null ? asset.GetInstanceID() : 0;
            var guid = AssetDatabase.AssetPathToGUID(path);
            var icon = isFolder ? GetFolderIcon(path) : GetFileIcon(path, asset);
            var row = new VisualElement { tooltip = path };
            var rowHeight = Mathf.Max(RowMinHeight, _iconSize + 6f);
            row.style.height = rowHeight;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 4f;
            row.style.backgroundColor = string.Equals(path, _selectedPath, StringComparison.Ordinal)
                ? SelectedColor
                : Transparent;

            var image = new Image { image = icon };
            StyleIcon(image, _iconSize);
            row.Add(image);

            var label = new Label(Path.GetFileName(path));
            label.style.color = TextColor;
            label.style.fontSize = 12f;
            row.Add(label);

            if (IsSearching)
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
                Path = path,
                Guid = guid,
                InstanceId = instanceId
            });
        }

        private void UpdateRowSelection()
        {
            foreach (var entry in _rows)
            {
                if (entry.Row == null) continue;
                entry.Row.style.backgroundColor =
                    string.Equals(entry.Path, _selectedPath, StringComparison.Ordinal) ? SelectedColor : Transparent;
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

        private static Button CreateIconButton(Texture? icon, string tooltip, float width, Action onClick)
        {
            var button = new Button(onClick);
            button.text = string.Empty;
            button.tooltip = tooltip;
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
            button.style.borderLeftWidth = 0f;
            button.style.borderRightWidth = 0f;
            button.style.borderTopWidth = 0f;
            button.style.borderBottomWidth = 0f;
            button.style.backgroundColor = Transparent;
            if (icon is Texture2D texture) button.style.backgroundImage = new StyleBackground(texture);
            return button;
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
            button.style.backgroundColor = active ? ActiveButtonColor : Transparent;
        }

        private static void SetActive(VisualElement element, bool active)
        {
            element.style.backgroundColor = active ? ActiveButtonColor : Transparent;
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

            texture ??= EditorGUIUtility.IconContent("Folder Icon")?.image;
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
