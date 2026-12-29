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
    ///     UI Toolkit dropdown for assigning or removing asset marker colors on the current Project selection.
    ///     Marker colors are stored by <see cref="ProjectAssetMarkerStore" /> and rendered by the rewritten Project
    ///     Browser.
    /// </summary>
    internal sealed class AssetMarkerPopup : EditorWindow
    {
        private const string TemplateGuid = "6ad36b268663469ea7c2bc736e8b0af7";
        private const float PopupWidth = 256f;
        private const float PopupHeight = 184f;

        private static readonly Color[] Palette =
        {
            new Color32(0xE0, 0x6C, 0x75, 0xFF), new Color32(0xE5, 0x8B, 0x6B, 0xFF),
            new Color32(0xE5, 0xA8, 0x5C, 0xFF), new Color32(0xE5, 0xC0, 0x7B, 0xFF),
            new Color32(0xC7, 0xC9, 0x7A, 0xFF), new Color32(0x98, 0xC3, 0x79, 0xFF),
            new Color32(0x56, 0xB6, 0xA5, 0xFF), new Color32(0x56, 0xB6, 0xC2, 0xFF),
            new Color32(0x61, 0xAF, 0xEF, 0xFF), new Color32(0x4C, 0x8D, 0xFF, 0xFF),
            new Color32(0x7C, 0x83, 0xFF, 0xFF), new Color32(0xB5, 0x7E, 0xDC, 0xFF),
            new Color32(0xC6, 0x78, 0xDD, 0xFF), new Color32(0xE0, 0x6A, 0xA6, 0xFF),
            new Color32(0xAB, 0xB2, 0xBF, 0xFF), new Color32(0xF2, 0xF4, 0xF8, 0xFF)
        };

        private static AssetMarkerPopup? _active;
        private static readonly Type? ColorPickerType = ReflectionUtils.FindType("UnityEditor.ColorPicker");
        private readonly List<string> _selectedGuids = new();
        private readonly List<(Button Button, Color Color)> _swatches = new();
        private VisualElement? _root;
        private VisualElement? _customPreview;
        private TextField? _customHex;
        private Color _customPreviewColor;
        private Button? _applyCustomButton;
        private Button? _removeButton;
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

            var window = CreateInstance<AssetMarkerPopup>();
            window.titleContent = GUIContent.none;
            window.hideFlags = HideFlags.DontSave;
            window.wantsMouseMove = true;
            template.CloneTree(window.rootVisualElement);
            window.Build(window.rootVisualElement.Q<VisualElement>("markerPopup") ?? window.rootVisualElement);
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
                    Utils.LogWarning(nameof(AssetMarkerPopup), "Failed to show asset marker dropdown window.");
                    if (_active == window) _active = null;
                    DestroyImmediate(window);
                }
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(AssetMarkerPopup),
                    "Failed to show asset marker dropdown window: " + (exception.InnerException ?? exception).Message);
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
                    UpdateHelper.Bind("label.asset_marker.hint", (text, _) => selectionLabel.text = text,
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

            var currentColor = default(Color);
            var hasCurrentColor = false;
            var hasMarker = false;
            foreach (var guid in _selectedGuids)
            {
                if (!ProjectAssetMarkerStore.TryGetColor(guid, out var color)) continue;
                hasMarker = true;
                if (hasCurrentColor) continue;
                currentColor = color;
                hasCurrentColor = true;
            }

            var swatchesRoot = popup.Q<VisualElement>("swatches");
            if (swatchesRoot != null)
            {
                swatchesRoot.Clear();
                _swatches.Clear();
                foreach (var color in Palette)
                {
                    var capturedColor = color;
                    var button = new Button(() => ApplyColor(capturedColor));
                    button.AddToClassList("utkp-marker-swatch");
                    button.style.backgroundColor = capturedColor;
                    if (hasCurrentColor && SameColor(currentColor, capturedColor))
                        button.AddToClassList("utkp-marker-swatch--current");
                    swatchesRoot.Add(button);
                    _swatches.Add((button, capturedColor));
                }

                swatchesRoot.SetEnabled(_selectedGuids.Count > 0);
            }

            _customPreviewColor = hasCurrentColor
                ? new Color(currentColor.r, currentColor.g, currentColor.b, 1f)
                : new Color32(0x61, 0xAF, 0xEF, 0xFF);
            _customPreview = popup.Q<VisualElement>("customPreview");
            if (_customPreview != null)
            {
                _customPreview.style.backgroundColor = _customPreviewColor;
                _customPreview.pickingMode = PickingMode.Position;
                _customPreview.SetEnabled(_selectedGuids.Count > 0);
                _customPreview.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();
                    OpenColorPicker();
                });
                UpdateHelper.Bind("label.asset_marker.custom_tooltip",
                    (text, _) => _customPreview.tooltip = text, _customPreview);
            }

            _customHex = popup.Q<TextField>("customHex");
            if (_customHex != null)
            {
                _customHex.SetValueWithoutNotify(ToHex(_customPreviewColor));
                _customHex.SetEnabled(_selectedGuids.Count > 0);
                _customHex.RegisterValueChangedCallback(evt => OnHexChanged(evt.newValue));
            }

            _applyCustomButton = popup.Q<Button>("applyCustomButton");
            if (_applyCustomButton != null)
            {
                _applyCustomButton.SetEnabled(_selectedGuids.Count > 0);
                _applyCustomButton.clicked += ApplyCustomColor;
            }

            _removeButton = popup.Q<Button>("removeButton");
            if (_removeButton != null)
            {
                _removeButton.SetEnabled(_selectedGuids.Count > 0 && hasMarker);
                _removeButton.clicked += RemoveMarkers;
            }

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
            _root.Query<Button>(className: "utkp-marker-swatch").ToList()
                .ForEach(button => button.focusable = false);
        }

        private void ApplyColor(Color color)
        {
            if (_closing || _selectedGuids.Count == 0) return;
            color.a = 1f;
            ProjectAssetMarkerStore.SetColors(_selectedGuids, color);
            ClosePopup();
            ProjectBrowserRewriteView.RefreshAll();
        }

        private void OnHexChanged(string text)
        {
            if (_customHex == null) return;
            if (!TryParseHex(text, out var color))
            {
                _customHex.AddToClassList("utkp-marker-input--invalid");
                return;
            }

            _customHex.RemoveFromClassList("utkp-marker-input--invalid");
            _customPreviewColor = color;
            if (_customPreview != null) _customPreview.style.backgroundColor = color;
        }

        private void ApplyCustomColor()
        {
            if (_closing || _selectedGuids.Count == 0) return;
            if (_customHex == null || !TryParseHex(_customHex.value, out var color))
            {
                _customHex?.AddToClassList("utkp-marker-input--invalid");
                return;
            }

            ApplyColor(color);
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

        private void RemoveMarkers()
        {
            if (_closing || _selectedGuids.Count == 0) return;
            ProjectAssetMarkerStore.Remove(_selectedGuids);
            ClosePopup();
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
            if (_closing || _selectedGuids.Count == 0 || ColorPickerType == null) return;
            _colorPickerOpen = true;
            _colorPickerOpenedByUs = true;
            EditorApplication.update -= OnColorPickerUpdate;
            EditorApplication.update += OnColorPickerUpdate;
            var initial = new Color(_customPreviewColor.r, _customPreviewColor.g, _customPreviewColor.b, 1f);
            Action<Color> callback = OnColorPickerChanged;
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

        private void OnColorPickerChanged(Color color)
        {
            if (_closing) return;
            _customPreviewColor = new Color(color.r, color.g, color.b, 1f);
            if (_customPreview != null) _customPreview.style.backgroundColor = _customPreviewColor;
            if (_customHex != null)
            {
                _customHex.SetValueWithoutNotify(ToHex(_customPreviewColor));
                _customHex.RemoveFromClassList("utkp-marker-input--invalid");
            }

            _root?.MarkDirtyRepaint();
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

        private static bool SameColor(Color left, Color right)
        {
            return Mathf.Abs(left.r - right.r) < 0.01f &&
                   Mathf.Abs(left.g - right.g) < 0.01f &&
                   Mathf.Abs(left.b - right.b) < 0.01f;
        }
    }
}
