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
        private const float VerticalScrollerWidth = 14f;
        private const int CloseAnimationMs = 130;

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

        private static readonly List<ContextMenuWindow> OpenWindows = new();
        private static readonly List<ContextMenuWindow> ClosingWindows = new();
        private static ContextMenuWindow? _rootWindow;
        private static StyleSheet? _styleSheet;
        private static bool _styleSheetResolved;
        private static bool _closingAll;
        private static int _focusCheckRetries;

        private readonly List<Entry> _items = new();
        private readonly List<VisualElement> _rows = new();
        private readonly CancellationTokenSource _lifetimeCts = new();
        private VisualElement? _root;
        private VisualElement? _panel;
        private ScrollView? _scrollView;
        private int _depth;
        private int _activeRowIndex = -1;
        private bool _shown;
        private bool _closing;
        private bool _dismissing;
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

        internal static bool ShowCustomMenu(string[] options, bool[]? enabled, bool[]? separator, int[]? selected,
            EditorUtility.SelectMenuItemFunction? callback, object? userData, Rect screenRect)
        {
            var entries = BuildFromCustomMenu(options, enabled, separator, selected, callback, userData);
            return Show(entries, screenRect);
        }

        private static bool Show(List<Entry>? entries, Rect screenRect)
        {
            if (entries == null || entries.Count == 0) return false;
            CloseAllImmediate();
            CancelFocusCheck();

            var window = CreateWindow(entries, 0, GetMaxMenuHeight(screenRect));
            OpenWindows.Add(window);
            _rootWindow = window;
            if (!TryShowWindow(window, screenRect))
            {
                window._closing = true;
                OpenWindows.Remove(window);
                if (ReferenceEquals(_rootWindow, window)) _rootWindow = null;
                DestroyImmediate(window);
                return false;
            }

            window._shown = true;
            if (window._root != null) window.FocusMenuAsync(window._root).Forget();
            return true;
        }

        private void FitPanelToWindow()
        {
            if (_panel == null) return;
            var actual = position;
            if (actual.height > 1f && actual.height + 0.5f < _windowSize.y)
            {
                _windowSize = new Vector2(_windowSize.x, actual.height);
                _panel.style.height = actual.height;
            }

            if (actual.width > 1f && actual.width + 0.5f < _windowSize.x)
            {
                _windowSize = new Vector2(actual.width, _windowSize.y);
                _panel.style.width = actual.width;
            }
        }

        private static ContextMenuWindow CreateWindow(List<Entry> entries, int depth, float maxHeight)
        {
            var window = CreateInstance<ContextMenuWindow>();
            window.titleContent = GUIContent.none;
            window.hideFlags = HideFlags.DontSave;
            window.wantsMouseMove = true;
            window._depth = depth;
            window.Build(entries, maxHeight);
            return window;
        }

        private static float GetMaxMenuHeight(Rect screenRect)
        {
            var screenHeight = Screen.currentResolution.height > 0 ? Screen.currentResolution.height : 1080f;
            var maxHeight = Mathf.Max(ItemHeight + WindowPadding * 2f + BorderWidth * 2f, screenHeight - 32f);
            if (screenRect.y <= 0f) return maxHeight;
            var above = screenRect.y - 16f;
            var below = screenHeight - screenRect.y - 16f;
            var available = Mathf.Max(above, below);
            var minimum = ItemHeight * 3f + WindowPadding * 2f + BorderWidth * 2f;
            return available >= minimum ? Mathf.Min(maxHeight, available) : maxHeight;
        }

        private static bool TryShowWindow(ContextMenuWindow window, Rect screenRect)
        {
            var locationType = ReflectionUtils.FindType("UnityEditor.PopupLocation");
            var showModeType = ReflectionUtils.FindType("UnityEditor.ShowMode");
            if (locationType == null || showModeType == null) return false;

            try
            {
                var locations = Array.CreateInstance(locationType, 4);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignLeft"), 0);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignRight"), 1);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignLeft"), 2);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignRight"), 3);
                var mode = Enum.Parse(showModeType, "PopupMenu");
                if (Reflect.For(window)
                        .Method("ShowAsDropDown", screenRect, window._windowSize, locations, mode, true)
                        .TryInvoke(out _))
                    return true;
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ContextMenuWindow),
                    "Failed to show UI Toolkit context menu: " + (exception.InnerException ?? exception).Message);
            }

            return false;
        }

        private static void CancelFocusCheck()
        {
            EditorApplication.delayCall -= DelayedFocusCheck;
            _focusCheckRetries = 0;
        }

        private static void ScheduleFocusCheck()
        {
            EditorApplication.delayCall -= DelayedFocusCheck;
            EditorApplication.delayCall += DelayedFocusCheck;
        }

        private static void DelayedFocusCheck()
        {
            if (OpenWindows.Count == 0) return;
            var focused = EditorWindow.focusedWindow;
            if (focused is ContextMenuWindow window && OpenWindows.Contains(window)) return;
            if (focused == null && _focusCheckRetries < 2)
            {
                _focusCheckRetries++;
                EditorApplication.delayCall += DelayedFocusCheck;
                return;
            }

            _focusCheckRetries = 0;
            CloseAllAnimated();
        }

        private static void CloseAllImmediate()
        {
            if (_closingAll) return;
            CancelFocusCheck();
            _closingAll = true;
            try
            {
                var windows = new List<ContextMenuWindow>();
                foreach (var window in OpenWindows)
                    if (window != null && !windows.Contains(window))
                        windows.Add(window);
                foreach (var window in ClosingWindows)
                    if (window != null && !windows.Contains(window))
                        windows.Add(window);
                OpenWindows.Clear();
                ClosingWindows.Clear();
                _rootWindow = null;
                foreach (var window in windows)
                {
                    window._closing = true;
                    window._dismissing = true;
                    try
                    {
                        window.Close();
                    }
                    catch (Exception)
                    {
                        // The window may already be destroyed during a domain reload.
                    }
                }
            }
            finally
            {
                _closingAll = false;
            }
        }

        private static void CloseAllAnimated()
        {
            if (_closingAll) return;
            CancelFocusCheck();
            var windows = new List<ContextMenuWindow>(OpenWindows);
            OpenWindows.Clear();
            _rootWindow = null;
            foreach (var window in windows)
            {
                if (window == null) continue;
                if (window._closing || window._dismissing || window._panel == null)
                {
                    window.CloseImmediate();
                    continue;
                }

                window._dismissing = true;
                window._panel.RemoveFromClassList("uitk-patches-prefab-menu-window--entering");
                window._panel.RemoveFromClassList("utkp-context-menu-panel--entering");
                window._panel.AddToClassList("utkp-context-menu-panel--leaving");
                ClosingWindows.Add(window);
                window.FinalizeCloseAnimatedAsync().Forget();
            }
        }

        private async UniTaskVoid FinalizeCloseAnimatedAsync()
        {
            try
            {
                await UniTask.Delay(CloseAnimationMs, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_closing) return;
            _closing = true;
            ClosingWindows.Remove(this);
            try
            {
                Close();
            }
            catch (Exception)
            {
                // The window may already be destroyed.
            }
        }

        private void CloseImmediate()
        {
            if (_closing) return;
            _closing = true;
            _dismissing = true;
            OpenWindows.Remove(this);
            ClosingWindows.Remove(this);
            try
            {
                Close();
            }
            catch (Exception)
            {
                // The window may already be destroyed.
            }
        }

        private static bool HasWindowsDeeperThan(int depth)
        {
            foreach (var window in OpenWindows)
            {
                if (window != null && window._depth > depth) return true;
            }

            return false;
        }

        private static void CloseWindowsDeeperThan(int depth, bool focusParent)
        {
            var toClose = new List<ContextMenuWindow>();
            ContextMenuWindow? parent = null;
            foreach (var window in OpenWindows)
            {
                if (window == null) continue;
                if (window._depth == depth) parent = window;
                else if (window._depth > depth) toClose.Add(window);
            }

            foreach (var window in toClose) window.CloseWindowOnly();
            if (focusParent && parent != null && parent._shown && !parent._closing && !parent._dismissing)
            {
                parent.Focus();
                parent._root?.Focus();
            }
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

        private void Build(List<Entry> entries, float maxHeight)
        {
            var root = rootVisualElement;
            _root = root;
            root.style.flexDirection = FlexDirection.Column;
            root.style.backgroundColor = new Color(0f, 0f, 0f, 0f);
            var sheet = StyleSheet;
            if (sheet != null) root.styleSheets.Add(sheet);

            root.focusable = true;
            root.RegisterCallback<KeyDownEvent>(OnKeyDown);

            var panel = new VisualElement();
            _panel = panel;
            panel.AddToClassList("uitk-patches-prefab-menu-window");
            panel.AddToClassList("utkp-context-menu-panel");
            panel.AddToClassList("uitk-patches-prefab-menu-window--entering");
            if (!EditorGUIUtility.isProSkin)
                panel.AddToClassList("uitk-patches-prefab-menu-window--light");
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.flexGrow = 0f;
            panel.style.flexShrink = 0f;
            root.Add(panel);

            var scrollView = new ScrollView(ScrollViewMode.Vertical)
            {
                name = "utkp-context-menu-scroll",
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Auto
            };
            scrollView.AddToClassList("utkp-context-menu-scroll");
            scrollView.style.flexGrow = 1f;
            scrollView.style.flexShrink = 1f;
            scrollView.style.marginLeft = 0f;
            scrollView.style.marginRight = 0f;
            scrollView.style.marginTop = 0f;
            scrollView.style.marginBottom = 0f;
            scrollView.style.paddingLeft = 0f;
            scrollView.style.paddingRight = 0f;
            scrollView.style.paddingTop = 0f;
            scrollView.style.paddingBottom = 0f;
            _scrollView = scrollView;
            panel.Add(scrollView);
            var content = scrollView.contentContainer;
            content.style.flexDirection = FlexDirection.Column;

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
                    content.Add(separator);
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
                label.style.flexShrink = 1f;
                label.style.overflow = Overflow.Hidden;
                label.style.textOverflow = TextOverflow.Ellipsis;
                label.pickingMode = PickingMode.Ignore;
                row.Add(label);

                if (!string.IsNullOrEmpty(entry.Shortcut))
                {
                    var shortcut = new Label(entry.Shortcut);
                    shortcut.AddToClassList("uitk-patches-prefab-menu-window__label");
                    shortcut.style.marginLeft = 18f;
                    shortcut.style.flexShrink = 0f;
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

                var rowIndex = _items.Count;
                _items.Add(entry);
                _rows.Add(row);
                content.Add(row);

                if (entry.Enabled)
                {
                    row.RegisterCallback<PointerEnterEvent>(_ => OnRowHover(rowIndex));
                    row.RegisterCallback<ClickEvent>(evt =>
                    {
                        evt.StopPropagation();
                        OnRowClick(rowIndex);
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

            var panelWidth = Mathf.Min(Mathf.Ceil(width), MaxWidth) + WindowPadding * 2f + BorderWidth * 2f;
            var contentHeight = Mathf.Ceil(height) + WindowPadding * 2f + BorderWidth * 2f;
            var scrollable = contentHeight > maxHeight + 0.5f;
            if (scrollable) panelWidth += VerticalScrollerWidth;
            scrollView.verticalScrollerVisibility = scrollable ? ScrollerVisibility.Auto : ScrollerVisibility.Hidden;
            var panelHeight = scrollable ? maxHeight : contentHeight;
            panel.style.width = panelWidth;
            panel.style.height = panelHeight;
            _windowSize = new Vector2(panelWidth, panelHeight);
        }

        private void OnRowHover(int entryIndex)
        {
            if (_closing || _dismissing || entryIndex < 0 || entryIndex >= _items.Count) return;
            var entry = _items[entryIndex];
            if (entry.Children != null && entry.Children.Count > 0)
            {
                OpenSubmenu(entryIndex);
            }
            else
            {
                CloseWindowsDeeperThan(_depth, true);
                SetActiveRow(-1);
            }
        }

        private void SetActiveRow(int entryIndex)
        {
            if (_activeRowIndex == entryIndex) return;
            if (_activeRowIndex >= 0 && _activeRowIndex < _rows.Count)
                _rows[_activeRowIndex].RemoveFromClassList("uitk-patches-prefab-menu-window__item--selected");
            _activeRowIndex = entryIndex;
            if (_activeRowIndex >= 0 && _activeRowIndex < _rows.Count)
                _rows[_activeRowIndex].AddToClassList("uitk-patches-prefab-menu-window__item--selected");
        }

        private void OnRowClick(int entryIndex)
        {
            if (_closing || _dismissing || entryIndex < 0 || entryIndex >= _items.Count) return;
            var entry = _items[entryIndex];
            if (!entry.Enabled) return;
            if (entry.Children != null && entry.Children.Count > 0)
            {
                OpenSubmenu(entryIndex);
                return;
            }

            var action = entry.Action;
            CloseAllAnimated();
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

        private void OpenSubmenu(int entryIndex)
        {
            if (_closing || _dismissing || entryIndex < 0 || entryIndex >= _items.Count) return;
            var entry = _items[entryIndex];
            if (entry.Children == null || entry.Children.Count == 0) return;

            CloseWindowsDeeperThan(_depth, false);
            SetActiveRow(entryIndex);

            var child = CreateWindow(entry.Children, _depth + 1, GetMaxMenuHeight(new Rect(0f, 0f, 0f, 0f)));
            var parentRect = position;
            var rowRect = _rows[entryIndex].worldBound;
            var screen = Screen.currentResolution;
            var x = parentRect.x + parentRect.width;
            var y = parentRect.y + rowRect.yMin;
            var screenWidth = screen.width > 0 ? screen.width : 1920f;
            var screenHeight = screen.height > 0 ? screen.height : 1080f;

            if (x + child._windowSize.x > screenWidth && parentRect.x - child._windowSize.x >= 0f)
                x = parentRect.x - child._windowSize.x;
            if (x + child._windowSize.x > screenWidth)
                x = Mathf.Max(0f, screenWidth - child._windowSize.x);
            if (y + child._windowSize.y > screenHeight)
                y = Mathf.Max(0f, screenHeight - child._windowSize.y);

            OpenWindows.Add(child);
            if (!TryShowWindow(child, new Rect(x, y, 0f, 0f)))
            {
                child._closing = true;
                OpenWindows.Remove(child);
                DestroyImmediate(child);
                SetActiveRow(-1);
                return;
            }

            child._shown = true;
            if (child._root != null) child.FocusMenuAsync(child._root).Forget();
        }

        private void CloseWindowOnly()
        {
            CloseImmediate();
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

            if (_closing || _dismissing || _root == null || _panel == null) return;
            FitPanelToWindow();
            _panel.RemoveFromClassList("uitk-patches-prefab-menu-window--entering");
            _panel.RemoveFromClassList("utkp-context-menu-panel--entering");
            if (_root.panel == null || !ReferenceEquals(EditorWindow.focusedWindow, this)) return;
            _root.Focus();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
            {
                evt.StopPropagation();
                if (!_closing && !_dismissing) CloseAllAnimated();
                return;
            }

            if (_closing || _dismissing || _items.Count == 0) return;
            switch (evt.keyCode)
            {
                case KeyCode.DownArrow:
                    MoveActiveRow(1);
                    break;
                case KeyCode.UpArrow:
                    MoveActiveRow(-1);
                    break;
                case KeyCode.RightArrow:
                    if (_activeRowIndex < 0 || _activeRowIndex >= _items.Count) return;
                    if (_items[_activeRowIndex].Children is { Count: > 0 })
                        OpenSubmenu(_activeRowIndex);
                    else
                        return;
                    break;
                case KeyCode.LeftArrow:
                    if (_activeRowIndex >= 0 && _activeRowIndex < _items.Count &&
                        _items[_activeRowIndex].Children is { Count: > 0 } && HasWindowsDeeperThan(_depth))
                    {
                        CloseWindowsDeeperThan(_depth, true);
                    }
                    else if (_depth > 0)
                    {
                        CloseWindowsDeeperThan(_depth - 1, true);
                    }
                    else
                    {
                        return;
                    }
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (_activeRowIndex < 0 || _activeRowIndex >= _items.Count) return;
                    OnRowClick(_activeRowIndex);
                    break;
                default:
                    return;
            }

            evt.StopPropagation();
            evt.PreventDefault();
        }

        private void MoveActiveRow(int direction)
        {
            if (_items.Count == 0) return;
            var index = _activeRowIndex;
            if (index < 0) index = direction > 0 ? -1 : _items.Count;
            while (true)
            {
                index += direction;
                if (index < 0 || index >= _items.Count) return;
                var entry = _items[index];
                if (entry.Separator || !entry.Enabled) continue;
                CloseWindowsDeeperThan(_depth, false);
                SetActiveRow(index);
                EnsureRowVisible(_rows[index]);
                return;
            }
        }

        private void EnsureRowVisible(VisualElement row)
        {
            if (_scrollView == null || row.panel == null) return;
            _scrollView.schedule.Execute(() =>
            {
                if (_scrollView == null || row.panel == null) return;
                var view = _scrollView.worldBound;
                var bounds = row.worldBound;
                var delta = 0f;
                if (bounds.yMin < view.yMin) delta = bounds.yMin - view.yMin;
                else if (bounds.yMax > view.yMax) delta = bounds.yMax - view.yMax;
                if (Mathf.Abs(delta) < 0.5f) return;

                var offset = _scrollView.scrollOffset;
                var maxOffset = Mathf.Max(0f, _scrollView.contentContainer.layout.height - _scrollView.layout.height);
                _scrollView.scrollOffset = new Vector2(offset.x, Mathf.Clamp(offset.y + delta, 0f, maxOffset));
            });
        }

        private void OnLostFocus()
        {
            if (_closing || _closingAll || _dismissing) return;
            ScheduleFocusCheck();
        }

        private void OnDisable()
        {
            OpenWindows.Remove(this);
            ClosingWindows.Remove(this);
            if (ReferenceEquals(_rootWindow, this)) _rootWindow = null;
            try
            {
                _lifetimeCts.Cancel();
                _lifetimeCts.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            if (!_closingAll && !_closing && _depth == 0) CloseAllImmediate();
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
                var rawText = content.text ?? string.Empty;
                var tabIndex = rawText.IndexOf('\t');
                var text = tabIndex >= 0 ? rawText.Substring(0, tabIndex) : rawText;
                var textShortcut = tabIndex >= 0 ? rawText.Substring(tabIndex + 1).Trim() : null;
                if (string.IsNullOrEmpty(text)) continue;

                Action? action = null;
                string? methodName = null;
                if (access.Field("func").TryGet<GenericMenu.MenuFunction>(out var function) && function != null)
                {
                    methodName = function.Method?.Name;
                    var captured = function;
                    action = () => captured();
                }
                else if (access.Field("func2").TryGet<GenericMenu.MenuFunction2>(out var function2) &&
                         function2 != null)
                {
                    methodName = function2.Method?.Name;
                    access.Field("userData").TryGet<object>(out var userData);
                    var captured = function2;
                    var data = userData;
                    action = () => captured(data);
                }

                access.Field("on").TryGet<bool>(out var isChecked);
                var enabled = action != null;
                var shortcut = string.IsNullOrEmpty(textShortcut)
                    ? GetShortcutForItem(text, methodName)
                    : textShortcut;
                AddPath(root, text, new Entry
                {
                    Shortcut = shortcut,
                    Enabled = enabled,
                    Checked = isChecked,
                    Icon = content.image,
                    Action = action
                });
            }

            return root;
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
                    Shortcut = GetShortcutText(path) ?? GetShortcutForLabel(label),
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
            if (string.IsNullOrEmpty(fullMenuPath)) return null;
            foreach (var id in new[] { "Main Menu/" + fullMenuPath, fullMenuPath })
            {
                try
                {
                    var binding = ShortcutManager.instance.GetShortcutBinding(id);
                    var text = binding.ToString();
                    if (!string.IsNullOrEmpty(text)) return text;
                }
                catch (Exception)
                {
                    // Some menu entries are not registered as shortcuts.
                }
            }

            return null;
        }

        private static readonly Dictionary<string, string> KnownShortcutMenuPaths = new(StringComparer.Ordinal)
        {
            ["Cut"] = "Edit/Cut",
            ["Copy"] = "Edit/Copy",
            ["Paste"] = "Edit/Paste",
            ["Paste As Child"] = "Edit/Paste As Child",
            ["Duplicate"] = "Edit/Duplicate",
            ["Select Children"] = "Edit/Select Children",
            ["Select All"] = "Edit/Select All",
            ["Deselect All"] = "Edit/Deselect All",
            ["Invert Selection"] = "Edit/Invert Selection",
            ["Select Prefab Root"] = "Edit/Select Prefab Root",
            ["Frame Selected"] = "Edit/Frame Selected",
            ["Lock View to Selected"] = "Edit/Lock View to Selected",
            ["Find"] = "Edit/Find",
            ["Undo"] = "Edit/Undo",
            ["Redo"] = "Edit/Redo",
            ["Create Empty"] = "GameObject/Create Empty"
        };

        private static string? GetShortcutForLabel(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            if (label == "Rename") return "F2";
            if (label == "Delete") return "Delete";
            return KnownShortcutMenuPaths.TryGetValue(label, out var path) ? GetShortcutText(path) : null;
        }

        private static string? GetShortcutForItem(string label, string? methodName)
        {
            if (!string.IsNullOrEmpty(methodName))
            {
                if (methodName == "CutGO") return GetShortcutText("Edit/Cut");
                if (methodName == "CopyGO") return GetShortcutText("Edit/Copy");
                if (methodName == "PasteGOAsChild") return GetShortcutText("Edit/Paste As Child");
                if (methodName == "PasteGO") return GetShortcutText("Edit/Paste");
                if (methodName == "DuplicateGO") return GetShortcutText("Edit/Duplicate");
                if (methodName == "DeleteGO") return "Delete";
                if (methodName == "RenameGO") return "F2";
                if (methodName == "SelectChildren") return GetShortcutText("Edit/Select Children");
            }

            return GetShortcutForLabel(label);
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
                    entry.Shortcut = leaf.Shortcut;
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
