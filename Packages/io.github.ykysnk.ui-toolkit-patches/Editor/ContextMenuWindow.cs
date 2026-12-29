using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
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
            internal bool Enabled = true;
            internal bool Checked;
            internal bool Separator;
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
        }

        private sealed class RawMenuItem
        {
            internal string Path = string.Empty;
            internal bool Separator;
            internal int Priority;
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

        internal static bool ShowMenuPath(string menuPath, Rect screenRect)
        {
            var entries = BuildFromMenuPath(menuPath);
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
            root.AddToClassList("uitk-patches-prefab-menu-window");
            if (!EditorGUIUtility.isProSkin) root.AddToClassList("uitk-patches-prefab-menu-window--light");
            root.style.flexDirection = FlexDirection.Row;
            root.style.alignItems = Align.FlexStart;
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
            panel.Element.style.flexDirection = FlexDirection.Column;
            panel.Element.style.flexShrink = 0f;
            if (depth > 0)
            {
                panel.Element.style.borderLeftWidth = 1f;
                panel.Element.style.borderLeftColor = new Color(1f, 1f, 1f, EditorGUIUtility.isProSkin ? 0.12f : 0.15f);
                panel.Element.style.paddingLeft = 4f;
                panel.Element.style.marginLeft = 4f;
            }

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

                var rowIndex = panel.Entries.Count;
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

                width = Mathf.Max(width, w + 60f + (entry.Icon != null ? 20f : 0f));
                height += ItemHeight;
            }

            panel.Width = Mathf.Min(Mathf.Ceil(width), MaxWidth);
            panel.Height = Mathf.Ceil(height);
            panel.Element.style.width = panel.Width;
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
            }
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
            if (entry.Children == null || entry.Children.Count == 0) return;
            AddPanel(entry.Children, panel.Depth + 1);
            RecalculateSize();
            if (_shown)
            {
                var rect = position;
                rect.width = _windowSize.x;
                rect.height = _windowSize.y;
                position = rect;
            }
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
        }

        private void RecalculateSize()
        {
            var width = 0f;
            var height = 0f;
            foreach (var panel in _panels)
            {
                width += panel.Width + (panel.Depth > 0 ? 9f : 0f);
                height = Mathf.Max(height, panel.Height);
            }

            _windowSize = new Vector2(
                Mathf.Ceil(width + WindowPadding * 2f + BorderWidth * 2f),
                Mathf.Ceil(height + WindowPadding * 2f + BorderWidth * 2f));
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

        private static List<Entry>? BuildFromMenuPath(string menuPath)
        {
            if (string.IsNullOrEmpty(menuPath)) return null;
            var prefix = menuPath.TrimEnd('/');
            if (prefix.Length == 0) return null;
            if (!Reflect.For(typeof(Menu)).Method("GetMenuItems", menuPath, true, true).TryInvoke(out var result) ||
                result is not IEnumerable items)
                return null;

            var raw = new List<RawMenuItem>();
            foreach (var item in items)
            {
                if (item == null) continue;
                var access = Reflect.For(item);
                if (!access.Property("path").TryGet<string>(out var path) || string.IsNullOrEmpty(path)) continue;
                access.Property("isSeparator").TryGet<bool>(out var separator);
                access.Property("priority").TryGet<int>(out var priority);
                raw.Add(new RawMenuItem { Path = path!, Separator = separator, Priority = priority });
            }

            var paths = new HashSet<string>(raw.Select(item => item.Path), StringComparer.Ordinal);
            var root = new List<Entry>();
            foreach (var item in raw)
            {
                if (item.Separator)
                {
                    var hasChildren = paths.Any(other => other.Length > item.Path.Length &&
                                                         other.StartsWith(item.Path + "/", StringComparison.Ordinal));
                    if (hasChildren) continue;
                    if (string.Equals(item.Path, prefix, StringComparison.Ordinal))
                    {
                        AddSeparator(root);
                    }
                    else if (item.Path.StartsWith(prefix + "/", StringComparison.Ordinal))
                    {
                        AddSeparatorAtPath(root, item.Path.Substring(prefix.Length + 1));
                    }
                    continue;
                }

                if (!item.Path.StartsWith(prefix + "/", StringComparison.Ordinal)) continue;
                var relative = item.Path.Substring(prefix.Length + 1);
                if (relative.Length == 0) continue;

                var fullPath = item.Path;
                var enabled = true;
                if (Reflect.For(typeof(Menu)).Method("GetEnabled", fullPath).TryInvoke(out var enabledValue) &&
                    enabledValue is bool enabledBool)
                    enabled = enabledBool;
                var isChecked = false;
                if (Reflect.For(typeof(Menu)).Method("GetChecked", fullPath).TryInvoke(out var checkedValue) &&
                    checkedValue is bool checkedBool)
                    isChecked = checkedBool;

                Action? action = null;
                if (enabled)
                {
                    var captured = fullPath;
                    action = () => EditorApplication.ExecuteMenuItem(captured);
                }

                AddPath(root, relative, new Entry
                {
                    Enabled = enabled,
                    Checked = isChecked,
                    Action = action
                });
            }

            return root;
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
