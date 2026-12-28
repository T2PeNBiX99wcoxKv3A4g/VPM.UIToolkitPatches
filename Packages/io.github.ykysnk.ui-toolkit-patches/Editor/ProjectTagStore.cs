using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>Public snapshot of a project tag definition.</summary>
    internal sealed class ProjectTagInfo
    {
        public string Id { get; }
        public string Name { get; }
        public Color Color { get; }

        public ProjectTagInfo(string id, string name, Color color)
        {
            Id = id;
            Name = name;
            Color = color;
        }
    }

    /// <summary>
    ///     Persistent project tag definitions and per-asset tag assignments, stored per Unity project in EditorPrefs.
    ///     Assignments are keyed by asset GUID so tags follow renamed or moved assets.
    /// </summary>
    internal static class ProjectTagStore
    {
        private const string PrefsPrefix =
            "io.github.ykysnk.ui-toolkit-patches.project-browser.tags.";
        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();
        private static Dictionary<string, TagEntry>? _tags;
        private static Dictionary<string, HashSet<string>>? _assignmentsByGuid;

        [Serializable]
        private sealed class TagEntry
        {
            public string id = string.Empty;
            public string name = string.Empty;
            public float r;
            public float g;
            public float b;
        }

        [Serializable]
        private sealed class AssignmentEntry
        {
            public string guid = string.Empty;
            public List<string> tagIds = new();
        }

        [Serializable]
        private sealed class Collection
        {
            public List<TagEntry> tags = new();
            public List<AssignmentEntry> assignments = new();
        }

        private static string PrefsKey => PrefsPrefix + ProjectRoot.GetHashCode();

        private static void EnsureLoaded()
        {
            if (_tags != null && _assignmentsByGuid != null) return;
            _tags = new Dictionary<string, TagEntry>(StringComparer.Ordinal);
            _assignmentsByGuid = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            try
            {
                var json = EditorPrefs.GetString(PrefsKey, string.Empty);
                if (string.IsNullOrEmpty(json)) return;
                var collection = JsonUtility.FromJson<Collection>(json);
                if (collection?.tags != null)
                {
                    foreach (var tag in collection.tags)
                    {
                        if (tag == null || string.IsNullOrEmpty(tag.id) || string.IsNullOrEmpty(tag.name)) continue;
                        _tags[tag.id] = tag;
                    }
                }

                if (collection?.assignments != null)
                {
                    foreach (var assignment in collection.assignments)
                    {
                        if (assignment == null || string.IsNullOrEmpty(assignment.guid) ||
                            assignment.tagIds == null) continue;
                        var set = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var tagId in assignment.tagIds)
                        {
                            if (!string.IsNullOrEmpty(tagId) && _tags.ContainsKey(tagId)) set.Add(tagId);
                        }

                        if (set.Count > 0) _assignmentsByGuid[assignment.guid] = set;
                    }
                }
            }
            catch (Exception)
            {
                _tags.Clear();
                _assignmentsByGuid.Clear();
            }
        }

        private static void Save()
        {
            EnsureLoaded();
            var collection = new Collection();
            foreach (var tag in _tags!.Values)
            {
                collection.tags.Add(new TagEntry
                {
                    id = tag.id,
                    name = tag.name,
                    r = tag.r,
                    g = tag.g,
                    b = tag.b
                });
            }

            foreach (var pair in _assignmentsByGuid!)
            {
                if (pair.Value.Count == 0) continue;
                collection.assignments.Add(new AssignmentEntry
                {
                    guid = pair.Key,
                    tagIds = pair.Value.ToList()
                });
            }

            try
            {
                EditorPrefs.SetString(PrefsKey, JsonUtility.ToJson(collection));
            }
            catch (Exception)
            {
                // Saving tags is best-effort.
            }
        }

        internal static List<ProjectTagInfo> GetTags()
        {
            EnsureLoaded();
            return _tags!.Values
                .Select(tag => new ProjectTagInfo(tag.id, tag.name, new Color(tag.r, tag.g, tag.b, 1f)))
                .OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static ProjectTagInfo? FindTag(string tagId)
        {
            if (string.IsNullOrEmpty(tagId)) return null;
            EnsureLoaded();
            if (!_tags!.TryGetValue(tagId, out var tag)) return null;
            return new ProjectTagInfo(tag.id, tag.name, new Color(tag.r, tag.g, tag.b, 1f));
        }

        internal static List<ProjectTagInfo> GetTagsForGuid(string guid)
        {
            var result = new List<ProjectTagInfo>();
            if (string.IsNullOrEmpty(guid)) return result;
            EnsureLoaded();
            if (!_assignmentsByGuid!.TryGetValue(guid, out var ids)) return result;
            foreach (var id in ids)
            {
                if (!_tags!.TryGetValue(id, out var tag)) continue;
                result.Add(new ProjectTagInfo(tag.id, tag.name, new Color(tag.r, tag.g, tag.b, 1f)));
            }

            result.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        internal static List<string> GetGuidsForTag(string tagId)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(tagId)) return result;
            EnsureLoaded();
            foreach (var pair in _assignmentsByGuid!)
            {
                if (pair.Value.Contains(tagId)) result.Add(pair.Key);
            }

            return result;
        }

        internal static bool IsAssigned(string guid, string tagId)
        {
            if (string.IsNullOrEmpty(guid) || string.IsNullOrEmpty(tagId)) return false;
            EnsureLoaded();
            return _assignmentsByGuid!.TryGetValue(guid, out var ids) && ids.Contains(tagId);
        }

        internal static bool SetAssigned(string guid, string tagId, bool assigned)
        {
            if (string.IsNullOrEmpty(guid) || string.IsNullOrEmpty(tagId)) return false;
            EnsureLoaded();
            if (!_tags!.ContainsKey(tagId)) return false;
            if (!_assignmentsByGuid!.TryGetValue(guid, out var ids))
            {
                ids = new HashSet<string>(StringComparer.Ordinal);
                _assignmentsByGuid[guid] = ids;
            }

            var changed = assigned ? ids.Add(tagId) : ids.Remove(tagId);
            if (ids.Count == 0) _assignmentsByGuid.Remove(guid);
            if (changed) Save();
            return changed;
        }

        internal static ProjectTagInfo? AddTag(string name, Color color)
        {
            name = (name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name)) return null;
            EnsureLoaded();
            if (_tags!.Values.Any(tag => string.Equals(tag.name, name, StringComparison.OrdinalIgnoreCase)))
                return null;
            color.a = 1f;
            var entry = new TagEntry
            {
                id = Guid.NewGuid().ToString("N"),
                name = name,
                r = color.r,
                g = color.g,
                b = color.b
            };
            _tags[entry.id] = entry;
            Save();
            return new ProjectTagInfo(entry.id, entry.name, new Color(entry.r, entry.g, entry.b, 1f));
        }

        internal static bool DeleteTag(string tagId)
        {
            if (string.IsNullOrEmpty(tagId)) return false;
            EnsureLoaded();
            if (!_tags!.Remove(tagId)) return false;
            foreach (var guid in _assignmentsByGuid!.Keys.ToList())
            {
                var ids = _assignmentsByGuid[guid];
                ids.Remove(tagId);
                if (ids.Count == 0) _assignmentsByGuid.Remove(guid);
            }

            Save();
            return true;
        }

        internal static bool UpdateTagColor(string tagId, Color color)
        {
            if (string.IsNullOrEmpty(tagId)) return false;
            EnsureLoaded();
            if (!_tags!.TryGetValue(tagId, out var tag)) return false;
            color.a = 1f;
            if (Mathf.Approximately(tag.r, color.r) && Mathf.Approximately(tag.g, color.g) &&
                Mathf.Approximately(tag.b, color.b)) return false;
            tag.r = color.r;
            tag.g = color.g;
            tag.b = color.b;
            Save();
            return true;
        }
    }
}
