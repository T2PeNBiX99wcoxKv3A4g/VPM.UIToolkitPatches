using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     UI Toolkit replacement for Unity's native Console window. Reads Unity's own log entries through the
    ///     internal <c>LogEntries</c> API so collapse merging, type filters and the existing log history keep working.
    /// </summary>
    internal sealed class ConsoleRewriteView
    {
        private const string UxmlGuid = "6610f509d711456d9ba71706f14b8578";

        private const int CollapseFlag = 1;
        private const int ClearOnPlayFlag = 2;
        private const int ErrorPauseFlag = 4;
        private const int LogLevelLogFlag = 128;
        private const int LogLevelWarningFlag = 256;
        private const int LogLevelErrorFlag = 512;
        private const int ClearOnBuildFlag = 2048;
        private const int ClearOnRecompileFlag = 4096;

        private const int MaxFormattedLines = 200;
        private const int MaxDisplayedLines = 120;

        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();

        private static readonly Type? ConsoleWindowType =
            ReflectionUtils.FindType("UnityEditor.ConsoleWindow");
        private static readonly Type? LogEntriesType =
            ReflectionUtils.FindType("UnityEditor.LogEntries");
        private static readonly Type? LogEntryType =
            ReflectionUtils.FindType("UnityEditor.LogEntry");

        private static readonly Dictionary<EditorWindow, ConsoleRewriteView> Views = new();

        private delegate int StartGettingEntriesDelegate();
        private delegate void EndGettingEntriesDelegate();
        private delegate int GetCountDelegate();
        private delegate int GetEntryCountDelegate(int row);
        private delegate void GetLinesDelegate(int row, int numberOfLines, out int mode, out string text);
        private delegate void GetCountsByTypeDelegate(out int errorCount, out int warningCount, out int logCount);
        private delegate void SetConsoleFlagDelegate(int flag, bool value);
        private delegate int GetConsoleFlagsDelegate();
        private delegate void ClearDelegate();
        private delegate void OpenFileDelegate(string filePath, int line, int column);
        private delegate Texture2D? GetIconForErrorModeDelegate(int mode, bool large);
        private delegate bool GetConsoleErrorPauseDelegate();
        private delegate void SetConsoleErrorPauseDelegate(bool enabled);

        private static readonly StartGettingEntriesDelegate? StartEntries =
            CreateDelegate<StartGettingEntriesDelegate>(LogEntriesType, "StartGettingEntries");
        private static readonly EndGettingEntriesDelegate? EndEntries =
            CreateDelegate<EndGettingEntriesDelegate>(LogEntriesType, "EndGettingEntries");
        private static readonly GetCountDelegate? GetLogCount =
            CreateDelegate<GetCountDelegate>(LogEntriesType, "GetCount");
        private static readonly GetEntryCountDelegate? GetEntryCount =
            CreateDelegate<GetEntryCountDelegate>(LogEntriesType, "GetEntryCount", typeof(int));
        private static readonly GetLinesDelegate? GetLinesAndMode =
            CreateDelegate<GetLinesDelegate>(LogEntriesType, "GetLinesAndModeFromEntryInternal",
                typeof(int), typeof(int), typeof(int).MakeByRefType(), typeof(string).MakeByRefType());
        private static readonly GetCountsByTypeDelegate? GetCountsByType =
            CreateDelegate<GetCountsByTypeDelegate>(LogEntriesType, "GetCountsByType",
                typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType());
        private static readonly SetConsoleFlagDelegate? SetConsoleFlag =
            CreateDelegate<SetConsoleFlagDelegate>(LogEntriesType, "SetConsoleFlag", typeof(int), typeof(bool));
        private static readonly GetConsoleFlagsDelegate? GetConsoleFlags =
            CreateDelegate<GetConsoleFlagsDelegate>(LogEntriesType, "get_consoleFlags");
        private static readonly ClearDelegate? ClearLogEntries =
            CreateDelegate<ClearDelegate>(LogEntriesType, "Clear");
        private static readonly OpenFileDelegate? OpenLogFile =
            CreateDelegate<OpenFileDelegate>(LogEntriesType, "OpenFileOnSpecificLineAndColumn",
                typeof(string), typeof(int), typeof(int));
        private static readonly GetIconForErrorModeDelegate? GetIconForErrorMode =
            CreateDelegate<GetIconForErrorModeDelegate>(ConsoleWindowType, "GetIconForErrorMode",
                typeof(int), typeof(bool));
        private static readonly GetConsoleErrorPauseDelegate? GetConsoleErrorPause =
            CreateDelegate<GetConsoleErrorPauseDelegate>(ConsoleWindowType, "GetConsoleErrorPause");
        private static readonly SetConsoleErrorPauseDelegate? SetConsoleErrorPause =
            CreateDelegate<SetConsoleErrorPauseDelegate>(ConsoleWindowType, "SetConsoleErrorPause",
                typeof(bool));

        private static readonly Regex StackAtRegex = new(@"\(at\s+(?<path>[^)]+?):(?<line>\d+)\)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex StackInRegex = new(
            @"\bin\s+(?<path>(?:[A-Za-z]:)?[^:\r\n]+?\.(?:cs|js|boo)):(?<line>\d+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex CompilerFileRegex = new(
            @"(?<path>(?:[A-Za-z]:)?[^\s:\r\n()\[\]][^\r\n:()\[\]]*?\.(?:cs|js|boo))\((?<line>\d+),(?<col>\d+)\):",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex GenericFileRegex = new(
            @"(?<path>(?:Assets|Packages|Library|\.{0,2}[\\/])[^\s:()]+?\.(?:cs|js|boo|uxml|uss|shader|hlsl|cginc|compute)):(?<line>\d+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly EditorWindow _window;
        private readonly VisualElement _overlay;
        private readonly Button _clearButton;
        private readonly Button _clearMenuButton;
        private readonly Button _collapseButton;
        private readonly Button _errorPauseButton;
        private readonly Button _editorButton;
        private readonly TextField _searchField;
        private readonly Button _searchClearButton;
        private readonly Button _logCountButton;
        private readonly Button _warningCountButton;
        private readonly Button _errorCountButton;
        private readonly Image _logCountIcon;
        private readonly Image _warningCountIcon;
        private readonly Image _errorCountIcon;
        private readonly Label _logCountLabel;
        private readonly Label _warningCountLabel;
        private readonly Label _errorCountLabel;
        private readonly ScrollView _logScroll;
        private readonly VisualElement _logRows;
        private readonly Label _emptyLabel;
        private readonly Dictionary<int, (Texture2D? Icon, ConsoleSeverity Severity)> _iconCache = new();
        private readonly List<ConsoleLogItem> _items = new();
        private List<ConsoleLogItem> _filteredItems = new();
        private Texture2D? _infoIcon;
        private Texture2D? _warnIcon;
        private Texture2D? _errorIcon;
        private string _searchText = string.Empty;
        private int _errorCount;
        private int _warningCount;
        private int _logCount;
        private int _lastLogCount = -1;
        private volatile bool _logsDirty = true;
        private bool _disposed;
        private VisualElement? _selectedRow;

        private enum ConsoleSeverity
        {
            Log,
            Warning,
            Error
        }

        private sealed class ConsoleLogItem
        {
            public int RowIndex;
            public int Count = 1;
            public int Mode;
            public int RawMode;
            public int InstanceId;
            public Object? Context;
            public string Formatted = string.Empty;
            public string SearchText = string.Empty;
            public string File = string.Empty;
            public int Line;
            public int Column;
            public Texture2D? Icon;
            public ConsoleSeverity Severity;
            public bool IsCompilerOrImport;
            public List<ConsoleLogLine>? ParsedLines;
        }

        private sealed class ConsoleLogLine
        {
            public string Text = string.Empty;
            public string RichText = string.Empty;
            public string? OpenPath;
            public int Line;
            public int Column;
        }

        private ConsoleRewriteView(EditorWindow window)
        {
            _window = window;
            if (LogEntriesType == null || LogEntryType == null)
                throw new InvalidOperationException("Unity Console log APIs are unavailable.");

            var template = EditorUiAssets.InstantiateByGuid(UxmlGuid);
            if (template == null)
                throw new InvalidOperationException("ConsoleWindow.uxml not found for GUID " + UxmlGuid);
            _overlay = template;
            var root = _overlay;
            root.UILocalize(false);

            _clearButton = root.Q<Button>("clearButton")!;
            _clearButton.tooltip = "label.console.clear_tooltip".S();
            _clearButton.clicked += ClearLogs;
            _clearMenuButton = root.Q<Button>("clearMenuButton")!;
            AttachArrowIcon(_clearMenuButton, "utkp-console-arrow-icon");
            _clearMenuButton.tooltip = "label.console.clear_menu_tooltip".S();
            _clearMenuButton.clicked += ShowClearMenu;
            _collapseButton = root.Q<Button>("collapseButton")!;
            _collapseButton.tooltip = "label.console.collapse_tooltip".S();
            _collapseButton.clicked += ToggleCollapse;
            _errorPauseButton = root.Q<Button>("errorPauseButton")!;
            _errorPauseButton.tooltip = "label.console.error_pause_tooltip".S();
            _errorPauseButton.clicked += ToggleErrorPause;
            _editorButton = root.Q<Button>("editorButton")!;
            _editorButton.text = "label.console.editor".S() + " \u25BE";
            _editorButton.tooltip = "label.console.editor_tooltip".S();
            _editorButton.clicked += ShowEditorMenu;

            var searchIcon = root.Q<Image>("searchIcon")!;
            searchIcon.image = EditorGUIUtility.IconContent("Search Icon").image;
            searchIcon.scaleMode = ScaleMode.ScaleToFit;
            _searchField = root.Q<TextField>("searchField")!;
            _searchField.tooltip = "label.console.search_tooltip".S();
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                UpdateToolbarStates();
                ApplyFilter();
            });
            _searchClearButton = root.Q<Button>("searchClearButton")!;
            AttachEmbeddedIcon(_searchClearButton, "clear", "utkp-console-embedded-icon");
            _searchClearButton.tooltip = "label.console.search_clear_tooltip".S();
            _searchClearButton.clicked += () =>
            {
                _searchField.SetValueWithoutNotify(string.Empty);
                _searchText = string.Empty;
                UpdateToolbarStates();
                ApplyFilter();
            };

            _infoIcon = ResolveSeverityIcon(4);
            _warnIcon = ResolveSeverityIcon(128);
            _errorIcon = ResolveSeverityIcon(1);

            _logCountButton = root.Q<Button>("logCountButton")!;
            _warningCountButton = root.Q<Button>("warningCountButton")!;
            _errorCountButton = root.Q<Button>("errorCountButton")!;
            _logCountIcon = root.Q<Image>("logCountIcon")!;
            _warningCountIcon = root.Q<Image>("warningCountIcon")!;
            _errorCountIcon = root.Q<Image>("errorCountIcon")!;
            _logCountLabel = root.Q<Label>("logCountLabel")!;
            _warningCountLabel = root.Q<Label>("warningCountLabel")!;
            _errorCountLabel = root.Q<Label>("errorCountLabel")!;
            _logCountIcon.image = _infoIcon;
            _warningCountIcon.image = _warnIcon;
            _errorCountIcon.image = _errorIcon;
            _logCountIcon.scaleMode = ScaleMode.ScaleToFit;
            _warningCountIcon.scaleMode = ScaleMode.ScaleToFit;
            _errorCountIcon.scaleMode = ScaleMode.ScaleToFit;
            _logCountButton.tooltip = "label.console.log_filter_tooltip".S();
            _warningCountButton.tooltip = "label.console.warning_filter_tooltip".S();
            _errorCountButton.tooltip = "label.console.error_filter_tooltip".S();
            _logCountButton.clicked += () => ToggleLogLevel(LogLevelLogFlag);
            _warningCountButton.clicked += () => ToggleLogLevel(LogLevelWarningFlag);
            _errorCountButton.clicked += () => ToggleLogLevel(LogLevelErrorFlag);

            _emptyLabel = root.Q<Label>("emptyLabel")!;
            _logScroll = root.Q<ScrollView>("logScroll")!;
            _logRows = root.Q<VisualElement>("logRows")!;

            var windowRoot = _window.rootVisualElement;
            for (var i = windowRoot.childCount - 1; i >= 0; i--)
            {
                var child = windowRoot[i];
                if (child.name == "utkp-console-rewrite") child.RemoveFromHierarchy();
            }

            windowRoot.Insert(0, _overlay);
            _overlay.RegisterCallback<DetachFromPanelEvent>(OnDetachedFromPanel);
            _overlay.schedule.Execute(PollLogs).Every(150);
            Application.logMessageReceived += OnLogMessageReceived;
            Application.logMessageReceivedThreaded += OnLogMessageReceivedThreaded;
            ReloadLogs();
        }

        internal static bool EnsureAttached(EditorWindow window)
        {
            if (Views.TryGetValue(window, out var existing))
            {
                if (existing._overlay.panel != null) return true;
                existing.Dispose();
            }

            try
            {
                var view = new ConsoleRewriteView(window);
                Views[window] = view;
                return true;
            }
            catch (Exception exception)
            {
                var root = window.rootVisualElement;
                for (var i = root.childCount - 1; i >= 0; i--)
                {
                    var child = root[i];
                    if (child.name == "utkp-console-rewrite") child.RemoveFromHierarchy();
                }

                Debug.LogWarning(
                    "UI Toolkit Patches: Console rewrite could not start; using the native Console window. " + exception);
                return false;
            }
        }

        internal static void DisposeAll()
        {
            if (Views.Count == 0) return;
            var views = new List<ConsoleRewriteView>(Views.Values);
            Views.Clear();
            foreach (var view in views) view.Dispose();
        }

        private static T? CreateDelegate<T>(Type? type, string methodName, params Type[] parameterTypes)
            where T : Delegate
        {
            if (type == null) return null;
            try
            {
                return ReflectionWrapper.GetDelegate<T>(type, methodName, parameterTypes);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string NormalizeOpenPath(string raw)
        {
            var path = raw.Trim().Trim('"').TrimStart('(').TrimEnd(')');
            if (path.StartsWith("at ", StringComparison.OrdinalIgnoreCase)) path = path.Substring(3).Trim();
            path = path.Replace('\\', '/');
            if (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            if (!Path.IsPathRooted(path))
            {
                var candidate = Path.GetFullPath(Path.Combine(ProjectRoot, path)).Replace('\\', '/');
                if (File.Exists(candidate)) return candidate;
            }

            return path;
        }

        private static bool IsCompilerOrImportMode(int rawMode)
        {
            return (rawMode & (64 | 2048 | 4096)) != 0;
        }

        private static string BuildSearchText(string formatted, string file)
        {
            return (formatted + "\n" + file).ToLowerInvariant();
        }

        private void OnDetachedFromPanel(DetachFromPanelEvent evt)
        {
            if (_disposed) return;
            DisposeInternal(false);
        }

        private void Dispose()
        {
            if (_disposed) return;
            DisposeInternal(true);
        }

        private void DisposeInternal(bool removeOverlay)
        {
            if (_disposed) return;
            _disposed = true;
            Application.logMessageReceived -= OnLogMessageReceived;
            Application.logMessageReceivedThreaded -= OnLogMessageReceivedThreaded;
            if (Views.TryGetValue(_window, out var view) && ReferenceEquals(view, this)) Views.Remove(_window);
            if (removeOverlay)
            {
                try
                {
                    _overlay.RemoveFromHierarchy();
                }
                catch (Exception)
                {
                    // The window may already be closing.
                }
            }
        }

        private void OnLogMessageReceived(string condition, string stackTrace, LogType type)
        {
            _logsDirty = true;
        }

        private void OnLogMessageReceivedThreaded(string condition, string stackTrace, LogType type)
        {
            _logsDirty = true;
        }

        private void PollLogs()
        {
            if (_disposed || LogEntriesType == null) return;
            var count = -1;
            try
            {
                if (GetLogCount != null) count = GetLogCount();
            }
            catch (Exception)
            {
                // Ignore transient log store access failures.
            }

            if (!_logsDirty && count == _lastLogCount) return;
            ReloadLogs();
        }

        private void ReloadLogs()
        {
            if (_disposed || LogEntriesType == null || LogEntryType == null) return;
            _logsDirty = false;
            var items = new List<ConsoleLogItem>();
            var errorCount = 0;
            var warningCount = 0;
            var logCount = 0;
            var started = false;
            try
            {
                if (StartEntries != null)
                {
                    StartEntries();
                    started = true;
                }

                var count = GetLogCount != null ? GetLogCount() : 0;
                _lastLogCount = count;
                var entry = ReflectionUtils.Instantiate<object>(LogEntryType);
                if (entry != null)
                {
                    for (var row = 0; row < count; row++)
                    {
                        var got = Reflect.For(LogEntriesType).Method("GetEntryInternal", row, entry)
                            .TryInvoke(out var result) && result is bool ok && ok;
                        if (!got) continue;

                        var entryAccess = Reflect.For(entry);
                        entryAccess.Field("message").TryGet<string>(out var message);
                        entryAccess.Field("file").TryGet<string>(out var file);
                        entryAccess.Field("line").TryGet<int>(out var line);
                        entryAccess.Field("column").TryGet<int>(out var column);
                        entryAccess.Field("mode").TryGet<int>(out var rawMode);
                        entryAccess.Field("instanceID").TryGet<int>(out var instanceId);
                        message ??= string.Empty;
                        file ??= string.Empty;

                        var mode = rawMode;
                        var formatted = string.Empty;
                        if (GetLinesAndMode != null)
                        {
                            try
                            {
                                GetLinesAndMode(row, MaxFormattedLines, out var linesMode, out var linesText);
                                if (linesMode != 0) mode = linesMode;
                                if (!string.IsNullOrEmpty(linesText)) formatted = linesText;
                            }
                            catch (Exception)
                            {
                                // Fall back to the raw entry below.
                            }
                        }

                        if (string.IsNullOrEmpty(formatted)) formatted = message;
                        var entryCount = 1;
                        if (GetEntryCount != null)
                        {
                            try
                            {
                                entryCount = Mathf.Max(1, GetEntryCount(row));
                            }
                            catch (Exception)
                            {
                                entryCount = 1;
                            }
                        }

                        var compilerOrImport = IsCompilerOrImportMode(rawMode);
                        Object? context = null;
                        if (instanceId != 0 && !compilerOrImport)
                        {
                            try
                            {
                                context = EditorUtility.InstanceIDToObject(instanceId);
                            }
                            catch (Exception)
                            {
                                context = null;
                            }
                        }

                        var resolved = ResolveIcon(mode);
                        items.Add(new ConsoleLogItem
                        {
                            RowIndex = row,
                            Count = entryCount,
                            Mode = mode,
                            RawMode = rawMode,
                            InstanceId = instanceId,
                            Context = context,
                            Formatted = formatted,
                            SearchText = BuildSearchText(formatted, file),
                            File = file,
                            Line = line,
                            Column = column,
                            Icon = resolved.Icon,
                            Severity = resolved.Severity,
                            IsCompilerOrImport = compilerOrImport
                        });
                    }
                }

                if (GetCountsByType != null)
                {
                    try
                    {
                        GetCountsByType(out errorCount, out warningCount, out logCount);
                    }
                    catch (Exception)
                    {
                        errorCount = -1;
                    }
                }

                if (errorCount < 0 || (errorCount == 0 && warningCount == 0 && logCount == 0 && items.Count > 0))
                {
                    errorCount = 0;
                    warningCount = 0;
                    logCount = 0;
                    foreach (var item in items)
                    {
                        if (item.Severity == ConsoleSeverity.Error) errorCount += item.Count;
                        else if (item.Severity == ConsoleSeverity.Warning) warningCount += item.Count;
                        else logCount += item.Count;
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("UI Toolkit Patches: Failed to read Console logs. " + exception.Message);
            }
            finally
            {
                if (started && EndEntries != null)
                {
                    try
                    {
                        EndEntries();
                    }
                    catch (Exception)
                    {
                        // Ignore cleanup errors from the native log store.
                    }
                }
            }

            _items.Clear();
            _items.AddRange(items);
            _errorCount = errorCount;
            _warningCount = warningCount;
            _logCount = logCount;
            UpdateToolbarStates();
            ApplyFilter();
        }

        private (Texture2D? Icon, ConsoleSeverity Severity) ResolveIcon(int mode)
        {
            if (_iconCache.TryGetValue(mode, out var cached)) return cached;
            Texture2D? icon = null;
            try
            {
                if (GetIconForErrorMode != null) icon = GetIconForErrorMode(mode, false);
            }
            catch (Exception)
            {
                icon = null;
            }

            var severity = ConsoleSeverity.Log;
            if (icon != null)
            {
                var iconName = icon.name.ToLowerInvariant();
                if (iconName.Contains("error")) severity = ConsoleSeverity.Error;
                else if (iconName.Contains("warn")) severity = ConsoleSeverity.Warning;
            }
            else
            {
                icon = severity == ConsoleSeverity.Error ? _errorIcon :
                    severity == ConsoleSeverity.Warning ? _warnIcon : _infoIcon;
            }

            var result = (icon, severity);
            _iconCache[mode] = result;
            return result;
        }

        private Texture2D? ResolveSeverityIcon(int mode)
        {
            try
            {
                if (GetIconForErrorMode != null) return GetIconForErrorMode(mode, false);
            }
            catch (Exception)
            {
                // Fall back to built-in icon names below.
            }

            return mode == 128
                ? EditorGUIUtility.IconContent("console.warnicon.sml").image as Texture2D
                : mode == 1
                    ? EditorGUIUtility.IconContent("console.erroricon.sml").image as Texture2D
                    : EditorGUIUtility.IconContent("console.infoicon.sml").image as Texture2D;
        }

        private static void AttachArrowIcon(Button button, string iconClass)
        {
            var icon = new Image
            {
                image = EditorGUIUtility.IconContent("Dropdown").image,
                pickingMode = PickingMode.Ignore,
                scaleMode = ScaleMode.ScaleToFit
            };
            icon.AddToClassList(iconClass);
            button.Add(icon);
        }

        private static void AttachEmbeddedIcon(Button button, string iconName, string iconClass)
        {
            var icon = new Image
            {
                image = EditorGUIUtility.IconContent(iconName).image,
                pickingMode = PickingMode.Ignore,
                scaleMode = ScaleMode.ScaleToFit
            };
            icon.AddToClassList(iconClass);
            button.Add(icon);
        }

        private int CurrentFlags()
        {
            try
            {
                if (GetConsoleFlags != null) return GetConsoleFlags();
            }
            catch (Exception)
            {
                // Use conservative defaults below.
            }

            return CollapseFlag | LogLevelLogFlag | LogLevelWarningFlag | LogLevelErrorFlag;
        }

        private void SetFlag(int flag, bool value)
        {
            try
            {
                SetConsoleFlag?.Invoke(flag, value);
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ConsoleRewriteView), "Failed to update Console flag: " + exception.Message);
            }

            _logsDirty = true;
            ReloadLogs();
            UpdateToolbarStates();
            _window.Repaint();
        }

        private void ClearLogs()
        {
            try
            {
                ClearLogEntries?.Invoke();
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ConsoleRewriteView), "Failed to clear Console logs: " + exception.Message);
            }

            _logsDirty = true;
            ReloadLogs();
            _window.Repaint();
        }

        private void ToggleCollapse()
        {
            SetFlag(CollapseFlag, (CurrentFlags() & CollapseFlag) == 0);
        }

        private void ToggleErrorPause()
        {
            var enabled = false;
            try
            {
                if (GetConsoleErrorPause != null) enabled = GetConsoleErrorPause();
                else enabled = (CurrentFlags() & ErrorPauseFlag) != 0;
                SetConsoleErrorPause?.Invoke(!enabled);
            }
            catch (Exception)
            {
                // Error pause can be unavailable outside play mode; keep the click harmless.
            }

            UpdateToolbarStates();
            _window.Repaint();
        }

        private void ToggleLogLevel(int flag)
        {
            SetFlag(flag, (CurrentFlags() & flag) == 0);
        }

        private void ShowClearMenu()
        {
            var flags = CurrentFlags();
            var menu = new GenericDropdownMenu();
            menu.AddItem("label.console.clear".S(), false, ClearLogs);
            menu.AddItem("label.console.clear_on_play".S(), (flags & ClearOnPlayFlag) != 0,
                () => SetFlag(ClearOnPlayFlag, (CurrentFlags() & ClearOnPlayFlag) == 0));
            menu.AddItem("label.console.clear_on_build".S(), (flags & ClearOnBuildFlag) != 0,
                () => SetFlag(ClearOnBuildFlag, (CurrentFlags() & ClearOnBuildFlag) == 0));
            menu.AddItem("label.console.clear_on_recompile".S(), (flags & ClearOnRecompileFlag) != 0,
                () => SetFlag(ClearOnRecompileFlag, (CurrentFlags() & ClearOnRecompileFlag) == 0));
            var bounds = _clearMenuButton.worldBound;
            menu.DropDown(bounds, _clearMenuButton, anchored: true);
        }

        private void ShowEditorMenu()
        {
            if (ConsoleWindowType == null) return;
            var menu = new GenericMenu();
            try
            {
                Reflect.For(_window).Method("AddStackTraceLoggingMenu", menu).TryInvoke(out _);
            }
            catch (Exception)
            {
                // The native menu is optional.
            }

            if (menu.GetItemCount() == 0) return;
            _overlay.schedule.Execute(() =>
            {
                if (!_disposed) menu.ShowAsContext();
            });
        }

        private void UpdateToolbarStates()
        {
            if (_disposed) return;
            var flags = CurrentFlags();
            var collapse = (flags & CollapseFlag) != 0;
            _collapseButton.EnableInClassList("utkp-console-toggle--active", collapse);
            var errorPause = false;
            try
            {
                errorPause = GetConsoleErrorPause != null
                    ? GetConsoleErrorPause()
                    : (flags & ErrorPauseFlag) != 0;
            }
            catch (Exception)
            {
                errorPause = false;
            }

            _errorPauseButton.EnableInClassList("utkp-console-toggle--active", errorPause);
            _logCountButton.EnableInClassList("utkp-console-count-button--off", (flags & LogLevelLogFlag) == 0);
            _warningCountButton.EnableInClassList("utkp-console-count-button--off",
                (flags & LogLevelWarningFlag) == 0);
            _errorCountButton.EnableInClassList("utkp-console-count-button--off",
                (flags & LogLevelErrorFlag) == 0);
            _logCountLabel.text = _logCount.ToString();
            _warningCountLabel.text = _warningCount.ToString();
            _errorCountLabel.text = _errorCount.ToString();
            _searchClearButton.EnableInClassList("utkp-console-hidden", string.IsNullOrEmpty(_searchField.value));
        }

        private void ApplyFilter()
        {
            if (_disposed) return;
            var terms = _searchText
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(term => term.ToLowerInvariant())
                .ToArray();
            var filtered = new List<ConsoleLogItem>();
            foreach (var item in _items)
            {
                var matches = true;
                for (var i = 0; i < terms.Length; i++)
                {
                    if (item.SearchText.Contains(terms[i], StringComparison.Ordinal)) continue;
                    matches = false;
                    break;
                }

                if (matches) filtered.Add(item);
            }

            _filteredItems = filtered;
            _selectedRow = null;
            _logRows.Clear();
            foreach (var item in _filteredItems)
            {
                var row = MakeLogRow();
                BindLogRow(row, item);
                _logRows.Add(row);
            }

            _emptyLabel.EnableInClassList("utkp-console-hidden", filtered.Count > 0);
            _emptyLabel.text = string.IsNullOrWhiteSpace(_searchText)
                ? "label.console.empty".S()
                : "label.console.no_results".S();
        }

        private VisualElement MakeLogRow()
        {
            var row = new VisualElement();
            row.AddToClassList("utkp-console-row");
            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.clickCount >= 2 && row.userData is ConsoleLogItem item)
                {
                    OpenPrimary(item);
                    return;
                }

                if (_selectedRow != null) _selectedRow.RemoveFromClassList("utkp-console-row--selected");
                _selectedRow = row;
                _selectedRow.AddToClassList("utkp-console-row--selected");
            });
            return row;
        }

        private void BindLogRow(VisualElement element, ConsoleLogItem item)
        {
            element.Clear();
            element.userData = item;
            var icon = new Image
            {
                image = item.Icon ?? _infoIcon,
                pickingMode = PickingMode.Ignore,
                scaleMode = ScaleMode.ScaleToFit
            };
            icon.AddToClassList("utkp-console-row-icon");
            element.Add(icon);

            var content = new VisualElement();
            content.AddToClassList("utkp-console-row-content");
            element.Add(content);

            var lines = item.ParsedLines ??= ParseLines(item);
            foreach (var line in lines)
            {
                var label = new Label(line.RichText)
                {
                    pickingMode = line.OpenPath != null ? PickingMode.Position : PickingMode.Ignore,
                    enableRichText = true
                };
                label.AddToClassList("utkp-console-line");
                if (line.OpenPath != null)
                {
                    var openPath = line.OpenPath;
                    var lineNumber = line.Line;
                    var column = line.Column;
                    label.AddToClassList("utkp-console-line--link");
                    label.tooltip = openPath + ":" + lineNumber;
                    label.RegisterCallback<ClickEvent>(evt =>
                    {
                        if (evt.button != 0) return;
                        OpenFileAtLine(openPath, lineNumber, column);
                        evt.StopPropagation();
                    });
                }

                content.Add(label);
            }

            if (item.Context != null)
            {
                var context = item.Context;
                var contextButton = new Button();
                contextButton.AddToClassList("utkp-console-context-button");
                var contextIcon = EditorGUIUtility.ObjectContent(context, context.GetType()).image;
                if (contextIcon != null)
                {
                    var iconElement = new Image
                    {
                        image = contextIcon,
                        pickingMode = PickingMode.Ignore,
                        scaleMode = ScaleMode.ScaleToFit
                    };
                    iconElement.AddToClassList("utkp-console-context-icon");
                    contextButton.Add(iconElement);
                }

                var objectLabel = new Label(string.IsNullOrEmpty(context.name) ? context.GetType().Name : context.name)
                {
                    pickingMode = PickingMode.Ignore
                };
                objectLabel.AddToClassList("utkp-console-context-label");
                contextButton.Add(objectLabel);
                contextButton.tooltip = "label.console.select_object_tooltip".S();
                contextButton.clicked += () => SelectAndPing(context);
                content.Add(contextButton);
            }

            if ((CurrentFlags() & CollapseFlag) != 0 && item.Count > 0)
            {
                var countLabel = new Label(item.Count.ToString()) { pickingMode = PickingMode.Ignore };
                countLabel.AddToClassList("utkp-console-count-badge");
                element.Add(countLabel);
            }
        }

        private static List<ConsoleLogLine> ParseLines(ConsoleLogItem item)
        {
            var result = new List<ConsoleLogLine>();
            if (string.IsNullOrEmpty(item.Formatted)) return result;
            var rawLines = item.Formatted.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var start = 0;
            var end = rawLines.Length;
            while (start < end && string.IsNullOrWhiteSpace(rawLines[start])) start++;
            while (end > start && string.IsNullOrWhiteSpace(rawLines[end - 1])) end--;
            for (var i = start; i < end && result.Count < MaxDisplayedLines; i++)
            {
                var rawLine = rawLines[i];
                if (string.IsNullOrEmpty(rawLine))
                {
                    result.Add(new ConsoleLogLine { Text = string.Empty, RichText = string.Empty });
                    continue;
                }

                var line = new ConsoleLogLine { Text = rawLine, RichText = rawLine };
                if (TryFindFileReference(rawLine, out var path, out var lineNumber, out var column, out var startIndex,
                        out var length))
                {
                    var openPath = NormalizeOpenPath(path);
                    line.OpenPath = openPath;
                    line.Line = lineNumber;
                    line.Column = column;
                    if (startIndex >= 0 && length > 0 && startIndex + length <= rawLine.Length)
                    {
                        line.RichText = rawLine.Substring(0, startIndex) + "<color=#6CB6FF>" + rawLine.Substring(startIndex, length) +
                                        "</color>" + rawLine.Substring(startIndex + length);
                    }
                }

                result.Add(line);
            }

            if (end - start > MaxDisplayedLines)
            {
                result.Add(new ConsoleLogLine
                {
                    Text = "...",
                    RichText = "<color=#999999>...</color>"
                });
            }

            return result;
        }

        private static bool TryFindFileReference(string line, out string path, out int lineNumber, out int column,
            out int startIndex, out int length)
        {
            Match match;
            if ((match = CompilerFileRegex.Match(line)).Success ||
                (match = StackAtRegex.Match(line)).Success ||
                (match = StackInRegex.Match(line)).Success ||
                (match = GenericFileRegex.Match(line)).Success)
            {
                var pathGroup = match.Groups["path"];
                var lineGroup = match.Groups["line"];
                var colGroup = match.Groups["col"];
                path = pathGroup.Value;
                if (!int.TryParse(lineGroup.Value, out lineNumber)) lineNumber = 1;
                column = colGroup.Success && int.TryParse(colGroup.Value, out var parsedColumn) ? parsedColumn : 1;
                startIndex = pathGroup.Index;
                length = pathGroup.Length;
                return true;
            }

            path = string.Empty;
            lineNumber = 0;
            column = 0;
            startIndex = -1;
            length = 0;
            return false;
        }

        private void OpenPrimary(ConsoleLogItem item)
        {
            if (item.Context != null)
            {
                var assetPath = AssetDatabase.GetAssetPath(item.Context);
                if (!string.IsNullOrEmpty(assetPath) && !AssetDatabase.IsValidFolder(assetPath))
                {
                    AssetDatabase.OpenAsset(item.Context);
                    return;
                }

                SelectAndPing(item.Context);
                return;
            }

            var lines = item.ParsedLines ??= ParseLines(item);
            foreach (var line in lines)
            {
                if (line.OpenPath == null) continue;
                OpenFileAtLine(line.OpenPath, line.Line, line.Column);
                return;
            }

            if (!string.IsNullOrEmpty(item.File))
                OpenFileAtLine(NormalizeOpenPath(item.File), item.Line, item.Column);
        }

        private static void OpenFileAtLine(string path, int line, int column)
        {
            try
            {
                if (OpenLogFile != null)
                {
                    OpenLogFile(path, Mathf.Max(1, line), Mathf.Max(1, column));
                    return;
                }
            }
            catch (Exception)
            {
                // Fall through to the editor file opener.
            }

            try
            {
                var normalized = path.Replace('\\', '/');
                if (InternalEditorUtility.TryOpenErrorFileFromConsole(normalized, Mathf.Max(1, line),
                        Mathf.Max(1, column)))
                    return;
            }
            catch (Exception)
            {
                // Try the external editor fallback below.
            }

            try
            {
                InternalEditorUtility.OpenFileAtLineExternal(path, Mathf.Max(1, line), Mathf.Max(1, column));
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ConsoleRewriteView), "Failed to open log file: " + exception.Message);
            }
        }

        private static void SelectAndPing(Object target)
        {
            if (target == null) return;
            Selection.activeObject = target;
            EditorGUIUtility.PingObject(target);
        }
    }
}
