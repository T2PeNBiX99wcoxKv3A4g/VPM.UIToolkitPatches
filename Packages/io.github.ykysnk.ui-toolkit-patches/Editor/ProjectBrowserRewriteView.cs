using System;
using System.Collections.Generic;
using System.IO;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Experimental UI Toolkit replacement for the content of Unity's Project window. The native
    ///     <see cref="EditorWindow" /> is kept as the host so window layout, focus, and the Project tab survive; its IMGUI
    ///     <c>OnGUI</c> is skipped while this view is attached. Project window item extension callbacks are invoked from an
    ///     <see cref="IMGUIContainer" /> so plugins can keep drawing their overlays.
    /// </summary>
    internal sealed class ProjectBrowserRewriteView
    {
        private const float RowHeight = 22f;
        private const float IconSize = 16f;
        private const float TreePaneWidth = 280f;

        private static readonly Color Background = new Color32(56, 56, 56, 255);
        private static readonly Color ToolbarBackground = new Color32(56, 56, 56, 255);
        private static readonly Color BorderColor = new Color32(34, 34, 34, 255);
        private static readonly Color TextColor = new Color32(210, 210, 210, 255);
        private static readonly Color SelectedColor = new Color32(44, 93, 135, 255);
        private static readonly Color Transparent = new Color(0f, 0f, 0f, 0f);
        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();

        private static readonly Dictionary<EditorWindow, ProjectBrowserRewriteView> Views = new();
        private static readonly Func<int, Texture2D>? FolderIconLookup = CreateFolderIconLookup();

        private readonly EditorWindow _window;
        private readonly VisualElement _overlay;
        private readonly VisualElement _treeRows;
        private readonly VisualElement _listContent;
        private readonly ScrollView _assetScroll;
        private readonly IMGUIContainer _callbackOverlay;
        private readonly Label _pathLabel;
        private readonly TextField _searchField;
        private readonly List<RowData> _rows = new();
        private readonly Dictionary<string, List<string>> _subFolders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture> _folderIcons = new(StringComparer.Ordinal);
        private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

        private string _currentFolder;
        private string _selectedPath = string.Empty;
        private string _searchText = string.Empty;
        private bool _refreshQueued;
        private bool _disposed;

        private sealed class RowData
        {
            public VisualElement Row = null!;
            public string Path = string.Empty;
            public string Guid = string.Empty;
            public int InstanceId;
        }

        private ProjectBrowserRewriteView(EditorWindow window)
        {
            _window = window;
            _currentFolder = ResolveInitialFolder();
            ExpandAncestors(_currentFolder);

            _overlay = new VisualElement { name = "utkp-project-browser-rewrite" };
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = 0f;
            _overlay.style.top = 0f;
            _overlay.style.right = 0f;
            _overlay.style.bottom = 0f;
            _overlay.style.backgroundColor = Background;

            // Other extensions (for example EditorToolbox) attach a 20 px toolbar to ProjectBrowser.rootVisualElement.
            // Insert this view behind them and reserve that strip so their controls stay visible and clickable.
            var topSpacer = new VisualElement { name = "utkp-project-browser-toolbar-spacer" };
            topSpacer.style.height = 20f;
            topSpacer.style.flexShrink = 0f;
            _overlay.Add(topSpacer);

            var main = new VisualElement { name = "utkp-project-browser-main" };
            main.style.flexGrow = 1f;
            main.style.flexShrink = 1f;
            main.style.flexDirection = FlexDirection.Row;
            _overlay.Add(main);

            var treePane = new VisualElement { name = "utkp-project-browser-tree" };
            treePane.style.width = TreePaneWidth;
            treePane.style.flexShrink = 0f;
            treePane.style.borderRightWidth = 1f;
            treePane.style.borderRightColor = BorderColor;
            main.Add(treePane);

            var treeScroll = new ScrollView(ScrollViewMode.Vertical);
            treeScroll.style.flexGrow = 1f;
            _treeRows = new VisualElement { name = "utkp-project-browser-tree-rows" };
            _treeRows.style.flexGrow = 1f;
            treeScroll.Add(_treeRows);
            treePane.Add(treeScroll);

            var rightPane = new VisualElement { name = "utkp-project-browser-assets" };
            rightPane.style.flexGrow = 1f;
            rightPane.style.flexShrink = 1f;
            rightPane.style.flexDirection = FlexDirection.Column;
            main.Add(rightPane);

            var toolbar = new VisualElement { name = "utkp-project-browser-toolbar" };
            toolbar.style.height = 24f;
            toolbar.style.flexShrink = 0f;
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.alignItems = Align.Center;
            toolbar.style.paddingLeft = 6f;
            toolbar.style.paddingRight = 4f;
            toolbar.style.backgroundColor = ToolbarBackground;
            toolbar.style.borderBottomWidth = 1f;
            toolbar.style.borderBottomColor = BorderColor;
            rightPane.Add(toolbar);

            _pathLabel = new Label();
            _pathLabel.style.flexGrow = 1f;
            _pathLabel.style.flexShrink = 1f;
            _pathLabel.style.color = TextColor;
            _pathLabel.style.fontSize = 12f;
            toolbar.Add(_pathLabel);

            _searchField = new TextField();
            _searchField.style.width = 260f;
            _searchField.style.height = 20f;
            _searchField.style.marginLeft = 4f;
            _searchField.style.marginRight = 0f;
            _searchField.tooltip = "Filter items in the current folder by name";
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                RefreshAssets();
            });
            toolbar.Add(_searchField);

            var listArea = new VisualElement { name = "utkp-project-browser-list-area" };
            listArea.style.flexGrow = 1f;
            listArea.style.flexShrink = 1f;
            listArea.style.position = Position.Relative;
            rightPane.Add(listArea);

            _assetScroll = new ScrollView(ScrollViewMode.Vertical);
            _assetScroll.style.flexGrow = 1f;
            _listContent = new VisualElement { name = "utkp-project-browser-list-rows" };
            _listContent.style.flexGrow = 1f;
            _assetScroll.Add(_listContent);
            listArea.Add(_assetScroll);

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

            window.rootVisualElement.Insert(0, _overlay);
            _overlay.RegisterCallback<DetachFromPanelEvent>(OnDetachedFromPanel);
            EditorApplication.projectChanged += OnProjectChanged;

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

        private static Func<int, Texture2D>? CreateFolderIconLookup()
        {
            var type = ReflectionUtils.FindType("io.github.ykysnk.ykyToolkit.Editor.FolderIconStore");
            if (type == null) return null;
            return ReflectionWrapper.TryGetDelegate<Func<int, Texture2D>>(type, "GetIconForInstance");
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
        }

        private void AddTreeRow(string folder, int depth)
        {
            var expanded = _expanded.Contains(folder);
            var children = GetSubFolders(folder);
            var row = new VisualElement { tooltip = folder };
            row.style.height = RowHeight;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = depth * 14f + 4f;
            row.style.backgroundColor = string.Equals(folder, _currentFolder, StringComparison.Ordinal)
                ? SelectedColor
                : Transparent;

            var arrow = new Button(() => ToggleExpanded(folder)) { text = expanded ? "▾" : "▸" };
            arrow.style.width = 16f;
            arrow.style.height = 16f;
            arrow.style.marginLeft = 0f;
            arrow.style.marginRight = 0f;
            arrow.style.marginTop = 0f;
            arrow.style.marginBottom = 0f;
            arrow.style.paddingLeft = 0f;
            arrow.style.paddingRight = 0f;
            arrow.style.paddingTop = 0f;
            arrow.style.paddingBottom = 0f;
            arrow.style.borderLeftWidth = 0f;
            arrow.style.borderRightWidth = 0f;
            arrow.style.borderTopWidth = 0f;
            arrow.style.borderBottomWidth = 0f;
            arrow.style.backgroundColor = Transparent;
            arrow.style.color = TextColor;
            arrow.style.fontSize = 10f;
            arrow.focusable = false;
            if (children.Count == 0) arrow.style.visibility = Visibility.Hidden;
            arrow.RegisterCallback<MouseDownEvent>(evt => evt.StopPropagation());
            row.Add(arrow);

            var icon = new Image { image = GetFolderIcon(folder) };
            icon.style.width = IconSize;
            icon.style.height = IconSize;
            icon.style.marginRight = 4f;
            icon.scaleMode = ScaleMode.ScaleToFit;
            row.Add(icon);

            var label = new Label(Path.GetFileName(folder));
            label.style.color = TextColor;
            label.style.fontSize = 12f;
            row.Add(label);

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button == 0) SelectFolder(folder);
            });
            _treeRows.Add(row);

            if (!expanded) return;
            foreach (var child in children)
                AddTreeRow(child, depth + 1);
        }

        private void RefreshAssets()
        {
            if (_disposed) return;
            _listContent.Clear();
            _rows.Clear();
            _pathLabel.text = _currentFolder.Replace("/", " > ");

            var filter = _searchText.Trim();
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

            entries.Sort((left, right) =>
            {
                if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;
                return string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
            });

            foreach (var entry in entries)
                AddAssetRow(entry.Path, entry.IsFolder);

            _callbackOverlay?.MarkDirtyRepaint();
        }

        private void AddAssetRow(string path, bool isFolder)
        {
            var asset = LoadAssetObject(path, isFolder);
            var instanceId = asset != null ? asset.GetInstanceID() : 0;
            var guid = AssetDatabase.AssetPathToGUID(path);
            var icon = isFolder ? GetFolderIcon(path) : GetFileIcon(path, asset);

            var row = new VisualElement { tooltip = path };
            row.style.height = RowHeight;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 4f;
            row.style.backgroundColor = string.Equals(path, _selectedPath, StringComparison.Ordinal)
                ? SelectedColor
                : Transparent;

            var image = new Image { image = icon };
            image.style.width = IconSize;
            image.style.height = IconSize;
            image.style.marginRight = 4f;
            image.scaleMode = ScaleMode.ScaleToFit;
            row.Add(image);

            var label = new Label(Path.GetFileName(path));
            label.style.color = TextColor;
            label.style.fontSize = 12f;
            row.Add(label);

            var capturedPath = path;
            var capturedFolder = isFolder;
            var capturedAsset = asset;
            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _selectedPath = capturedPath;
                if (capturedAsset != null) Selection.activeObject = capturedAsset;
                UpdateRowSelection();
                if (evt.clickCount < 2) return;
                if (capturedFolder) SelectFolder(capturedPath);
                else if (capturedAsset != null) AssetDatabase.OpenAsset(capturedAsset);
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
            if (FolderIconLookup != null)
            {
                var folderObject = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder);
                if (folderObject != null) texture = FolderIconLookup(folderObject.GetInstanceID());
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
