using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Standalone UI Toolkit dropdown window used by the Prefab Overrides views. It is a separate editor window so
    ///     the menu can extend outside the narrow Prefab Overrides popup, while keeping the same UI Toolkit styling.
    /// </summary>
    internal sealed class PrefabOverridesMenuWindow : EditorWindow
    {
        private const string StyleSheetPath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/Styles/PrefabOverrides.uss";
        private const string WindowTemplatePath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/UXML/PrefabOverridesMenuWindow.uxml";
        private const string ItemTemplatePath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/UXML/PrefabOverridesMenuItem.uxml";
        private const string SeparatorTemplatePath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/UXML/PrefabOverridesMenuSeparator.uxml";
        private const float ItemHeight = 24f;
        private const float SeparatorHeight = 7f;
        private const float WindowPadding = 4f;
        private const float BorderWidth = 1f;
        private const float MinWidth = 160f;
        private const float MaxWidth = 560f;

        internal readonly struct Item
        {
            internal readonly string Label;
            internal readonly bool Enabled;
            internal readonly bool Separator;
            internal readonly Action? Action;

            internal Item(string label, bool enabled, bool separator, Action? action)
            {
                Label = label;
                Enabled = enabled;
                Separator = separator;
                Action = action;
            }
        }

        private static PrefabOverridesMenuWindow? _active;
        private static StyleSheet? _styleSheet;
        private static VisualTreeAsset? _windowTemplate;
        private static VisualTreeAsset? _itemTemplate;
        private static VisualTreeAsset? _separatorTemplate;
        private static bool _assetWarningLogged;

        private readonly List<Item> _rowItems = new();
        private readonly List<VisualElement> _rows = new();
        private VisualElement? _root;
        private int _selectedRow = -1;
        private bool _closing;

        internal static bool Show(Rect screenRect, IReadOnlyList<Item> items)
        {
            if (items == null || items.Count == 0) return false;
            CloseActive();

            var size = CalculateSize(items);
            if (size.x <= 0f || size.y <= 0f) return false;

            var method = GetShowAsDropDownMethod();
            var locationType = ReflectionUtils.FindType(PrefabOverridesReflection.PopupLocationTypeName);
            var showModeType = ReflectionUtils.FindType("UnityEditor.ShowMode");
            if (method == null || locationType == null || showModeType == null) return false;
            if (!EnsureTemplates()) return false;

            var window = CreateInstance<PrefabOverridesMenuWindow>();
            window.titleContent = GUIContent.none;
            window.hideFlags = HideFlags.DontSave;
            window.wantsMouseMove = true;
            window.Build(items);
            _active = window;

            try
            {
                var locations = Array.CreateInstance(locationType, 4);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignLeft"), 0);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignRight"), 1);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignLeft"), 2);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignRight"), 3);
                var mode = Enum.Parse(showModeType, "PopupMenu");
                method.Invoke(window, new object[] { screenRect, size, locations, mode, true });
                return true;
            }
            catch (Exception e)
            {
                Utils.LogWarning(nameof(PrefabOverridesMenuWindow),
                    $"Failed to show UI Toolkit dropdown window: {e.InnerException?.Message ?? e.Message}");
                if (_active == window) _active = null;
                DestroyImmediate(window);
                return false;
            }
        }

        private static void CloseActive()
        {
            var active = _active;
            if (active == null) return;
            active.CloseMenu();
        }

        private static Vector2 CalculateSize(IReadOnlyList<Item> items)
        {
            var width = MinWidth;
            var height = WindowPadding * 2f + BorderWidth * 2f;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                height += item.Separator ? SeparatorHeight : ItemHeight;
                if (item.Separator) continue;
                var textWidth = 0f;
                try
                {
                    textWidth = EditorStyles.label.CalcSize(new GUIContent(item.Label ?? string.Empty)).x;
                }
                catch (Exception)
                {
                    textWidth = (item.Label?.Length ?? 0) * 7f;
                }

                if (textWidth <= 0f) textWidth = (item.Label?.Length ?? 0) * 7f;
                width = Mathf.Max(width, textWidth + 16f + WindowPadding * 2f + BorderWidth * 2f + 4f);
            }

            return new Vector2(Mathf.Ceil(Mathf.Min(width, MaxWidth)), Mathf.Ceil(height));
        }

        private static MethodInfo? GetShowAsDropDownMethod()
        {
            foreach (var method in typeof(EditorWindow).GetMethods(
                         BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (method.Name != "ShowAsDropDown") continue;
                var parameters = method.GetParameters();
                if (parameters.Length == 5) return method;
            }

            return null;
        }

        private void Build(IReadOnlyList<Item> items)
        {
            var root = rootVisualElement;
            _root = root;
            _windowTemplate!.CloneTree(root);
            var menuRoot = root.Q<VisualElement>("menu-root") ?? root;
            if (!EditorGUIUtility.isProSkin) menuRoot.AddToClassList("uitk-patches-prefab-menu-window--light");
            menuRoot.AddToClassList("uitk-patches-prefab-menu-window--entering");
            ApplyStyleSheet(root);
            root.focusable = true;
            root.RegisterCallback<KeyDownEvent>(OnKeyDown);

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Separator)
                {
                    _separatorTemplate!.CloneTree(menuRoot);
                    continue;
                }

                _itemTemplate!.CloneTree(menuRoot);
                if (menuRoot.childCount == 0) continue;
                var row = menuRoot[menuRoot.childCount - 1];
                var label = row.Q<Label>("label");
                if (label != null) label.text = item.Label ?? string.Empty;
                if (!item.Enabled) row.AddToClassList("uitk-patches-prefab-menu-window__item--disabled");

                var rowIndex = _rows.Count;
                _rows.Add(row);
                _rowItems.Add(item);
                if (item.Enabled)
                {
                    row.RegisterCallback<PointerEnterEvent>(_ => SetSelectedRow(rowIndex));
                    row.RegisterCallback<PointerLeaveEvent>(_ =>
                    {
                        if (_selectedRow == rowIndex) SetSelectedRow(-1);
                    });
                    row.RegisterCallback<ClickEvent>(evt =>
                    {
                        evt.StopPropagation();
                        Activate(rowIndex);
                    });
                }
            }

            root.schedule.Execute(() =>
            {
                if (_root != null) _root.Focus();
                menuRoot.RemoveFromClassList("uitk-patches-prefab-menu-window--entering");
            }).StartingIn(16);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            switch (evt.keyCode)
            {
                case KeyCode.Escape:
                    evt.StopPropagation();
                    CloseMenu();
                    break;
                case KeyCode.DownArrow:
                    evt.StopPropagation();
                    MoveSelection(1);
                    break;
                case KeyCode.UpArrow:
                    evt.StopPropagation();
                    MoveSelection(-1);
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    evt.StopPropagation();
                    if (_selectedRow >= 0) Activate(_selectedRow);
                    break;
            }
        }

        private void MoveSelection(int delta)
        {
            if (_rows.Count == 0) return;
            var index = _selectedRow;
            for (var i = 0; i < _rows.Count; i++)
            {
                index += delta;
                if (index < 0) index = _rows.Count - 1;
                else if (index >= _rows.Count) index = 0;
                if (_rowItems[index].Enabled)
                {
                    SetSelectedRow(index);
                    return;
                }
            }
        }

        private void SetSelectedRow(int rowIndex)
        {
            if (_selectedRow == rowIndex) return;
            if (_selectedRow >= 0 && _selectedRow < _rows.Count)
                _rows[_selectedRow].RemoveFromClassList("uitk-patches-prefab-menu-window__item--selected");
            _selectedRow = rowIndex;
            if (_selectedRow >= 0 && _selectedRow < _rows.Count)
                _rows[_selectedRow].AddToClassList("uitk-patches-prefab-menu-window__item--selected");
        }

        private void Activate(int rowIndex)
        {
            if (_closing || rowIndex < 0 || rowIndex >= _rowItems.Count) return;
            var item = _rowItems[rowIndex];
            if (!item.Enabled || item.Action == null) return;
            var action = item.Action;
            CloseMenu();
            try
            {
                action();
            }
            catch (Exception e)
            {
                Utils.LogWarning(nameof(PrefabOverridesMenuWindow),
                    $"Failed to invoke prefab menu item: {e.Message}");
            }
        }

        private void OnLostFocus()
        {
            if (!_closing) CloseMenu();
        }

        private void OnFocus()
        {
            _root?.Focus();
        }

        private void OnDisable()
        {
            if (_active == this) _active = null;
        }

        private void CloseMenu()
        {
            if (_closing) return;
            _closing = true;
            if (_active == this) _active = null;
            Close();
        }

        private static void ApplyStyleSheet(VisualElement root)
        {
            if (_styleSheet == null)
                _styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (_styleSheet == null && !_assetWarningLogged)
            {
                _assetWarningLogged = true;
                Utils.LogWarning(nameof(PrefabOverridesMenuWindow),
                    $"stylesheet not found at {StyleSheetPath}");
            }

            if (_styleSheet != null && !root.styleSheets.Contains(_styleSheet))
                root.styleSheets.Add(_styleSheet);
        }

        private static bool EnsureTemplates()
        {
            if (_windowTemplate == null)
                _windowTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(WindowTemplatePath);
            if (_itemTemplate == null)
                _itemTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(ItemTemplatePath);
            if (_separatorTemplate == null)
                _separatorTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(SeparatorTemplatePath);
            if (_windowTemplate != null && _itemTemplate != null && _separatorTemplate != null) return true;
            if (!_assetWarningLogged)
            {
                _assetWarningLogged = true;
                Utils.LogWarning(nameof(PrefabOverridesMenuWindow),
                    $"UXML templates not found under {WindowTemplatePath}");
            }

            return false;
        }
    }
}
