using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     UI Toolkit dropdown for creating project tags, assigning them to the selected asset or folder, changing tag
    ///     colors, and deleting tags.
    /// </summary>
    internal sealed class ProjectTagPopup : EditorWindow
    {
        private const string TemplateGuid = "dadc32540ac34efb99937476f63ea11f";
        private const float PopupWidth = 320f;
        private const float PopupHeight = 326f;

        private static ProjectTagPopup? _active;
        private static readonly Type? ColorPickerType = ReflectionUtils.FindType("UnityEditor.ColorPicker");
        private readonly List<string> _selectedGuids = new();
        private VisualElement? _root;
        private ScrollView? _tagList;
        private Label? _emptyTagsLabel;
        private VisualElement? _newColorPreview;
        private TextField? _newName;
        private TextField? _newHex;
        private Color _newColor;
        private readonly CancellationTokenSource _lifetimeCts = new();
        private bool _closing;
        private bool _colorPickerOpen;
        private bool _colorPickerOpenedByUs;

        internal static void Show(Rect screenRect)
        {
            CloseActive();
            var locationType = ReflectionUtils.FindType("UnityEditor.PopupLocation");
            var showModeType = ReflectionUtils.FindType("UnityEditor.ShowMode");
            if (locationType == null || showModeType == null) return;
            var template = EditorUiAssets.LoadByGuid<VisualTreeAsset>(TemplateGuid);
            if (template == null) return;

            var window = CreateInstance<ProjectTagPopup>();
            window.titleContent = GUIContent.none;
            window.hideFlags = HideFlags.DontSave;
            window.wantsMouseMove = true;
            template.CloneTree(window.rootVisualElement);
            window.Build(window.rootVisualElement.Q<VisualElement>("tagPopup") ?? window.rootVisualElement);
            _active = window;

            try
            {
                var locations = Array.CreateInstance(locationType, 4);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignLeft"), 0);
                locations.SetValue(Enum.Parse(locationType, "BelowAlignRight"), 1);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignLeft"), 2);
                locations.SetValue(Enum.Parse(locationType, "AboveAlignRight"), 3);
                var mode = Enum.Parse(showModeType, "PopupMenu");
                if (!Reflect.For(window)
                        .Method("ShowAsDropDown", screenRect, new Vector2(PopupWidth, PopupHeight), locations, mode, true)
                        .TryInvoke(out _))
                {
                    Utils.LogWarning(nameof(ProjectTagPopup), "Failed to show project tag dropdown window.");
                    if (_active == window) _active = null;
                    DestroyImmediate(window);
                }
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ProjectTagPopup),
                    "Failed to show project tag dropdown window: " + (exception.InnerException ?? exception).Message);
                if (_active == window) _active = null;
                DestroyImmediate(window);
            }
        }

        private static void CloseActive()
        {
            var active = _active;
            if (active == null) return;
            active.ClosePopup();
        }

        private void Build(VisualElement popup)
        {
            _root = popup;
            popup.UILocalize(false);
            popup.focusable = true;
            popup.RegisterCallback<KeyDownEvent>(OnKeyDown);

            _selectedGuids.Clear();
            var assetGuids = Selection.assetGUIDs ?? Array.Empty<string>();
            foreach (var guid in assetGuids)
            {
                if (string.IsNullOrEmpty(guid)) continue;
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                _selectedGuids.Add(guid);
            }

            var selectionLabel = popup.Q<Label>("selectionLabel");
            if (selectionLabel != null)
            {
                if (_selectedGuids.Count == 0)
                {
                    UpdateHelper.Bind("label.project_tag.hint", (text, _) => selectionLabel.text = text,
                        selectionLabel);
                }
                else if (_selectedGuids.Count == 1)
                {
                    var path = AssetDatabase.GUIDToAssetPath(_selectedGuids[0]);
                    var name = System.IO.Path.GetFileName(path);
                    var arg = string.IsNullOrEmpty(name) ? path : name;
                    UpdateHelper.Bind("label.asset_marker.selection.one", (text, _) =>
                    {
                        try
                        {
                            selectionLabel.text = string.Format(text, arg);
                        }
                        catch (FormatException)
                        {
                            selectionLabel.text = text;
                        }
                    }, selectionLabel);
                }
                else
                {
                    var count = _selectedGuids.Count;
                    UpdateHelper.Bind("label.asset_marker.selection.many", (text, _) =>
                    {
                        try
                        {
                            selectionLabel.text = string.Format(text, count);
                        }
                        catch (FormatException)
                        {
                            selectionLabel.text = text;
                        }
                    }, selectionLabel);
                }
            }

            _tagList = popup.Q<ScrollView>("tagList");
            _emptyTagsLabel = popup.Q<Label>("emptyTagsLabel");

            _newColor = new Color32(0x61, 0xAF, 0xEF, 0xFF);
            _newColorPreview = popup.Q<VisualElement>("newTagColorPreview");
            if (_newColorPreview != null)
            {
                _newColorPreview.style.backgroundColor = _newColor;
                _newColorPreview.pickingMode = PickingMode.Position;
                _newColorPreview.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();
                    OpenColorPicker();
                });
                UpdateHelper.Bind("label.project_tag.color_tooltip",
                    (text, _) => _newColorPreview.tooltip = text, _newColorPreview);
            }

            _newName = popup.Q<TextField>("newTagName");
            if (_newName != null)
            {
                _newName.RegisterValueChangedCallback(_ => _newName.RemoveFromClassList("utkp-tag-name-invalid"));
            }

            _newHex = popup.Q<TextField>("newTagColorHex");
            if (_newHex != null)
            {
                _newHex.SetValueWithoutNotify(ToHex(_newColor));
                _newHex.RegisterValueChangedCallback(evt => OnHexChanged(evt.newValue));
            }

            var addButton = popup.Q<Button>("addTagButton");
            if (addButton != null) addButton.clicked += AddNewTag;
            BuildTagRows();

            FocusRootAsync().Forget();
        }

        private async UniTaskVoid FocusRootAsync()
        {
            try
            {
                await UniTask.Yield(PlayerLoopTiming.Update, _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_closing || _root == null || _root.panel == null) return;
            _root.Focus();
        }

        private void BuildTagRows()
        {
            if (_tagList == null) return;
            _tagList.Clear();
            var tags = ProjectTagStore.GetTags();
            var hasTags = tags.Count > 0;
            if (_emptyTagsLabel != null)
                _emptyTagsLabel.EnableInClassList("utkp-tag-hidden", hasTags);
            if (_tagList != null)
                _tagList.EnableInClassList("utkp-tag-hidden", !hasTags);

            foreach (var tag in tags)
            {
                var capturedTag = tag;
                var allAssigned = false;
                if (_selectedGuids.Count > 0)
                {
                    allAssigned = _selectedGuids.All(guid => ProjectTagStore.IsAssigned(guid, capturedTag.Id));
                }

                var row = new VisualElement { tooltip = capturedTag.Name };
                row.AddToClassList("utkp-tag-row");
                row.EnableInClassList("utkp-tag-row--assigned", allAssigned);

                var swatch = new VisualElement { pickingMode = PickingMode.Ignore };
                swatch.AddToClassList("utkp-tag-row-swatch");
                swatch.style.backgroundColor = capturedTag.Color;
                row.Add(swatch);

                var name = new Label(capturedTag.Name) { pickingMode = PickingMode.Ignore };
                name.AddToClassList("utkp-tag-row-name");
                row.Add(name);

                var check = new Label(allAssigned ? "\u2713" : string.Empty) { pickingMode = PickingMode.Ignore };
                check.AddToClassList("utkp-tag-row-check");
                row.Add(check);

                var delete = new Button(() => DeleteTag(capturedTag.Id))
                {
                    text = "\u00D7"
                };
                delete.AddToClassList("utkp-tag-row-delete");
                UpdateHelper.Bind("label.project_tag.delete_tooltip",
                    (text, _) => delete.tooltip = text, delete);
                delete.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
                row.Add(delete);

                row.RegisterCallback<ClickEvent>(_ => ToggleTagAssignment(capturedTag.Id));
                _tagList.Add(row);
            }
        }

        private void ToggleTagAssignment(string tagId)
        {
            if (_selectedGuids.Count == 0) return;
            var allAssigned = _selectedGuids.All(guid => ProjectTagStore.IsAssigned(guid, tagId));
            var assign = !allAssigned;
            foreach (var guid in _selectedGuids)
                ProjectTagStore.SetAssigned(guid, tagId, assign);
            BuildTagRows();
            ProjectBrowserRewriteView.RefreshAll();
        }

        private void DeleteTag(string tagId)
        {
            if (!ProjectTagStore.DeleteTag(tagId)) return;
            BuildTagRows();
            ProjectBrowserRewriteView.RefreshAll();
        }

        private void OnHexChanged(string text)
        {
            if (_newHex == null) return;
            if (!TryParseHex(text, out var color))
            {
                _newHex.AddToClassList("utkp-tag-hex-invalid");
                return;
            }

            _newHex.RemoveFromClassList("utkp-tag-hex-invalid");
            _newColor = color;
            if (_newColorPreview != null) _newColorPreview.style.backgroundColor = color;
        }

        private void OnColorPicked(Color color)
        {
            if (_closing) return;
            color.a = 1f;
            _newColor = color;
            if (_newColorPreview != null) _newColorPreview.style.backgroundColor = color;
            if (_newHex != null)
            {
                _newHex.SetValueWithoutNotify(ToHex(color));
                _newHex.RemoveFromClassList("utkp-tag-hex-invalid");
            }

            _root?.MarkDirtyRepaint();
        }

        private void AddNewTag()
        {
            if (_closing) return;
            var invalid = false;
            if (_newName == null || string.IsNullOrWhiteSpace(_newName.value))
            {
                _newName?.AddToClassList("utkp-tag-name-invalid");
                invalid = true;
            }

            if (_newHex == null || !TryParseHex(_newHex.value, out var color))
            {
                _newHex?.AddToClassList("utkp-tag-hex-invalid");
                return;
            }

            if (invalid) return;
            var added = ProjectTagStore.AddTag(_newName!.value, color);
            if (added == null)
            {
                _newName!.AddToClassList("utkp-tag-name-invalid");
                return;
            }

            _newName.SetValueWithoutNotify(string.Empty);
            _newName.RemoveFromClassList("utkp-tag-name-invalid");
            BuildTagRows();
            ProjectBrowserRewriteView.RefreshAll();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Escape) return;
            evt.StopPropagation();
            ClosePopup();
        }

        private void OpenColorPicker()
        {
            if (_closing || ColorPickerType == null) return;
            _colorPickerOpen = true;
            _colorPickerOpenedByUs = true;
            EditorApplication.update -= OnColorPickerUpdate;
            EditorApplication.update += OnColorPickerUpdate;
            var initial = new Color(_newColor.r, _newColor.g, _newColor.b, 1f);
            Action<Color> callback = OnColorPicked;
            try
            {
                if (Reflect.For(ColorPickerType).Method("Show", callback, initial, false, false).TryInvoke(out _))
                    return;
            }
            catch (Exception)
            {
                // Fall back to the hex field only if the editor color picker is unavailable.
            }

            _colorPickerOpen = false;
            _colorPickerOpenedByUs = false;
            EditorApplication.update -= OnColorPickerUpdate;
        }

        private void OnColorPickerUpdate()
        {
            if (_closing)
            {
                EditorApplication.update -= OnColorPickerUpdate;
                return;
            }

            if (!_colorPickerOpen)
            {
                EditorApplication.update -= OnColorPickerUpdate;
                return;
            }

            if (IsColorPickerVisible()) return;

            _colorPickerOpen = false;
            _colorPickerOpenedByUs = false;
            EditorApplication.update -= OnColorPickerUpdate;
            if (!ReferenceEquals(EditorWindow.focusedWindow, this)) ClosePopup();
        }

        private static bool IsColorPickerVisible()
        {
            if (ColorPickerType == null) return false;
            try
            {
                foreach (var obj in Resources.FindObjectsOfTypeAll(ColorPickerType))
                {
                    if (obj is EditorWindow window && window.titleContent.text != ColorPickerType.FullName)
                        return true;
                }
            }
            catch (Exception)
            {
                // Ignore transient editor window lookup failures.
            }

            return false;
        }

        private void CloseColorPickerIfOwned()
        {
            if (!_colorPickerOpenedByUs) return;
            _colorPickerOpenedByUs = false;
            if (ColorPickerType == null) return;
            try
            {
                foreach (var obj in Resources.FindObjectsOfTypeAll(ColorPickerType))
                {
                    if (obj is EditorWindow window && window.titleContent.text != ColorPickerType.FullName)
                        window.Close();
                }
            }
            catch (Exception)
            {
                // The color picker may already be closed.
            }
        }

        private void OnLostFocus()
        {
            if (_closing) return;
            if (_colorPickerOpen && IsColorPickerVisible()) return;
            ClosePopup();
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnColorPickerUpdate;
            _colorPickerOpen = false;
            if (_active == this) _active = null;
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

        private void ClosePopup()
        {
            if (_closing) return;
            _closing = true;
            _colorPickerOpen = false;
            EditorApplication.update -= OnColorPickerUpdate;
            CloseColorPickerIfOwned();
            if (_active == this) _active = null;
            Close();
        }

        private static string ToHex(Color color) => "#" + ColorUtility.ToHtmlStringRGB(color);

        private static bool TryParseHex(string text, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var value = text.Trim();
            if (value.StartsWith("#", StringComparison.Ordinal)) value = value.Substring(1);
            if (value.Length != 6) return false;
            return ColorUtility.TryParseHtmlString("#" + value, out color);
        }
    }
}
