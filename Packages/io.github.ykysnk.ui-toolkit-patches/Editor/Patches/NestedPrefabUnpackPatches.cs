using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.Editor.Patches;
using io.github.ykysnk.utils.NonUdon;
using JetBrains.Annotations;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    internal sealed class NestedPrefabUnpackPatches : Patch<NestedPrefabUnpackPatches>
    {
        public override string QualifiedName => "io.github.ykysnk.ui-toolkit-patches.nested-prefab-unpack";
        public override string DisplayName => "UI Toolkit Patches / Nested prefab unpack";
        public override bool Enabled => true;

        protected override void Execute(Harmony harmony)
        {
        }

        private static MethodInfo? FindSceneHierarchyMethod(string name)
        {
            var type = ReflectionUtils.FindType("UnityEditor.SceneHierarchy");
            if (type == null) return null;
            return ReflectionUtils.GetDeclaredMethods(type)
                       .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 0) ??
                   ReflectionUtils.FindMethod(type, name);
        }

        private static bool UnpackSelection(PrefabUnpackMode mode)
        {
            var selection = Selection.gameObjects;
            if (!NestedPrefabUnpacker.HasNestedPrefabInstanceRoot(selection)) return false;

            foreach (var gameObject in selection)
            {
                if (gameObject == null) continue;
                if (NestedPrefabUnpacker.IsNestedPrefabInstanceRoot(gameObject))
                {
                    try
                    {
                        NestedPrefabUnpacker.Unpack(gameObject, mode, InteractionMode.UserAction);
                    }
                    catch (Exception exception)
                    {
                        Utils.LogWarning(nameof(NestedPrefabUnpackPatches),
                            $"Failed to unpack nested prefab '{gameObject.name}': {exception.Message}");
                    }

                    continue;
                }

                if (PrefabUtility.GetPrefabInstanceStatus(gameObject) == PrefabInstanceStatus.Connected &&
                    PrefabUtility.IsPartOfPrefabInstance(gameObject) &&
                    !PrefabUtility.IsPartOfPrefabAsset(gameObject) &&
                    PrefabUtility.IsOutermostPrefabInstanceRoot(gameObject))
                    PrefabUtility.UnpackPrefabInstance(gameObject, mode, InteractionMode.UserAction);
            }

            return true;
        }

        [UsedImplicitly]
        private sealed class AnyOutermostPrefabRoots : PatchMethod<AnyOutermostPrefabRoots>
        {
            private static readonly MethodInfo? Target = FindSceneHierarchyMethod("AnyOutermostPrefabRoots");

            public override string QualifiedName =>
                $"{NestedPrefabUnpackPatches.Instance.QualifiedName}.any-outermost-prefab-roots";
            public override string DisplayName => "UI Toolkit Patches / Nested prefab context menu";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => Target != null;

            [UsedImplicitly]
            private static void Postfix(ref bool __result)
            {
                if (__result) return;
                __result = NestedPrefabUnpacker.HasNestedPrefabInstanceRoot(Selection.gameObjects);
            }
        }

        [UsedImplicitly]
        private sealed class UnpackPrefab : PatchMethod<UnpackPrefab>
        {
            private static readonly MethodInfo? Target = FindSceneHierarchyMethod("UnpackPrefab");

            public override string QualifiedName =>
                $"{NestedPrefabUnpackPatches.Instance.QualifiedName}.unpack-prefab";
            public override string DisplayName => "UI Toolkit Patches / Unpack nested prefab";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => Target != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                return !UnpackSelection(PrefabUnpackMode.OutermostRoot);
            }
        }

        [UsedImplicitly]
        private sealed class UnpackPrefabCompletely : PatchMethod<UnpackPrefabCompletely>
        {
            private static readonly MethodInfo? Target = FindSceneHierarchyMethod("UnpackPrefabCompletely");

            public override string QualifiedName =>
                $"{NestedPrefabUnpackPatches.Instance.QualifiedName}.unpack-prefab-completely";
            public override string DisplayName => "UI Toolkit Patches / Unpack nested prefab completely";
            public override MethodInfo? TargetMethod => Target;
            public override bool Enabled => Target != null;

            [UsedImplicitly]
            private static bool Prefix()
            {
                return !UnpackSelection(PrefabUnpackMode.Completely);
            }
        }
    }
}
