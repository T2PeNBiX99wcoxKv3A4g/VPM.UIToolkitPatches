using System;
using System.Collections.Generic;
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
        private const string UxmlGuid = "c1136504ff6344a4a2773ac63df1b25e";
        private const string UnusedStylesTypeName = "UnityEditor.UnusedOverridesViewPopup+Styles";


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

            var template = EditorUiAssets.LoadByGuid<VisualTreeAsset>(UxmlGuid);
            if (template == null)
            {
                Utils.LogWarning(nameof(UnusedOverridesView), $"UXML not found for GUID {UxmlGuid}");
                return;
            }

            _root = template.CloneTree();
            _root.name = "uitk-patches-unused-overrides";
            _root.AddToClassList("uitk-patches-unused-overrides");
            if (!EditorGUIUtility.isProSkin) _root.AddToClassList("uitk-patches-unused-overrides--light");

            var nativeStylesType = ReflectionUtils.FindType(UnusedStylesTypeName);
            var removeContent = PrefabOverridesReflection.StyleContent(nativeStylesType, "buttonContent", "Remove");
            var logHintContent = PrefabOverridesReflection.StyleContent(nativeStylesType, "editorLogHint",
                "Details will be written to the Editor log.");

            var headerText = PrefabOverridesReflection.Field<string>(_content, "m_HeaderText");
            var header = _root.Q<VisualElement>("header")!;
            var title = _root.Q<Label>("title")!;
            title.text = headerText ?? string.Empty;
            var removeButton = _root.Q<Button>("removeButton")!;
            removeButton.text = removeContent.text ?? "Remove";
            removeButton.tooltip = removeContent.tooltip ?? string.Empty;
            removeButton.clicked += RemoveUnusedOverrides;
            var body = _root.Q<VisualElement>("body")!;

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
            PrefabOverridesReflection.PlayEnterTransition(header);
            PrefabOverridesReflection.PlayEnterTransition(body);
        }

        private void RemoveUnusedOverrides()
        {
            if (_disposed) return;
            var instanceOverridesInfos =
                PrefabOverridesReflection.Field<object>(_content, "m_InstanceOverridesInfos");
            if (instanceOverridesInfos != null)
            {
                Reflect.For(typeof(PrefabUtility))
                    .Method("RemovePrefabInstanceUnusedOverrides", instanceOverridesInfos)
                    .TryInvoke(out _);
            }

            var window = _content.editorWindow;
            if (window != null) window.Close();

            var owner = PrefabOverridesReflection.Field<object>(_content, "m_Owner");
            if (owner != null)
                Reflect.For(owner).Method("RefreshStatus", true).TryInvoke(out _);
        }

    }
}
