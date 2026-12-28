using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     Stores user-defined asset marker colors per Unity project in EditorPrefs. Marker colors are keyed by asset GUID
    ///     and are rendered by the rewritten Project Browser as list row tints and grid icon tints.
    /// </summary>
    internal static class ProjectAssetMarkerStore
    {
        private const string PrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.asset-markers.";
        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();
        private static Dictionary<string, Color>? _cache;

        [Serializable]
        private sealed class Entry
        {
            public string guid = string.Empty;
            public float r;
            public float g;
            public float b;
            public float a = 1f;
        }

        [Serializable]
        private sealed class Collection
        {
            public Entry[] items = Array.Empty<Entry>();
        }

        private static string PrefsKey => PrefsPrefix + ProjectRoot.GetHashCode();

        internal static Dictionary<string, Color> LoadAll()
        {
            var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
            foreach (var pair in EnsureCache()) colors[pair.Key] = pair.Value;
            return colors;
        }

        internal static bool TryGetColor(string guid, out Color color)
        {
            if (string.IsNullOrEmpty(guid))
            {
                color = default;
                return false;
            }

            return EnsureCache().TryGetValue(guid, out color);
        }

        internal static bool SetColors(IEnumerable<string> guids, Color color)
        {
            if (guids == null) return false;
            color.a = 1f;
            var cache = EnsureCache();
            var changed = false;
            foreach (var guid in guids)
            {
                if (string.IsNullOrEmpty(guid)) continue;
                if (cache.TryGetValue(guid, out var existing) && existing == color) continue;
                cache[guid] = color;
                changed = true;
            }

            if (changed) Save(cache);
            return changed;
        }

        internal static bool Remove(IEnumerable<string> guids)
        {
            if (guids == null) return false;
            var cache = EnsureCache();
            var changed = false;
            foreach (var guid in guids)
            {
                if (string.IsNullOrEmpty(guid)) continue;
                changed |= cache.Remove(guid);
            }

            if (changed) Save(cache);
            return changed;
        }

        private static Dictionary<string, Color> EnsureCache()
        {
            if (_cache != null) return _cache;
            _cache = new Dictionary<string, Color>(StringComparer.Ordinal);
            try
            {
                var json = EditorPrefs.GetString(PrefsKey, string.Empty);
                if (string.IsNullOrEmpty(json)) return _cache;
                var collection = JsonUtility.FromJson<Collection>(json);
                if (collection?.items == null) return _cache;
                foreach (var entry in collection.items)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.guid)) continue;
                    _cache[entry.guid] = new Color(entry.r, entry.g, entry.b, entry.a <= 0f ? 1f : entry.a);
                }
            }
            catch (Exception)
            {
                // Malformed stored marker data simply starts with no markers.
            }

            return _cache;
        }

        private static void Save(Dictionary<string, Color> cache)
        {
            var entries = new List<Entry>(cache.Count);
            foreach (var pair in cache)
            {
                entries.Add(new Entry
                {
                    guid = pair.Key,
                    r = pair.Value.r,
                    g = pair.Value.g,
                    b = pair.Value.b,
                    a = 1f
                });
            }

            try
            {
                EditorPrefs.SetString(PrefsKey,
                    JsonUtility.ToJson(new Collection { items = entries.ToArray() }));
            }
            catch (Exception)
            {
                // Saving markers is best-effort.
            }
        }
    }
}
