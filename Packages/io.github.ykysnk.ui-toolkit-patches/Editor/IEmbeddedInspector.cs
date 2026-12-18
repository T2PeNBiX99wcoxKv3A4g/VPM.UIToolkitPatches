using UnityEngine.UIElements;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Implemented by a UI Toolkit editor that can supply a view for another inspector to host, such as Unity's
    ///     Animator state machine inspector, without the standalone inspector chrome.
    /// </summary>
    public interface IEmbeddedInspector
    {
        VisualElement? CreateEmbeddedInspectorGUI();
    }
}
