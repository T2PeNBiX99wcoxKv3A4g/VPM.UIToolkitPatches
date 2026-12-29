using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal sealed class ContextMenuWindow : EditorWindow
    {
        private const string StylesGuid = "9c6ae0b59da12024bb53ef8a7471caa0";
        private const float ItemHeight = 24f;
        private const float SeparatorHeight = 7f;
        private const float WindowPadding = 4f;
        private const float BorderWidth = 1f;
        private const float MinWidth = 140f;
        private const float MaxWidth = 640f;

        internal sealed class Entry
        {
            internal string Label = string.Empty;
            internal string? Shortcut;
            internal bool Enabled = true;
            internal bool Checked;
            internal bool Separator;
            internal int Priority;
            internal bool HasPriority;
            internal Texture? Icon;
            internal Action? Action;
            internal List<Entry>? Children;
        }

        private sealed class Panel
        {
            internal VisualElement Element = null!;
            internal List<Entry> Entries = new();
            internal List<VisualElement> Rows = new();
            internal float Width;
            internal float Height;
            internal int Depth;
            internal int ActiveRowIndex = -1;
        }

        private static ContextMenuWindow? _active;
        private static StyleSheet? _styleSheet;
        private static bool _styleSheetResolved;

        private readonly List<Panel> _panels = new();
        private readonly CancellationTokenSource _lifetimeCts = new();
        private VisualElement? _panelRow;
        private VisualElement? _root;
        private bool _shown;
        private bool _closing;
        private Vector2 _windowSize;

        internal static bool ShowGenericMenu(GenericMenu menu, Rect screenRect)
        {
            if (menu == null) return false;
            var entries = BuildFromGenericMenu(menu);
            return Show(entries, screenRect);
        }

        internal static bool ShowMenuPath(string menuPath, Rect screenRect, UnityEngine.Object? context = null)
        {
            var entries = BuildFromMenuPath(menuPath, context);
            return Show(entries, screenRect);
        }

        private static bool Show(List<Entry>? entries, Rect screenRect)
        {
            if (entries == null || entries.Count == 0) return false;
            CloseActive();

            var window = CreateInstance<ContextMenuWindow>();
            window.titleContent = GUIContent.none;
            window.hideFlags = HideFlags.DontSave;
            window.wantsMouseMove = true;
            window.Build(entries);

            var locationType = ReflectionUtils.FindType("UnityEditor.PopupLocation");
            var showModeType = ReflectionUtils.FindType("UnityEditor.ShowMode");
            if (locationType == null || showModeType == null)
            {
                DestroyImmediate(window);
                return false;
            }

            try
            {
                var locations = Array.CreateInstance(locationType, 4);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignLeft"), 0);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignRight"), 1);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignLeft"), 2);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignRight"), 3);
                var mode = Enum.Parse(showModeType, "PopupMenu");
                if (!Reflect.For(window)
                        .Method("ShowAsDropDown", screenRect, window._windowSize, locations, mode, true)
                        .TryInvoke(out _))
                {
                    DestroyImmediate(window);
                    return false;
                }

                _active = window;
                window._shown = true;
                return true;
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ContextMenuWindow),
                    "Failed to show UI Toolkit context menu: " + (exception.InnerException ?? exception).Message);
                if (ReferenceEquals(_active, window)) _active = null;
                DestroyImmediate(window);
                return false;
            }
        }

        private static void CloseActive()
        {
            var active = _active;
            if (active != null) active.CloseMenu();
        }

        private static StyleSheet? StyleSheet
        {
            get
            {
                if (_styleSheetResolved) return _styleSheet;
                _styleSheetResolved = true;
                _styleSheet = EditorUiAssets.LoadByGuid<StyleSheet>(StylesGuid);
                return _styleSheet;
            }
        }

        private void Build(List<Entry> entries)
        {
            var root = rootVisualElement;
            _root = root;
            root.style.flexDirection = FlexDirection.Row;
            root.style.alignItems = Align.FlexStart;
            root.style.backgroundColor = new Color(0f, 0f, 0f, 0f);
            var sheet = StyleSheet;
            if (sheet != null) root.styleSheets.Add(sheet);

            root.focusable = true;
            root.RegisterCallback<KeyDownEvent>(OnKeyDown);
            _panelRow = new VisualElement();
            _panelRow.style.flexDirection = FlexDirection.Row;
            _panelRow.style.alignItems = Align.FlexStart;
            root.Add(_panelRow);

            AddPanel(entries, 0);
            RecalculateSize();
            FocusMenuAsync(root).Forget();
        }

        private Panel AddPanel(List<Entry> entries, int depth)
        {
            var panel = new Panel { Entries = entries, Depth = depth };
            panel.Element = new VisualElement();
            panel.Element.AddToClassList("uitk-patches-prefab-menu-window");
            if (!EditorGUIUtility.isProSkin)
                panel.Element.AddToClassList("uitk-patches-prefab-menu-window--light");
            panel.Element.style.flexDirection = FlexDirection.Column;
            panel.Element.style.flexGrow = 0f;
            panel.Element.style.flexShrink = 0f;

            var width = MinWidth;
            var height = 0f;
            foreach (var entry in entries)
            {
                if (entry.Separator)
                {
                    var separator = new VisualElement();
                    separator.AddToClassList("uitk-patches-prefab-menu-window__separator");
                    separator.style.alignSelf = Align.Stretch;
                    separator.style.height = 1f;
                    separator.style.marginTop = 3f;
                    separator.style.marginBottom = 3f;
                    separator.style.backgroundColor = new Color(1f, 1f, 1f, EditorGUIUtility.isProSkin ? 0.18f : 0.14f);
                    separator.pickingMode = PickingMode.Ignore;
                    panel.Element.Add(separator);
                    panel.Rows.Add(separator);
                    height += SeparatorHeight;
                    continue;
                }

                var row = new VisualElement();
                row.AddToClassList("uitk-patches-prefab-menu-window__item");
                if (!entry.Enabled) row.AddToClassList("uitk-patches-prefab-menu-window__item--disabled");
                row.style.minWidth = MinWidth;
                row.style.height = ItemHeight;

                if (entry.Icon != null)
                {
                    var icon = new Image { image = entry.Icon, scaleMode = ScaleMode.ScaleToFit };
                    icon.style.width = 16f;
                    icon.style.height = 16f;
                    icon.style.marginRight = 4f;
                    icon.pickingMode = PickingMode.Ignore;
                    row.Add(icon);
                }

                var check = new Label(entry.Checked ? "✓" : string.Empty);
                check.AddToClassList("uitk-patches-prefab-menu-window__label");
                check.style.width = 14f;
                check.style.flexShrink = 0f;
                check.pickingMode = PickingMode.Ignore;
                row.Add(check);

                var label = new Label(entry.Label);
                label.AddToClassList("uitk-patches-prefab-menu-window__label");
                label.style.flexGrow = 1f;
                label.pickingMode = PickingMode.Ignore;
                row.Add(label);

                if (!string.IsNullOrEmpty(entry.Shortcut))
                {
                    var shortcut = new Label(entry.Shortcut);
                    shortcut.AddToClassList("uitk-patches-prefab-menu-window__label");
                    shortcut.style.marginLeft = 18f;
                    shortcut.style.unityTextAlign = TextAnchor.MiddleRight;
                    shortcut.style.opacity = 0.75f;
                    shortcut.pickingMode = PickingMode.Ignore;
                    row.Add(shortcut);
                }

                if (entry.Children != null && entry.Children.Count > 0)
                {
                    var arrow = new Label("›");
                    arrow.AddToClassList("uitk-patches-prefab-menu-window__label");
                    arrow.style.width = 14f;
                    arrow.style.flexShrink = 0f;
                    arrow.style.unityTextAlign = TextAnchor.MiddleRight;
                    arrow.pickingMode = PickingMode.Ignore;
                    row.Add(arrow);
                }

                var rowIndex = panel.Rows.Count;
                panel.Rows.Add(row);
                panel.Element.Add(row);

                if (entry.Enabled)
                {
                    row.RegisterCallback<PointerEnterEvent>(_ => OnRowHover(panel, rowIndex));
                    row.RegisterCallback<ClickEvent>(evt =>
                    {
                        evt.StopPropagation();
                        OnRowClick(panel, rowIndex);
                    });
                }

                var w = 0f;
                try
                {
                    w = EditorStyles.label.CalcSize(new GUIContent(entry.Label)).x;
                }
                catch (Exception)
                {
                    w = entry.Label.Length * 7f;
                }

                var shortcutWidth = 0f;
                if (!string.IsNullOrEmpty(entry.Shortcut))
                {
                    try
                    {
                        shortcutWidth = EditorStyles.label.CalcSize(new GUIContent(entry.Shortcut)).x + 18f;
                    }
                    catch (Exception)
                    {
                        shortcutWidth = entry.Shortcut!.Length * 7f + 18f;
                    }
                }

                width = Mathf.Max(width, w + shortcutWidth + 60f + (entry.Icon != null ? 20f : 0f));
                height += ItemHeight;
            }

            panel.Width = Mathf.Min(Mathf.Ceil(width), MaxWidth) + WindowPadding * 2f + BorderWidth * 2f;
            panel.Height = Mathf.Ceil(height) + WindowPadding * 2f + BorderWidth * 2f;
            panel.Element.style.width = panel.Width;
            panel.Element.style.height = panel.Height;
            _panels.Add(panel);
            _panelRow!.Add(panel.Element);
            return panel;
        }

        private void OnRowHover(Panel panel, int entryIndex)
        {
            if (_closing || entryIndex < 0 || entryIndex >= panel.Entries.Count) return;
            var entry = panel.Entries[entryIndex];
            if (entry.Separator) return;
            if (entry.Children != null && entry.Children.Count > 0)
            {
                OpenSubmenu(panel, entryIndex);
            }
            else
            {
                ClosePanelsAfter(panel);
                SetActiveRow(panel, -1);
            }
        }

        private void SetActiveRow(Panel panel, int entryIndex)
        {
            if (panel.ActiveRowIndex == entryIndex) return;
            if (panel.ActiveRowIndex >= 0 && panel.ActiveRowIndex < panel.Rows.Count)
                panel.Rows[panel.ActiveRowIndex].RemoveFromClassList(
                    "uitk-patches-prefab-menu-window__item--selected");
            panel.ActiveRowIndex = entryIndex;
            if (panel.ActiveRowIndex >= 0 && panel.ActiveRowIndex < panel.Rows.Count)
                panel.Rows[panel.ActiveRowIndex].AddToClassList(
                    "uitk-patches-prefab-menu-window__item--selected");
        }

        private void OnRowClick(Panel panel, int entryIndex)
        {
            if (_closing || entryIndex < 0 || entryIndex >= panel.Entries.Count) return;
            var entry = panel.Entries[entryIndex];
            if (entry.Separator || !entry.Enabled) return;
            if (entry.Children != null && entry.Children.Count > 0)
            {
                OpenSubmenu(panel, entryIndex);
                return;
            }

            var action = entry.Action;
            CloseMenu();
            if (action == null) return;
            try
            {
                action();
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ContextMenuWindow),
                    "Failed to invoke context menu item: " + (exception.InnerException ?? exception).Message);
            }
        }

        private void OpenSubmenu(Panel panel, int entryIndex)
        {
            var panelIndex = _panels.IndexOf(panel);
            if (panelIndex < 0) return;
            ClosePanelsAfter(panel);
            var entry = panel.Entries[entryIndex];
            if (entry.Children == null || entry.Children.Count == 0)
            {
                SetActiveRow(panel, -1);
                return;
            }

            SetActiveRow(panel, entryIndex);
            AddPanel(entry.Children, panel.Depth + 1);
            RecalculateSize();
            ApplyWindowSize();
        }

        private void ClosePanelsAfter(Panel panel)
        {
            var index = _panels.IndexOf(panel);
            if (index < 0) return;
            for (var i = _panels.Count - 1; i > index; i--)
            {
                _panels[i].Element.RemoveFromHierarchy();
                _panels.RemoveAt(i);
            }

            RecalculateSize();
            ApplyWindowSize();
        }

        private void ApplyWindowSize()
        {
            if (!_shown) return;
            var rect = position;
            rect.width = _windowSize.x;
            rect.height = _windowSize.y;
            minSize = _windowSize;
            maxSize = _windowSize;
            position = rect;
        }

        private void RecalculateSize()
        {
            var width = 0f;
            var height = 0f;
            foreach (var panel in _panels)
            {
                width += panel.Width;
                height = Mathf.Max(height, panel.Height);
            }

            _windowSize = new Vector2(Mathf.Ceil(width), Mathf.Ceil(height));
        }

        private async UniTaskVoid FocusMenuAsync(VisualElement root)
        {
            try
            {
                await UniTask.Delay(16, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_closing || _root == null || _root.panel == null) return;
            _root.Focus();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
            {
                evt.StopPropagation();
                CloseMenu();
            }
        }

        private void OnLostFocus()
        {
            if (!_closing) CloseMenu();
        }

        private void OnDisable()
        {
            if (ReferenceEquals(_active, this)) _active = null;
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

        private void CloseMenu()
        {
            if (_closing) return;
            _closing = true;
            if (ReferenceEquals(_active, this)) _active = null;
            Close();
        }

        private static List<Entry>? BuildFromGenericMenu(GenericMenu menu)
        {
            if (!Reflect.For(menu).Property("menuItems").TryGet<IList>(out var items) || items == null)
                return null;

            var root = new List<Entry>();
            foreach (var item in items)
            {
                if (item == null) continue;
                var access = Reflect.For(item);
                if (access.Field("separator").TryGet<bool>(out var separator) && separator)
                {
                    access.Field("content").TryGet<GUIContent>(out var separatorContent);
                    AddSeparatorAtPath(root, separatorContent?.text ?? string.Empty);
                    continue;
                }

                if (!access.Field("content").TryGet<GUIContent>(out var content) || content == null) continue;
                var text = content.text ?? string.Empty;
                if (string.IsNullOrEmpty(text)) continue;

                Action? action = null;
                if (access.Field("func").TryGet<GenericMenu.MenuFunction>(out var function) && function != null)
                {
                    var captured = function;
                    action = () => captured();
                }
                else if (access.Field("func2").TryGet<GenericMenu.MenuFunction2>(out var function2) &&
                         function2 != null)
                {
                    access.Field("userData").TryGet<object>(out var userData);
                    var captured = function2;
                    var data = userData;
                    action = () => captured(data);
                }

                access.Field("on").TryGet<bool>(out var isChecked);
                var enabled = action != null;
                AddPath(root, text, new Entry
                {
                    Enabled = enabled,
                    Checked = isChecked,
                    Icon = content.image,
                    Action = action
                });
            }

            return root;
        }

        internal static bool ShowCustomMenu(string[] options, bool[]? enabled, bool[]? separator, int[]? selected,
            EditorUtility.SelectMenuItemFunction? callback, object? userData, Rect screenRect)
        {
            var entries = BuildFromCustomMenu(options, enabled, separator, selected, callback, userData);
            return Show(entries, screenRect);
        }

        private static List<Entry>? BuildFromCustomMenu(string[]? options, bool[]? enabled, bool[]? separator,
            int[]? selected, EditorUtility.SelectMenuItemFunction? callback, object? userData)
        {
            if (options == null || options.Length == 0) return null;
            var selectedSet = selected != null ? new HashSet<int>(selected) : null;
            var root = new List<Entry>();
            for (var i = 0; i < options.Length; i++)
            {
                var option = options[i] ?? string.Empty;
                if (separator != null && i < separator.Length && separator[i])
                {
                    AddSeparatorAtPath(root, option);
                    continue;
                }

                if (string.IsNullOrEmpty(option)) continue;
                var isEnabled = enabled == null || i >= enabled.Length || enabled[i];
                var isChecked = selectedSet != null && selectedSet.Contains(i);
                var index = i;
                var capturedOptions = options;
                var capturedUserData = userData;
                Action? action = null;
                if (isEnabled && callback != null)
                {
                    var capturedCallback = callback;
                    action = () => capturedCallback(capturedUserData, capturedOptions, index);
                }

                AddPath(root, option, new Entry
                {
                    Enabled = isEnabled,
                    Checked = isChecked,
                    Action = action
                });
            }

            return root.Count > 0 ? root : null;
        }

        private static List<Entry>? BuildFromMenuPath(string menuPath)
        {
            return BuildFromMenuPath(menuPath, null);
        }

        private static List<Entry>? BuildFromMenuPath(string menuPath, UnityEngine.Object? context)
        {
            if (string.IsNullOrEmpty(menuPath)) return null;
            var prefix = menuPath.TrimEnd('/');
            if (prefix.Length == 0) return null;
            if (!Reflect.For(typeof(Menu)).Method("GetMenuItems", menuPath, true, true).TryInvoke(out var result) ||
                result is not IEnumerable items)
                return null;

            var root = new List<Entry>();
            var containers = new Dictionary<string, List<Entry>>(StringComparer.Ordinal)
            {
                [prefix] = root
            };

            foreach (var item in items)
            {
                if (item == null) continue;
                var access = Reflect.For(item);
                if (!access.Property("path").TryGet<string>(out var rawPath) || string.IsNullOrEmpty(rawPath)) continue;
                var path = rawPath!;
                access.Property("isSeparator").TryGet<bool>(out var separator);
                access.Property("priority").TryGet<int>(out var priority);
                if (!string.Equals(path, prefix, StringComparison.Ordinal) &&
                    !path.StartsWith(prefix + "/", StringComparison.Ordinal))
                    continue;

                if (separator)
                {
                    if (string.Equals(path, prefix, StringComparison.Ordinal))
                    {
                        AddSeparator(root);
                        continue;
                    }

                    if (containers.TryGetValue(path, out var existingContainer))
                        AddSeparator(existingContainer);
                    else
                        EnsureContainer(containers, path, prefix, priority);
                    continue;
                }

                if (!path.StartsWith(prefix + "/", StringComparison.Ordinal)) continue;
                var relative = path.Substring(prefix.Length + 1);
                if (relative.Length == 0) continue;
                var slash = relative.LastIndexOf('/');
                var label = slash >= 0 ? relative.Substring(slash + 1) : relative;
                if (label.Length == 0) continue;

                var parentPath = slash >= 0 ? prefix + "/" + relative.Substring(0, slash) : prefix;
                var container = EnsureContainer(containers, parentPath, prefix, priority);

                var enabled = true;
                if (Reflect.For(typeof(Menu)).Method("GetEnabled", path).TryInvoke(out var enabledValue) &&
                    enabledValue is bool enabledBool)
                    enabled = enabledBool;
                var isChecked = false;
                if (Reflect.For(typeof(Menu)).Method("GetChecked", path).TryInvoke(out var checkedValue) &&
                    checkedValue is bool checkedBool)
                    isChecked = checkedBool;

                Action? action = null;
                if (enabled)
                {
                    var captured = path;
                    var capturedContext = context;
                    if (capturedContext == null)
                    {
                        action = () => EditorApplication.ExecuteMenuItem(captured);
                    }
                    else
                    {
                        var targetContext = capturedContext;
                        action = () =>
                        {
                            if (!Reflect.For(typeof(EditorApplication))
                                    .Method("ExecuteMenuItemWithTemporaryContext", captured,
                                        new UnityEngine.Object[] { targetContext })
                                    .TryInvoke(out _))
                                EditorApplication.ExecuteMenuItem(captured);
                        };
                    }
                }

                container.Add(new Entry
                {
                    Label = label,
                    Shortcut = GetShortcutText(path),
                    Enabled = enabled,
                    Checked = isChecked,
                    Priority = priority,
                    HasPriority = true,
                    Action = action
                });
            }

            RemoveEmptyFolders(root);
            ApplyAutomaticSeparators(root);
            return root.Count > 0 ? root : null;
        }

        private static string? GetShortcutText(string fullMenuPath)
        {
            try
            {
                var binding = ShortcutManager.instance.GetShortcutBinding("Main Menu/" + fullMenuPath);
                var text = binding.ToString();
                if (!string.IsNullOrEmpty(text)) return text;
            }
            catch (Exception)
            {
                // Some menu entries are not registered as shortcuts.
            }

            return null;
        }

        private static List<Entry> EnsureContainer(Dictionary<string, List<Entry>> containers, string path,
            string prefix, int priority)
        {
            if (containers.TryGetValue(path, out var existing)) return existing;

            var lastSlash = path.LastIndexOf('/');
            var label = lastSlash >= 0 ? path.Substring(lastSlash + 1) : path;
            var parentPath = lastSlash >= 0 ? path.Substring(0, lastSlash) : prefix;
            var parent = string.Equals(parentPath, prefix, StringComparison.Ordinal)
                ? containers[prefix]
                : EnsureContainer(containers, parentPath, prefix, priority);

            var folder = new Entry
            {
                Label = label,
                Priority = priority,
                HasPriority = true,
                Children = new List<Entry>()
            };
            parent.Add(folder);
            var children = folder.Children!;
            containers[path] = children;
            return children;
        }

        private static void RemoveEmptyFolders(List<Entry> entries)
        {
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                var entry = entries[i];
                if (entry.Separator || entry.Children == null) continue;
                RemoveEmptyFolders(entry.Children);
                if (entry.Children.Count == 0 && entry.Action == null) entries.RemoveAt(i);
            }
        }

        private static void ApplyAutomaticSeparators(List<Entry> entries)
        {
            Entry? previous = null;
            var result = new List<Entry>(entries.Count);
            foreach (var entry in entries)
            {
                if (entry.Separator)
                {
                    if (result.Count > 0 && !result[result.Count - 1].Separator) result.Add(entry);
                    continue;
                }

                if (previous != null && previous.HasPriority && entry.HasPriority &&
                    entry.Priority > previous.Priority + 10 &&
                    result.Count > 0 && !result[result.Count - 1].Separator)
                    result.Add(new Entry { Separator = true });

                result.Add(entry);
                previous = entry;
            }

            if (result.Count > 0 && result[result.Count - 1].Separator)
                result.RemoveAt(result.Count - 1);

            entries.Clear();
            entries.AddRange(result);

            foreach (var entry in entries)
            {
                if (!entry.Separator && entry.Children != null && entry.Children.Count > 0)
                    ApplyAutomaticSeparators(entry.Children);
            }
        }

        private static void AddSeparator(List<Entry> root)
        {
            if (root.Count == 0 || root[root.Count - 1].Separator) return;
            root.Add(new Entry { Separator = true });
        }

        private static void AddSeparatorAtPath(List<Entry> root, string path)
        {
            var parts = (path ?? string.Empty).Trim('/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                AddSeparator(root);
                return;
            }

            var current = root;
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                Entry? entry = null;
                for (var j = 0; j < current.Count; j++)
                {
                    var existing = current[j];
                    if (!existing.Separator && string.Equals(existing.Label, part, StringComparison.Ordinal))
                    {
                        entry = existing;
                        break;
                    }
                }

                if (entry == null)
                {
                    entry = new Entry { Label = part, Children = new List<Entry>() };
                    current.Add(entry);
                }

                entry.Children ??= new List<Entry>();
                current = entry.Children;
            }

            AddSeparator(current);
        }

        private static void AddPath(List<Entry> root, string path, Entry leaf)
        {
            var parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;
            var current = root;
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                var isLast = i == parts.Length - 1;
                Entry? entry = null;
                for (var j = 0; j < current.Count; j++)
                {
                    var existing = current[j];
                    if (!existing.Separator && string.Equals(existing.Label, part, StringComparison.Ordinal))
                    {
                        entry = existing;
                        break;
                    }
                }

                if (entry == null)
                {
                    entry = new Entry { Label = part };
                    current.Add(entry);
                }

                if (isLast)
                {
                    entry.Enabled = leaf.Enabled;
                    entry.Checked = leaf.Checked;
                    entry.Icon = leaf.Icon;
                    entry.Action = leaf.Action;
                    return;
                }

                entry.Children ??= new List<Entry>();
                current = entry.Children;
            }
        }
    }
}
