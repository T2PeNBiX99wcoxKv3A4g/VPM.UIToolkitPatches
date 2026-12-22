using System;
using System.Collections.Generic;
using System.Reflection;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    internal sealed class UnusedOverridesViewRegistry
    {
        private static readonly Dictionary<PopupWindowContent, UnusedOverridesView> Views = new();

        internal static bool TryGet(PopupWindowContent content, out UnusedOverridesView view) =>
            Views.TryGetValue(content, out view!);

        internal static void Add(PopupWindowContent content, UnusedOverridesView view) => Views[content] = view;

        internal static UnusedOverridesView? Remove(PopupWindowContent content)
        {
            if (!Views.TryGetValue(content, out var view)) return null;
            Views.Remove(content);
            return view;
        }
    }

    /// <summary>
    ///     UI Toolkit view of Unity's unused overrides popup. It mirrors the native header, override summary lines,
    ///     log hint and Remove action.
    /// </summary>
    internal sealed class UnusedOverridesView : IDisposable
    {
        private const string StyleSheetPath =
            "Packages/io.github.ykysnk.ui-toolkit-patches/Editor/Styles/PrefabOverrides.uss";
        private const string UnusedStylesTypeName = "UnityEditor.UnusedOverridesViewPopup+Styles";

        private static StyleSheet? _styleSheet;
        private static bool _styleWarningLogged;

        private readonly PopupWindowContent _content;
        private VisualElement? _root;
        private bool _disposed;

        private UnusedOverridesView(PopupWindowContent content)
        {
            _content = content;
        }

        internal static void Show(PopupWindowContent content)
        {
            if (UnusedOverridesViewRegistry.TryGet(content, out var existing))
            {
                existing.EnsureView();
                return;
            }

            var view = new UnusedOverridesView(content);
            UnusedOverridesViewRegistry.Add(content, view);
            view.EnsureView();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_root != null)
            {
                _root.RemoveFromHierarchy();
                _root = null;
            }
        }

        private void EnsureView()
        {
            if (_root != null) return;
            var window = _content.editorWindow;
            if (window == null)
                throw new InvalidOperationException("The unused overrides popup window is not available.");

            _root = new VisualElement { name = "uitk-patches-unused-overrides" };
            _root.AddToClassList("uitk-patches-unused-overrides");
            _root.style.position = Position.Absolute;
            _root.style.left = 0f;
            _root.style.top = 0f;
            _root.style.right = 0f;
            _root.style.bottom = 0f;
            _root.style.backgroundColor = EditorGUIUtility.isProSkin
                ? new Color(0.2196f, 0.2196f, 0.2196f, 1f)
                : new Color(0.7608f, 0.7608f, 0.7608f, 1f);
            ApplyStyles(_root);

            var nativeStylesType = ReflectionUtils.FindType(UnusedStylesTypeName);
            var removeContent = PrefabOverridesReflection.StyleContent(nativeStylesType, "buttonContent", "Remove");
            var logHintContent = PrefabOverridesReflection.StyleContent(nativeStylesType, "editorLogHint",
                "Details will be written to the Editor log.");

            var headerText = PrefabOverridesReflection.Field<string>(_content, "m_HeaderText");
            var header = new VisualElement { name = "uitk-patches-unused-overrides-header" };
            header.AddToClassList("uitk-patches-unused-overrides__header");
            var title = new Label(headerText ?? string.Empty);
            title.AddToClassList("uitk-patches-unused-overrides__title");
            header.Add(title);

            var removeButton = new Button(RemoveUnusedOverrides)
            {
                text = removeContent.text ?? "Remove"
            };
            removeButton.tooltip = removeContent.tooltip ?? string.Empty;
            removeButton.AddToClassList("uitk-patches-unused-overrides__remove-button");
            header.Add(removeButton);
            _root.Add(header);

            var body = new VisualElement { name = "uitk-patches-unused-overrides-body" };
            body.AddToClassList("uitk-patches-unused-overrides__body");
            _root.Add(body);

            if (Reflect.For(_content).Field("m_OverridesContent")
                    .TryGet<List<GUIContent>>(out var overridesContent) &&
                overridesContent != null)
            {
                foreach (var entry in overridesContent)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.text)) continue;
                    var line = new Label(entry.text);
                    line.AddToClassList("uitk-patches-unused-overrides__line");
                    body.Add(line);
                }
            }

            var remaining = PrefabOverridesReflection.Field<GUIContent>(_content, "m_RemainingOverridesInfo");
            if (remaining != null && !string.IsNullOrEmpty(remaining.text))
            {
                var remainingLabel = new Label(remaining.text);
                remainingLabel.AddToClassList("uitk-patches-unused-overrides__remaining");
                body.Add(remainingLabel);
            }

            var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
            spacer.AddToClassList("uitk-patches-unused-overrides__spacer");
            body.Add(spacer);

            var hint = new Label(logHintContent.text ?? "Details will be written to the Editor log.");
            hint.AddToClassList("uitk-patches-unused-overrides__hint");
            body.Add(hint);

            _root.Add(PrefabOverridesReflection.CreatePopupBorder());
            window.rootVisualElement.Add(_root);
        }

        private void RemoveUnusedOverrides()
        {
            if (_disposed) return;
            var instanceOverridesInfos =
                PrefabOverridesReflection.Field<object>(_content, "m_InstanceOverridesInfos");
            if (instanceOverridesInfos != null)
            {
                var removeMethod = FindRemoveUnusedOverridesMethod();
                removeMethod?.Invoke(null, new[] { instanceOverridesInfos });
            }

            var window = _content.editorWindow;
            if (window != null) window.Close();

            var owner = PrefabOverridesReflection.Field<object>(_content, "m_Owner");
            if (owner != null)
                Reflect.For(owner).Method("RefreshStatus", true).TryInvoke(out _);
        }

        private static MethodInfo? FindRemoveUnusedOverridesMethod()
        {
            foreach (var method in typeof(PrefabUtility).GetMethods(
                         BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (method.Name != "RemovePrefabInstanceUnusedOverrides") continue;
                var parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType.IsArray)
                    return method;
            }

            return null;
        }

        private static void ApplyStyles(VisualElement root)
        {
            if (_styleSheet == null && !_styleWarningLogged)
            {
                _styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (_styleSheet == null)
                {
                    _styleWarningLogged = true;
                    Utils.LogWarning(nameof(UnusedOverridesView), $"stylesheet not found at {StyleSheetPath}");
                }
            }

            if (_styleSheet != null) root.styleSheets.Add(_styleSheet);
        }
    }
}
