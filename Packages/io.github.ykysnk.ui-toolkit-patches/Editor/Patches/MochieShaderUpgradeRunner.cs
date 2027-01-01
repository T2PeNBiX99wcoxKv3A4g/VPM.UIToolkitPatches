#if UITP_MOCHIE_SHADERS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace io.github.ykysnk.UIToolkitPatches.Editor.Patches
{
    /// <summary>
    ///     Replaces Mochie Shader Upgrader's synchronous full-material scan, modal progress bars and repeated package-import
    ///     upgrades with a background, cancellable workflow. Material files are filtered by their shader GUID, parent
    ///     and version stamp on a worker thread before any Material assets are loaded on the main thread.
    /// </summary>
    internal static class MochieShaderUpgradeRunner
    {
        internal const string ProjectUpgradeSessionKey = "Mochie.ShaderUpgrader.ProjectUpgradePending";

        private const string ProgressTitle = "Mochie Shader Upgrader";
        private const string ClipVersionMarkerPrefix = "MochieClipVersion:";
        private const string MaterialVersionProperty = "_MochieMaterialVersion";
        private const int MaterialChunkSize = 128;
        private const int ClipChunkSize = 24;
        private const float YieldBudgetMilliseconds = 8f;

        private const string UpgraderTypeName = "Mochie.ShaderUpgrader.MochieShaderMaterialAutoUpgrade";
        private const string ImporterTypeName = "Mochie.ShaderUpgrader.MochieMaterialImporter";
        private const string VersionedInfoTypeName = "Mochie.ShaderUpgrader.VersionedShaderUpgradeInfo";
        private const string AnimationTypeName = "Mochie.ShaderUpgrader.MochieAnimationClipUpgrader";
        private const string OldInstallCleanupTypeName = "Mochie.OldInstallCleanup";
        private const string VariantIndexTypeName = "Mochie.ShaderUpgrader.MaterialVariantIndex";

        private static readonly Lazy<Func<Material, bool, bool>?> NeedsUpgradeFunction = new(() =>
            ReflectionWrapper.TryGetDelegate<Func<Material, bool, bool>>(
                UpgraderType, "NeedsUpgrade", typeof(Material), typeof(bool)));

        private static readonly Lazy<Func<Material, bool, List<Material>, bool>?> UpgradeMaterialFunction = new(() =>
            ReflectionWrapper.TryGetDelegate<Func<Material, bool, List<Material>, bool>>(
                UpgraderType, "UpgradeMaterial", typeof(Material), typeof(bool), typeof(List<Material>)));

        private static UpgradeMap? _upgradeMap;
        private static bool _running;

        private static Type? UpgraderType => ReflectionUtils.FindType(UpgraderTypeName);
        private static Type? ImporterType => ReflectionUtils.FindType(ImporterTypeName);
        private static Type? VersionedInfoType => ReflectionUtils.FindType(VersionedInfoTypeName);
        private static Type? AnimationType => ReflectionUtils.FindType(AnimationTypeName);
        private static Type? OldInstallCleanupType => ReflectionUtils.FindType(OldInstallCleanupTypeName);

        internal static bool IsAvailable =>
            UpgraderType != null && ImporterType != null && VersionedInfoType != null && AnimationType != null;

        internal static bool IsRunning => _running;

        internal static void ResetCaches()
        {
            _upgradeMap = null;
        }

        internal static void StartProjectUpgrade()
        {
            if (!BeginOperation()) return;
            RunProjectUpgradeAsync().Forget();
        }

        internal static void StartAutoUpgradeAllMaterials()
        {
            if (!BeginOperation()) return;
            RunAutoUpgradeAllMaterialsAsync().Forget();
        }

        internal static void StartUpgradeSelected(Material[] selected)
        {
            if (!BeginOperation()) return;
            RunUpgradeSelectedAsync(selected).Forget();
        }

        internal static void StartUpgradeClipsMenu()
        {
            if (!BeginOperation()) return;
            RunUpgradeClipsMenuAsync().Forget();
        }

        internal static void RemovePendingUpgradeCallback()
        {
            try
            {
                var importerType = ImporterType;
                if (importerType == null) return;
                if (!Reflect.For(typeof(EditorApplication)).Field("update").TryGet<Delegate>(out var update) ||
                    update == null)
                    return;

                foreach (var callback in update.GetInvocationList())
                {
                    if (callback is not EditorApplication.CallbackFunction updateCallback) continue;
                    if (updateCallback.Method.DeclaringType != importerType ||
                        updateCallback.Method.Name != "UpgradeProject")
                        continue;
                    EditorApplication.update -= updateCallback;
                }
            }
            catch (Exception)
            {
                // The callback removal is best effort; our prefix stays harmless if it remains subscribed.
            }
        }

        private static bool BeginOperation()
        {
            if (_running)
            {
                Debug.Log("[MochieShaderUpgrader] An upgrade is already running.");
                return false;
            }

            _running = true;
            return true;
        }

        private static void EnsureOldInstallSnapshot()
        {
            var type = OldInstallCleanupType;
            if (type == null) return;
            Reflect.For(type).Method("EnsureSnapshot").TryInvoke(out _);
        }

        private static void InvalidateVariantIndex()
        {
            var type = ReflectionUtils.FindType(VariantIndexTypeName);
            if (type == null) return;
            Reflect.For(type).Method("Invalidate").TryInvoke(out _);
        }

        private static bool TryNeedsUpgrade(Material material)
        {
            var handler = NeedsUpgradeFunction.Value;
            if (handler != null) return handler(material, false);
            var type = UpgraderType;
            return type != null &&
                   Reflect.For(type).Method("NeedsUpgrade", material, false).TryInvoke<bool>(out var result) && result;
        }

        private static bool TryUpgradeMaterial(Material material, List<Material> upgraded)
        {
            var handler = UpgradeMaterialFunction.Value;
            if (handler != null) return handler(material, false, upgraded);
            var type = UpgraderType;
            return type != null &&
                   Reflect.For(type).Method("UpgradeMaterial", material, false, upgraded)
                       .TryInvoke<bool>(out var result) && result;
        }

        private static int StartProgress(string description, CancellationTokenSource cancellation)
        {
            var id = UnityEditor.Progress.Start(ProgressTitle, description);
            var captured = cancellation;
            UnityEditor.Progress.RegisterCancelCallback(id, () =>
            {
                try
                {
                    captured.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The operation already completed.
                }

                return true;
            });
            return id;
        }

        private static void FinishProgress(int id, UnityEditor.Progress.Status status)
        {
            if (id < 0) return;
            try
            {
                UnityEditor.Progress.UnregisterCancelCallback(id);
            }
            catch (Exception)
            {
                // The indicator may already be gone after a domain reload.
            }

            try
            {
                UnityEditor.Progress.Finish(id, status);
            }
            catch (Exception)
            {
                // The indicator may already be gone after a domain reload.
            }
        }

        private static void ReportProgress(int progressId, float start, float end, float localProgress,
            string description)
        {
            if (progressId < 0) return;
            var progress = Mathf.Lerp(start, end, Mathf.Clamp01(localProgress));
            UnityEditor.Progress.Report(progressId, progress, description);
        }

        private static UpgradeMap? GetUpgradeMap()
        {
            if (_upgradeMap != null) return _upgradeMap;
            var upgraderType = UpgraderType;
            var versionedType = VersionedInfoType;
            if (upgraderType == null || versionedType == null) return null;
            if (!Reflect.For(upgraderType).Property("ShaderUpgrades").TryGet<IEnumerable>(out var upgrades) ||
                upgrades == null)
                return null;

            var map = new UpgradeMap();
            foreach (var upgrade in upgrades)
            {
                if (upgrade == null) continue;
                var typeName = upgrade.GetType().FullName;
                if (typeName == "Mochie.ShaderUpgrader.ChangeShaderUpgradeInfo")
                {
                    if (Reflect.For(upgrade).Property("OldShaderGuid").TryGet<string>(out var oldGuid) &&
                        !string.IsNullOrEmpty(oldGuid))
                        map.OldShaderGuids.Add(oldGuid!);
                }
            }

            foreach (var info in ShaderUtil.GetAllShaderInfo())
            {
                var shaderName = info.name;
                if (string.IsNullOrEmpty(shaderName)) continue;
                var steps = GetVersionSteps(versionedType, shaderName);
                if (steps.Length == 0) continue;

                var shader = Shader.Find(shaderName);
                if (shader == null) continue;
                var shaderPath = AssetDatabase.GetAssetPath(shader);
                if (string.IsNullOrEmpty(shaderPath)) continue;
                var shaderGuid = AssetDatabase.AssetPathToGUID(shaderPath);
                if (string.IsNullOrEmpty(shaderGuid)) continue;
                var currentVersion = GetCurrentVersion(shader);
                if (!currentVersion.HasValue) continue;
                map.VersionedByGuid[shaderGuid] = new VersionedShaderInfo(steps, currentVersion.Value);
            }

            _upgradeMap = map;
            return map;
        }

        private static int[] GetVersionSteps(Type versionedType, string shaderName)
        {
            if (!Reflect.For(versionedType).Method("GetSteps", shaderName).TryInvoke(out var value) ||
                value is not IEnumerable steps)
                return Array.Empty<int>();

            var result = new List<int>();
            foreach (var step in steps)
            {
                if (step != null && Reflect.For(step).Property("ToVersion").TryGet<int>(out var version))
                    result.Add(version);
            }

            return result.Distinct().OrderBy(version => version).ToArray();
        }

        private static int? GetCurrentVersion(Shader shader)
        {
            var index = shader.FindPropertyIndex(MaterialVersionProperty);
            if (index < 0) return null;
            return Mathf.RoundToInt(shader.GetPropertyDefaultFloatValue(index));
        }

        private static bool ResolveMaterialAssets(out string[] guids, out string[] paths, out string[] physicalPaths)
        {
            var foundGuids = AssetDatabase.FindAssets("t:Material");
            var guidList = new List<string>(foundGuids.Length);
            var pathList = new List<string>(foundGuids.Length);
            var physicalList = new List<string>(foundGuids.Length);
            for (var i = 0; i < foundGuids.Length; i++)
            {
                var path = AssetDatabase.GUIDToAssetPath(foundGuids[i]);
                if (string.IsNullOrEmpty(path)) continue;
                guidList.Add(foundGuids[i]);
                pathList.Add(path);
                var physical = FileUtil.GetPhysicalPath(path);
                physicalList.Add(string.IsNullOrEmpty(physical) ? path : physical);
            }

            guids = guidList.ToArray();
            paths = pathList.ToArray();
            physicalPaths = physicalList.ToArray();
            return guids.Length > 0;
        }

        private static MaterialFileInfo[] ScanMaterialChunk(UpgradeMap map, string[] guids, string[] paths,
            string[] physicalPaths, int start, int end, CancellationToken cancellationToken)
        {
            var result = new MaterialFileInfo[end - start];
            for (var i = start; i < end; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new MaterialFileInfo
                {
                    Guid = guids[i],
                    AssetPath = paths[i]
                };
                try
                {
                    using var reader = new StreamReader(new FileStream(physicalPaths[i], FileMode.Open, FileAccess.Read,
                        FileShare.Read, 4096, FileOptions.SequentialScan));
                    var firstLine = reader.ReadLine();
                    if (firstLine == null || !firstLine.StartsWith("%YAML", StringComparison.Ordinal))
                    {
                        result[i - start] = info;
                        continue;
                    }

                    info.Readable = true;
                    var headerDone = false;
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (!headerDone)
                        {
                            var trimmed = line.TrimStart();
                            if (trimmed.StartsWith("m_Shader:", StringComparison.Ordinal))
                                info.ShaderGuid = ExtractGuid(line);
                            else if (trimmed.StartsWith("m_Parent:", StringComparison.Ordinal))
                                info.ParentGuid = ExtractGuid(line);

                            if (trimmed.StartsWith("m_SavedProperties:", StringComparison.Ordinal))
                            {
                                headerDone = true;
                                if (!map.IsRelevant(info.ShaderGuid)) break;
                            }

                            continue;
                        }

                        if (line.IndexOf(MaterialVersionProperty, StringComparison.Ordinal) < 0) continue;
                        var colon = line.LastIndexOf(':');
                        if (colon >= 0 &&
                            float.TryParse(line.Substring(colon + 1).Trim(), NumberStyles.Float,
                                CultureInfo.InvariantCulture, out var version))
                        {
                            info.HasVersion = true;
                            info.Version = Mathf.RoundToInt(version);
                        }

                        break;
                    }
                }
                catch (Exception)
                {
                    info.Readable = false;
                    info.ShaderGuid = string.Empty;
                    info.ParentGuid = string.Empty;
                    info.HasVersion = false;
                }

                result[i - start] = info;
            }

            return result;
        }

        private static string ExtractGuid(string line)
        {
            var index = line.IndexOf("guid:", StringComparison.Ordinal);
            if (index < 0) return string.Empty;
            index += 5;
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            var start = index;
            while (index < line.Length && index - start < 32 && IsHex(line[index])) index++;
            return index - start == 32 ? line.Substring(start, 32) : string.Empty;
        }

        private static bool IsHex(char value) =>
            value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

        private static List<string> FilterCandidatePaths(UpgradeMap map, string[] guids, MaterialFileInfo[] infos)
        {
            var indexByGuid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < guids.Length; i++)
            {
                if (!string.IsNullOrEmpty(guids[i])) indexByGuid[guids[i]] = i;
            }

            var result = new List<string>();
            for (var i = 0; i < infos.Length; i++)
            {
                var info = infos[i];
                if (string.IsNullOrEmpty(info.AssetPath)) continue;
                if (!info.Readable)
                {
                    result.Add(info.AssetPath);
                    continue;
                }

                var rootIndex = FindRootIndex(infos, indexByGuid, i, out var unknownParent);
                if (unknownParent)
                {
                    result.Add(info.AssetPath);
                    continue;
                }

                var root = infos[rootIndex];
                if (map.OldShaderGuids.Contains(root.ShaderGuid))
                {
                    result.Add(info.AssetPath);
                    continue;
                }

                if (string.IsNullOrEmpty(root.ShaderGuid)) continue;
                if (!map.VersionedByGuid.TryGetValue(root.ShaderGuid, out var versioned)) continue;
                if (!versioned.Steps.Any(step => step <= versioned.CurrentVersion)) continue;
                if (!TryResolveMaterialVersion(infos, indexByGuid, i, out var materialVersion, out var unknownVersion))
                {
                    if (unknownVersion) result.Add(info.AssetPath);
                    continue;
                }

                if (versioned.Steps.Any(step => step > materialVersion && step <= versioned.CurrentVersion))
                    result.Add(info.AssetPath);
            }

            return result;
        }

        private static int FindRootIndex(MaterialFileInfo[] infos, Dictionary<string, int> indexByGuid, int start,
            out bool unknownParent)
        {
            unknownParent = false;
            var current = start;
            var seen = new HashSet<int>();
            while (seen.Add(current))
            {
                var info = infos[current];
                if (string.IsNullOrEmpty(info.ParentGuid)) return current;
                if (!indexByGuid.TryGetValue(info.ParentGuid, out var parent))
                {
                    unknownParent = true;
                    return current;
                }

                current = parent;
            }

            return current;
        }

        private static bool TryResolveMaterialVersion(MaterialFileInfo[] infos, Dictionary<string, int> indexByGuid,
            int start, out int version, out bool unknown)
        {
            version = 0;
            unknown = false;
            var current = start;
            var seen = new HashSet<int>();
            while (seen.Add(current))
            {
                var info = infos[current];
                if (!info.Readable)
                {
                    unknown = true;
                    return false;
                }

                if (info.HasVersion)
                {
                    version = info.Version;
                    return true;
                }

                if (string.IsNullOrEmpty(info.ParentGuid)) return true;
                if (!indexByGuid.TryGetValue(info.ParentGuid, out var parent))
                {
                    unknown = true;
                    return false;
                }

                current = parent;
            }

            return true;
        }

        private static List<Material> ConfirmCandidatesSync(IEnumerable<string> candidatePaths, int progressId,
            float start, float end)
        {
            var candidates = candidatePaths as IList<string> ?? candidatePaths.ToList();
            var result = new List<Material>();
            for (var i = 0; i < candidates.Count; i++)
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(candidates[i]);
                if (material != null && TryNeedsUpgrade(material)) result.Add(material);
                ReportProgress(progressId, start, end, candidates.Count == 0 ? 1f : (i + 1f) / candidates.Count,
                    $"Checking candidate materials ({i + 1}/{candidates.Count})");
            }

            return result;
        }

        internal static List<Material> FindMaterialsNeedingUpgradeSync()
        {
            if (!ResolveMaterialAssets(out var guids, out var paths, out var physicalPaths))
                return new List<Material>();

            var progressId = paths.Length > 10
                ? UnityEditor.Progress.Start(ProgressTitle, $"Scanning materials (0/{paths.Length})")
                : -1;
            var status = UnityEditor.Progress.Status.Failed;
            try
            {
                var map = GetUpgradeMap();
                if (map == null)
                {
                    var fallback = new List<Material>();
                    for (var i = 0; i < paths.Length; i++)
                    {
                        var material = AssetDatabase.LoadAssetAtPath<Material>(paths[i]);
                        if (material != null && TryNeedsUpgrade(material)) fallback.Add(material);
                        ReportProgress(progressId, 0f, 1f, (i + 1f) / paths.Length,
                            $"Scanning materials ({i + 1}/{paths.Length})");
                    }

                    status = UnityEditor.Progress.Status.Succeeded;
                    return fallback;
                }

                var infos = new MaterialFileInfo[paths.Length];
                for (var offset = 0; offset < paths.Length; offset += MaterialChunkSize)
                {
                    var end = Mathf.Min(offset + MaterialChunkSize, paths.Length);
                    var chunk = ScanMaterialChunk(map, guids, paths, physicalPaths, offset, end,
                        CancellationToken.None);
                    Array.Copy(chunk, 0, infos, offset, chunk.Length);
                    ReportProgress(progressId, 0f, 0.9f, end / (float)paths.Length,
                        $"Scanning materials ({end}/{paths.Length})");
                }

                var result = ConfirmCandidatesSync(FilterCandidatePaths(map, guids, infos), progressId, 0.9f, 1f);
                status = UnityEditor.Progress.Status.Succeeded;
                return result;
            }
            finally
            {
                FinishProgress(progressId, status);
            }
        }

        private static async UniTask<List<Material>> FindMaterialsNeedingUpgradeAsync(int progressId, float start,
            float end, CancellationToken cancellationToken)
        {
            if (!ResolveMaterialAssets(out var guids, out var paths, out var physicalPaths))
                return new List<Material>();

            var map = GetUpgradeMap();
            if (map == null)
            {
                var fallback = new List<Material>();
                for (var i = 0; i < paths.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var material = AssetDatabase.LoadAssetAtPath<Material>(paths[i]);
                    if (material != null && TryNeedsUpgrade(material)) fallback.Add(material);
                    ReportProgress(progressId, start, end, (i + 1f) / paths.Length,
                        $"Scanning materials ({i + 1}/{paths.Length})");
                    if ((i & 15) == 0) await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                }

                return fallback;
            }

            var infos = new MaterialFileInfo[paths.Length];
            for (var offset = 0; offset < paths.Length; offset += MaterialChunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunkStart = offset;
                var chunkEnd = Mathf.Min(offset + MaterialChunkSize, paths.Length);
                var chunk = await UniTask.RunOnThreadPool(
                    () => ScanMaterialChunk(map, guids, paths, physicalPaths, chunkStart, chunkEnd, cancellationToken),
                    cancellationToken: cancellationToken);
                Array.Copy(chunk, 0, infos, chunkStart, chunk.Length);
                cancellationToken.ThrowIfCancellationRequested();
                ReportProgress(progressId, start, Mathf.Lerp(start, end, 0.9f),
                    chunkEnd / (float)paths.Length, $"Scanning materials ({chunkEnd}/{paths.Length})");
            }

            var candidates = FilterCandidatePaths(map, guids, infos);
            var result = new List<Material>();
            var yieldedAt = Stopwatch.StartNew();
            var checkStart = Mathf.Lerp(start, end, 0.9f);
            for (var i = 0; i < candidates.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var material = AssetDatabase.LoadAssetAtPath<Material>(candidates[i]);
                if (material != null && TryNeedsUpgrade(material)) result.Add(material);
                ReportProgress(progressId, checkStart, end,
                    candidates.Count == 0 ? 1f : (i + 1f) / candidates.Count,
                    $"Checking candidate materials ({i + 1}/{candidates.Count})");
                if (yieldedAt.ElapsedMilliseconds >= YieldBudgetMilliseconds)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                    yieldedAt.Restart();
                }
            }

            return result;
        }

        internal static void UpgradeMaterialsSync(IEnumerable<Material>? materials)
        {
            if (materials == null) return;
            EnsureOldInstallSnapshot();
            var materialList = materials.Where(material => material != null).ToList();
            if (materialList.Count == 0) return;

            var total = materialList.Count;
            var progressId = total > 10
                ? UnityEditor.Progress.Start(ProgressTitle, $"Upgrading Mochie Materials (0/{total})")
                : -1;
            var status = UnityEditor.Progress.Status.Failed;
            var upgraded = new HashSet<Material>();
            try
            {
                for (var i = 0; i < total; i++)
                {
                    if (progressId >= 0 && UnityEditor.Progress.GetStatus(progressId) ==
                        UnityEditor.Progress.Status.Canceled)
                    {
                        Debug.Log("[MochieShaderUpgrader] Material upgrade cancelled by user.");
                        status = UnityEditor.Progress.Status.Canceled;
                        break;
                    }

                    var material = materialList[i];
                    if (material == null) continue;
                    ReportProgress(progressId, 0f, 1f, i / (float)total,
                        $"Upgrading Mochie Materials ({i + 1}/{total})");
                    var upgradedHere = new List<Material>();
                    if (TryUpgradeMaterial(material, upgradedHere)) upgraded.UnionWith(upgradedHere);
                }

                if (status != UnityEditor.Progress.Status.Canceled)
                    status = UnityEditor.Progress.Status.Succeeded;
            }
            finally
            {
                SaveUpgradedMaterials(upgraded);
                FinishProgress(progressId, status);
            }
        }

        private static void SaveUpgradedMaterials(IEnumerable<Material> upgraded)
        {
            foreach (var material in upgraded)
            {
                if (material != null)
                    AssetDatabase.SaveAssetIfDirty(material);
            }
        }

        private static void SaveUpgradedMaterials(HashSet<Material> upgraded)
        {
            if (upgraded.Count == 0) return;
            SaveUpgradedMaterials((IEnumerable<Material>)upgraded);
            LogUpgradedMaterials(upgraded.Count);
        }

        private static void LogUpgradedMaterials(int count)
        {
            if (count > 0)
                Debug.Log($"[MochieShaderUpgrader] Successfully upgraded {count} material(s).");
        }

        private static async UniTask UpgradeMaterialListAsync(IEnumerable<Material> materials, int progressId,
            float start, float end, CancellationToken cancellationToken)
        {
            EnsureOldInstallSnapshot();
            var materialList = materials.Where(material => material != null).ToList();
            if (materialList.Count == 0) return;

            var total = materialList.Count;
            var upgradedCount = 0;
            var yieldedAt = Stopwatch.StartNew();
            try
            {
                for (var i = 0; i < total; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var material = materialList[i];
                    if (material == null) continue;
                    ReportProgress(progressId, start, end, i / (float)total,
                        $"Upgrading Mochie Materials ({i + 1}/{total})");
                    var upgradedHere = new List<Material>();
                    if (TryUpgradeMaterial(material, upgradedHere))
                    {
                        SaveUpgradedMaterials(upgradedHere);
                        upgradedCount += upgradedHere.Count;
                    }
                    if (yieldedAt.ElapsedMilliseconds >= YieldBudgetMilliseconds)
                    {
                        await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                        yieldedAt.Restart();
                    }
                }

                ReportProgress(progressId, start, end, 1f, $"Upgrading Mochie Materials ({total}/{total})");
            }
            finally
            {
                LogUpgradedMaterials(upgradedCount);
            }
        }

        private sealed class ClipRuleInfo
        {
            internal ClipRuleInfo(object rules, int maxVersion, string[] searchTerms)
            {
                Rules = rules;
                MaxVersion = maxVersion;
                SearchTerms = searchTerms;
            }

            internal object Rules { get; }
            internal int MaxVersion { get; }
            internal string[] SearchTerms { get; }
        }

        private static ClipRuleInfo? GetClipRulesInfo()
        {
            var animationType = AnimationType;
            if (animationType == null) return null;
            if (!Reflect.For(animationType).Method("GetRules").TryInvoke(out var rules) || rules == null) return null;

            var searchTerms = new HashSet<string>(StringComparer.Ordinal);
            var maxVersion = 0;
            if (rules is IEnumerable ruleList)
            {
                foreach (var rule in ruleList)
                {
                    if (rule == null) continue;
                    if (Reflect.For(rule).Field("Version").TryGet<int>(out var version) && version > maxVersion)
                        maxVersion = version;
                    if (!Reflect.For(rule).Field("Action").TryGet<object>(out var action) || action == null) continue;
                    if (!Reflect.For(action).Property("AnimatedProperties")
                            .TryGet<IEnumerable<string>>(out var properties) || properties == null)
                        continue;
                    foreach (var property in properties)
                    {
                        if (!string.IsNullOrEmpty(property)) searchTerms.Add("material." + property);
                    }
                }
            }

            return new ClipRuleInfo(rules, maxVersion, searchTerms.ToArray());
        }

        private static bool IsClipFile(string path) =>
            path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
            (path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".controller", StringComparison.OrdinalIgnoreCase));

        private static List<string> ResolveClipPaths(IEnumerable<string>? assetPaths)
        {
            IEnumerable<string> source;
            if (assetPaths != null)
            {
                source = assetPaths;
            }
            else
            {
                var guids = AssetDatabase.FindAssets("t:AnimationClip", new[] { "Assets" });
                source = guids.Select(AssetDatabase.GUIDToAssetPath);
            }

            return source.Where(path => !string.IsNullOrEmpty(path) && IsClipFile(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string[] ScanClipChunk(string[] paths, string[] physicalPaths, string[] searchTerms,
            int start, int end, CancellationToken cancellationToken)
        {
            var result = new List<string>(end - start);
            for (var i = start; i < end; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var text = File.ReadAllText(physicalPaths[i]);
                    if (!text.StartsWith("%YAML", StringComparison.Ordinal) ||
                        searchTerms.Any(term => text.IndexOf(term, StringComparison.Ordinal) >= 0))
                        result.Add(paths[i]);
                }
                catch (Exception)
                {
                    // Unreadable clip files are ignored, matching the original scan.
                }
            }

            return result.ToArray();
        }

        private static bool ConfirmClipCandidate(string path, object rules)
        {
            var animationType = AnimationType;
            return animationType != null &&
                   Reflect.For(animationType).Method("UpgradeClipFile", path, rules, true)
                       .TryInvoke<bool>(out var changed) && changed;
        }

        internal static List<string> FindClipsNeedingUpgradeSync(IEnumerable<string>? assetPaths)
        {
            var result = new List<string>();
            var info = GetClipRulesInfo();
            if (info == null || info.SearchTerms.Length == 0) return result;
            var animationType = AnimationType;
            if (animationType == null) return result;
            Reflect.For(animationType).Field("_projectShaders").Set(null);

            var paths = ResolveClipPaths(assetPaths);
            if (paths.Count == 0) return result;
            var progressId = paths.Count > 50
                ? UnityEditor.Progress.Start(ProgressTitle, $"Scanning animation clips (0/{paths.Count})")
                : -1;
            var status = UnityEditor.Progress.Status.Failed;
            try
            {
                var physicalPaths = paths.Select(path =>
                {
                    var physical = FileUtil.GetPhysicalPath(path);
                    return string.IsNullOrEmpty(physical) ? path : physical;
                }).ToArray();
                var pathArray = paths.ToArray();
                var candidates = new List<string>();
                for (var i = 0; i < pathArray.Length; i++)
                {
                    try
                    {
                        var text = File.ReadAllText(physicalPaths[i]);
                        if (!text.StartsWith("%YAML", StringComparison.Ordinal) ||
                            info.SearchTerms.Any(term => text.IndexOf(term, StringComparison.Ordinal) >= 0))
                            candidates.Add(pathArray[i]);
                    }
                    catch (Exception)
                    {
                        // Ignore unreadable clips.
                    }

                    if ((i & 31) == 0)
                        ReportProgress(progressId, 0f, 0.88f, (i + 1f) / pathArray.Length,
                            $"Scanning animation clips ({i + 1}/{pathArray.Length})");
                }

                for (var i = 0; i < candidates.Count; i++)
                {
                    if (ConfirmClipCandidate(candidates[i], info.Rules)) result.Add(candidates[i]);
                    ReportProgress(progressId, 0.88f, 1f, (i + 1f) / Math.Max(1, candidates.Count),
                        $"Checking candidate clips ({i + 1}/{candidates.Count})");
                }

                status = UnityEditor.Progress.Status.Succeeded;
                return result;
            }
            finally
            {
                FinishProgress(progressId, status);
            }
        }

        private static async UniTask<List<string>> FindClipsNeedingUpgradeAsync(ClipRuleInfo info,
            IEnumerable<string>? assetPaths, int progressId, float start, float end,
            CancellationToken cancellationToken)
        {
            var result = new List<string>();
            if (info.SearchTerms.Length == 0) return result;
            var animationType = AnimationType;
            if (animationType == null) return result;
            Reflect.For(animationType).Field("_projectShaders").Set(null);

            var paths = ResolveClipPaths(assetPaths);
            if (paths.Count == 0) return result;
            var pathArray = paths.ToArray();
            var physicalPaths = pathArray.Select(path =>
            {
                var physical = FileUtil.GetPhysicalPath(path);
                return string.IsNullOrEmpty(physical) ? path : physical;
            }).ToArray();

            var candidateList = new List<string>();
            var candidateStart = Mathf.Lerp(start, end, 0.88f);
            for (var offset = 0; offset < pathArray.Length; offset += ClipChunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunkStart = offset;
                var chunkEnd = Mathf.Min(offset + ClipChunkSize, pathArray.Length);
                var found = await UniTask.RunOnThreadPool(
                    () => ScanClipChunk(pathArray, physicalPaths, info.SearchTerms, chunkStart, chunkEnd,
                        cancellationToken), cancellationToken: cancellationToken);
                candidateList.AddRange(found);
                cancellationToken.ThrowIfCancellationRequested();
                ReportProgress(progressId, start, candidateStart, chunkEnd / (float)pathArray.Length,
                    $"Scanning animation clips ({chunkEnd}/{pathArray.Length})");
            }

            var yieldedAt = Stopwatch.StartNew();
            for (var i = 0; i < candidateList.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ConfirmClipCandidate(candidateList[i], info.Rules)) result.Add(candidateList[i]);
                ReportProgress(progressId, candidateStart, end,
                    candidateList.Count == 0 ? 1f : (i + 1f) / candidateList.Count,
                    $"Checking candidate clips ({i + 1}/{candidateList.Count})");
                if (yieldedAt.ElapsedMilliseconds >= YieldBudgetMilliseconds)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                    yieldedAt.Restart();
                }
            }

            return result;
        }

        private static bool CanTrackClipVersion(AssetImporter importer) =>
            string.IsNullOrEmpty(importer.userData) ||
            importer.userData.StartsWith(ClipVersionMarkerPrefix, StringComparison.Ordinal);

        private static void SaveChangedClips(List<string> changed, int maxVersion)
        {
            if (changed.Count == 0) return;
            SaveChangedClipBatch(changed, maxVersion);
            LogChangedClips(changed);
        }

        private static void SaveChangedClipBatch(List<string> changed, int maxVersion)
        {
            if (changed.Count == 0) return;
            foreach (var path in changed)
                SaveChangedClip(path, maxVersion);
        }

        private static void SaveChangedClip(string path, int maxVersion)
        {
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.GUIDFromAssetPath(path));

            var importer = AssetImporter.GetAtPath(path);
            if (importer == null || !CanTrackClipVersion(importer)) return;
            importer.userData = ClipVersionMarkerPrefix + maxVersion;
            AssetDatabase.WriteImportSettingsIfDirty(path);
        }

        private static void LogChangedClips(List<string> changed)
        {
            if (changed.Count == 0) return;
            Debug.Log(
                $"[MochieShaderUpgrader] Upgraded {changed.Count} animation clip file(s): {string.Join(", ", changed.Select(Path.GetFileName))}");
        }

        internal static int UpgradeClipsSync(IEnumerable<string>? assetPaths)
        {
            var info = GetClipRulesInfo();
            if (info == null) return 0;
            var animationType = AnimationType;
            if (animationType == null) return 0;
            Reflect.For(animationType).Field("_projectShaders").Set(null);

            var paths = ResolveClipPaths(assetPaths);
            if (paths.Count == 0) return 0;
            var progressId = paths.Count > 10
                ? UnityEditor.Progress.Start(ProgressTitle, $"Upgrading Mochie Animation Clips (0/{paths.Count})")
                : -1;
            var status = UnityEditor.Progress.Status.Failed;
            var changed = new List<string>();
            try
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    if (progressId >= 0 && UnityEditor.Progress.GetStatus(progressId) ==
                        UnityEditor.Progress.Status.Canceled)
                        break;
                    ReportProgress(progressId, 0f, 1f, i / (float)paths.Count,
                        $"Processing {Path.GetFileName(paths[i])} ({i + 1}/{paths.Count})");
                    if (animationType != null &&
                        Reflect.For(animationType).Method("UpgradeClipFile", paths[i], info.Rules, false)
                            .TryInvoke<bool>(out var changedHere) && changedHere)
                        changed.Add(paths[i]);
                }

                status = UnityEditor.Progress.Status.Succeeded;
            }
            finally
            {
                SaveChangedClips(changed, info.MaxVersion);
                FinishProgress(progressId, status);
            }

            return changed.Count;
        }

        private static async UniTask UpgradeClipsAsync(List<string> paths, ClipRuleInfo info, int progressId,
            float start, float end, CancellationToken cancellationToken)
        {
            if (paths.Count == 0) return;
            var animationType = AnimationType;
            if (animationType == null) return;
            Reflect.For(animationType).Field("_projectShaders").Set(null);

            var changed = new List<string>();
            var yieldedAt = Stopwatch.StartNew();
            try
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReportProgress(progressId, start, end, i / (float)paths.Count,
                        $"Processing {Path.GetFileName(paths[i])} ({i + 1}/{paths.Count})");
                    if (Reflect.For(animationType).Method("UpgradeClipFile", paths[i], info.Rules, false)
                            .TryInvoke<bool>(out var changedHere) && changedHere)
                    {
                        changed.Add(paths[i]);
                        SaveChangedClip(paths[i], info.MaxVersion);
                    }
                    if (yieldedAt.ElapsedMilliseconds >= YieldBudgetMilliseconds)
                    {
                        await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                        yieldedAt.Restart();
                    }
                }

                ReportProgress(progressId, start, end, 1f, $"Upgrading Mochie Animation Clips ({paths.Count}/{paths.Count})");
            }
            finally
            {
                LogChangedClips(changed);
            }
        }

        private static async UniTaskVoid RunProjectUpgradeAsync()
        {
            var cancellation = new CancellationTokenSource();
            var progressId = -1;
            var status = UnityEditor.Progress.Status.Failed;
            try
            {
                progressId = StartProgress("Scanning materials...", cancellation);
                var materials = await FindMaterialsNeedingUpgradeAsync(progressId, 0f, 0.35f, cancellation.Token);
                await UpgradeMaterialListAsync(materials, progressId, 0.35f, 0.55f, cancellation.Token);

                var clipInfo = GetClipRulesInfo();
                if (clipInfo != null)
                {
                    var clips = await FindClipsNeedingUpgradeAsync(clipInfo, null, progressId, 0.55f, 0.85f,
                        cancellation.Token);
                    await UpgradeClipsAsync(clips, clipInfo, progressId, 0.85f, 1f, cancellation.Token);
                }

                status = UnityEditor.Progress.Status.Succeeded;
            }
            catch (OperationCanceledException)
            {
                status = UnityEditor.Progress.Status.Canceled;
                Debug.Log("[MochieShaderUpgrader] Upgrade cancelled by user.");
            }
            catch (Exception exception)
            {
                status = UnityEditor.Progress.Status.Failed;
                Debug.LogError("[MochieShaderUpgrader] Upgrade failed: " + exception);
            }
            finally
            {
                FinishProgress(progressId, status);
                cancellation.Dispose();
                _running = false;
                InvalidateVariantIndex();
                SessionState.EraseBool(ProjectUpgradeSessionKey);
            }
        }

        private static async UniTaskVoid RunAutoUpgradeAllMaterialsAsync()
        {
            var cancellation = new CancellationTokenSource();
            var progressId = -1;
            var status = UnityEditor.Progress.Status.Failed;
            try
            {
                progressId = StartProgress("Scanning materials...", cancellation);
                var materials = await FindMaterialsNeedingUpgradeAsync(progressId, 0f, 0.7f, cancellation.Token);
                await UpgradeMaterialListAsync(materials, progressId, 0.7f, 1f, cancellation.Token);
                status = UnityEditor.Progress.Status.Succeeded;
            }
            catch (OperationCanceledException)
            {
                status = UnityEditor.Progress.Status.Canceled;
                Debug.Log("[MochieShaderUpgrader] Material upgrade cancelled by user.");
            }
            catch (Exception exception)
            {
                status = UnityEditor.Progress.Status.Failed;
                Debug.LogError("[MochieShaderUpgrader] Material upgrade failed: " + exception);
            }
            finally
            {
                FinishProgress(progressId, status);
                cancellation.Dispose();
                _running = false;
                InvalidateVariantIndex();
            }
        }

        private static async UniTaskVoid RunUpgradeSelectedAsync(Material[] selected)
        {
            var cancellation = new CancellationTokenSource();
            var progressId = -1;
            var status = UnityEditor.Progress.Status.Failed;
            try
            {
                progressId = StartProgress("Upgrading selected materials...", cancellation);
                await UpgradeMaterialListAsync(selected, progressId, 0f, 1f, cancellation.Token);
                status = UnityEditor.Progress.Status.Succeeded;
            }
            catch (OperationCanceledException)
            {
                status = UnityEditor.Progress.Status.Canceled;
                Debug.Log("[MochieShaderUpgrader] Material upgrade cancelled by user.");
            }
            catch (Exception exception)
            {
                status = UnityEditor.Progress.Status.Failed;
                Debug.LogError("[MochieShaderUpgrader] Material upgrade failed: " + exception);
            }
            finally
            {
                FinishProgress(progressId, status);
                cancellation.Dispose();
                _running = false;
                InvalidateVariantIndex();
            }
        }

        private static async UniTaskVoid RunUpgradeClipsMenuAsync()
        {
            var cancellation = new CancellationTokenSource();
            var progressId = -1;
            var status = UnityEditor.Progress.Status.Failed;
            try
            {
                progressId = StartProgress("Scanning animation clips...", cancellation);
                var info = GetClipRulesInfo();
                var clips = info == null
                    ? new List<string>()
                    : await FindClipsNeedingUpgradeAsync(info, null, progressId, 0f, 0.7f, cancellation.Token);
                if (clips.Count == 0)
                {
                    status = UnityEditor.Progress.Status.Succeeded;
                    FinishProgress(progressId, status);
                    progressId = -1;
                    EditorUtility.DisplayDialog("Mochie Shader Upgrader",
                        "No animation clips animate properties of older Mochie shader versions.", "OK");
                    return;
                }

                status = UnityEditor.Progress.Status.Succeeded;
                FinishProgress(progressId, status);
                progressId = -1;
                if (!EditorUtility.DisplayDialog("Mochie Shader Upgrader",
                        $"Found {clips.Count} animation clip(s) animating properties that were renamed or changed in newer versions of Mochie's shaders.\n\nUpgrading adds curves for the new properties and keeps the old ones.",
                        "Upgrade", "Cancel"))
                    return;

                progressId = StartProgress("Upgrading animation clips...", cancellation);
                status = UnityEditor.Progress.Status.Failed;
                await UpgradeClipsAsync(clips, info!, progressId, 0f, 1f, cancellation.Token);
                status = UnityEditor.Progress.Status.Succeeded;
            }
            catch (OperationCanceledException)
            {
                status = UnityEditor.Progress.Status.Canceled;
                Debug.Log("[MochieShaderUpgrader] Animation clip upgrade cancelled by user.");
            }
            catch (Exception exception)
            {
                status = UnityEditor.Progress.Status.Failed;
                Debug.LogError("[MochieShaderUpgrader] Animation clip upgrade failed: " + exception);
            }
            finally
            {
                FinishProgress(progressId, status);
                cancellation.Dispose();
                _running = false;
                InvalidateVariantIndex();
            }
        }

        private sealed class UpgradeMap
        {
            internal readonly HashSet<string> OldShaderGuids = new(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, VersionedShaderInfo> VersionedByGuid =
                new(StringComparer.OrdinalIgnoreCase);

            internal bool IsRelevant(string shaderGuid) =>
                !string.IsNullOrEmpty(shaderGuid) &&
                (OldShaderGuids.Contains(shaderGuid) || VersionedByGuid.ContainsKey(shaderGuid));
        }

        private sealed class VersionedShaderInfo
        {
            internal VersionedShaderInfo(int[] steps, int currentVersion)
            {
                Steps = steps;
                CurrentVersion = currentVersion;
            }

            internal int[] Steps { get; }
            internal int CurrentVersion { get; }
        }

        private sealed class MaterialFileInfo
        {
            internal string Guid = string.Empty;
            internal string AssetPath = string.Empty;
            internal string ShaderGuid = string.Empty;
            internal string ParentGuid = string.Empty;
            internal bool Readable;
            internal bool HasVersion;
            internal int Version;
        }
    }
}
#endif
