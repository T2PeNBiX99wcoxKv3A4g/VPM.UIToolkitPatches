using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.Editor;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Replaces Unity's native <see cref="EditorUtility" /> message dialogs with the blocking custom UI Toolkit dialog
    ///     from VPM.Utils. The public two-button and three-button entry points are patched, so their validation and
    ///     all overloads that route through them keep working; the opt-out overload still receives the same 0/1/2
    ///     button result through <see cref="EditorUtility.DisplayDialogComplex" />.
    /// </summary>
    internal sealed class EditorUtilityPatches : Patch<EditorUtilityPatches>
    {
        private static bool _fallbackLogged;

        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.editor-utility-dialogs";
        public override string DisplayName => "UI Toolkit Patches / Native Unity dialogs";
        public override bool Enabled => UiToolkitPatchesPreferences.OverrideNativeDialogs;

        protected override void Execute(Harmony harmony)
        {
        }

        private static void WarnFallback(Exception exception)
        {
            if (_fallbackLogged) return;
            _fallbackLogged = true;
            Utils.LogWarning(nameof(EditorUtilityPatches),
                $"Falling back to Unity's native dialog: {exception.Message}");
        }

        [UsedImplicitly]
        private sealed class DisplayDialog : PatchMethod<DisplayDialog>
        {
            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                try
                {
                    return ReflectionWrapper.GetMethod(typeof(EditorUtility),
                        nameof(EditorUtility.DisplayDialog), typeof(string), typeof(string), typeof(string),
                        typeof(string));
                }
                catch (Exception)
                {
                    return null;
                }
            }

            public override string QualifiedName => $"{EditorUtilityPatches.Instance.QualifiedName}.display-dialog";
            public override MethodInfo? TargetMethod => Target;

            [UsedImplicitly]
            private static bool Prefix(string __0, string __1, string __2, string __3, ref bool __result)
            {
                if (!UiToolkitPatchesPreferences.OverrideNativeDialogs) return true;

                var title = __0;
                var message = __1;
                var ok = __2;
                var cancel = __3;

                // Leave invalid calls to Unity so their exact ArgumentExceptions are preserved.
                if (string.IsNullOrEmpty(ok) && string.IsNullOrEmpty(cancel)) return true;
                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(message)) return true;

                try
                {
                    var buttons = new List<DialogButton>(2);
                    var results = new List<bool>(2);
                    if (!string.IsNullOrEmpty(cancel))
                    {
                        buttons.Add(DialogButton.Cancel(cancel));
                        results.Add(false);
                    }

                    if (!string.IsNullOrEmpty(ok))
                    {
                        buttons.Add(DialogButton.Primary(ok));
                        results.Add(true);
                    }

                    var choice = EditorUtils.DisplayModalDialog(title, message, buttons.ToArray());
                    if (choice < 0)
                    {
                        // A lone OK button is an acknowledgement; dismissing the window counts as OK.
                        __result = results.Count == 1 && results[0];
                    }
                    else
                    {
                        __result = choice < results.Count && results[choice];
                    }

                    return false;
                }
                catch (Exception exception)
                {
                    WarnFallback(exception);
                    return true;
                }
            }
        }

        [UsedImplicitly]
        private sealed class DisplayDialogComplex : PatchMethod<DisplayDialogComplex>
        {
            private static readonly MethodInfo? Target = FindTarget();

            private static MethodInfo? FindTarget()
            {
                try
                {
                    return ReflectionWrapper.GetMethod(typeof(EditorUtility),
                        nameof(EditorUtility.DisplayDialogComplex), typeof(string), typeof(string), typeof(string),
                        typeof(string), typeof(string));
                }
                catch (Exception)
                {
                    return null;
                }
            }

            public override string QualifiedName =>
                $"{EditorUtilityPatches.Instance.QualifiedName}.display-dialog-complex";
            public override MethodInfo? TargetMethod => Target;

            [UsedImplicitly]
            private static bool Prefix(string __0, string __1, string __2, string __3, string __4, ref int __result)
            {
                if (!UiToolkitPatchesPreferences.OverrideNativeDialogs) return true;

                var title = __0;
                var message = __1;
                var ok = __2;
                var cancel = __3;
                var alt = __4;

                // Leave invalid calls to Unity so their exact ArgumentExceptions are preserved.
                if (string.IsNullOrEmpty(ok) && string.IsNullOrEmpty(cancel) && string.IsNullOrEmpty(alt)) return true;
                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(message)) return true;

                try
                {
                    var buttons = new List<DialogButton>(3);
                    var results = new List<int>(3);

                    // Secondary actions sit on the left; the primary action sits on the right.
                    if (!string.IsNullOrEmpty(alt))
                    {
                        buttons.Add(DialogButton.Secondary(alt));
                        results.Add(2);
                    }

                    if (!string.IsNullOrEmpty(cancel))
                    {
                        buttons.Add(DialogButton.Cancel(cancel));
                        results.Add(1);
                    }

                    if (!string.IsNullOrEmpty(ok))
                    {
                        buttons.Add(DialogButton.Primary(ok));
                        results.Add(0);
                    }

                    var choice = EditorUtils.DisplayModalDialog(title, message, buttons.ToArray());
                    __result = choice >= 0 && choice < results.Count ? results[choice] : 1;
                    return false;
                }
                catch (Exception exception)
                {
                    WarnFallback(exception);
                    return true;
                }
            }
        }
    }
}
