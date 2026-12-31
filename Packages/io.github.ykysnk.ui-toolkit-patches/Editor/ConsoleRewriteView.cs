using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using io.github.ykysnk.Localization.Editor;
using io.github.ykysnk.utils;
using io.github.ykysnk.utils.NonUdon;
using io.github.ykysnk.utils.NonUdon.Reflection;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.UIElements.Experimental;
using Object = UnityEngine.Object;

namespace io.github.ykysnk.UIToolkitPatches.Editor
{
    /// <summary>
    ///     UI Toolkit replacement for Unity's native Console window. Log blocks in the upper list are limited to a
    ///     configurable number of lines; clicking a block selects it (and pings its context object when one exists),
    ///     double-clicking opens its source file, and the lower detail panel shows the full log with clickable file
    ///     hyperlinks. Console options are stored independently from Unity's native Console flags.
    /// </summary>
    internal sealed class ConsoleRewriteView
    {
        private const string UxmlGuid = "6610f509d711456d9ba71706f14b8578";

        private const int CollapseFlag = 1;
        private const int ClearOnPlayFlag = 2;
        private const int ErrorPauseFlag = 4;
        private const int AutoscrollFlag = 64;
        private const int LogLevelLogFlag = 128;
        private const int LogLevelWarningFlag = 256;
        private const int LogLevelErrorFlag = 512;
        private const int ShowTimestampFlag = 1024;
        private const int ClearOnBuildFlag = 2048;
        private const int ClearOnRecompileFlag = 4096;
        private const int UseMonospaceFontFlag = 8192;
        private const int StripLoggingCallstackFlag = 16384;

        private const int MaxFormattedLines = 10000;

        private static readonly string ProjectRoot =
            Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();

        private static readonly Type? ConsoleWindowType =
            ReflectionUtils.FindType("UnityEditor.ConsoleWindow");
        private static readonly Type? LogEntriesType =
            ReflectionUtils.FindType("UnityEditor.LogEntries");
        private static readonly Type? LogEntryType =
            ReflectionUtils.FindType("UnityEditor.LogEntry");
        private static readonly Type? PlayerConnectionGuiType =
            ReflectionUtils.FindType("UnityEditor.Networking.PlayerConnection.PlayerConnectionGUI");

        private static readonly Dictionary<EditorWindow, ConsoleRewriteView> Views = new();

        private delegate int StartGettingEntriesDelegate();
        private delegate void EndGettingEntriesDelegate();
        private delegate int GetCountDelegate();
        private delegate int GetEntryCountDelegate(int row);
        private delegate void GetLinesDelegate(int row, int numberOfLines, out int mode, out string text);
        private delegate void GetCountsByTypeDelegate(out int errorCount, out int warningCount, out int logCount);
        private delegate void SetConsoleFlagDelegate(int flag, bool value);
        private delegate int GetConsoleFlagsDelegate();
        private delegate void SetConsoleFlagsDelegate(int flags);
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
        private static readonly SetConsoleFlagsDelegate? SetConsoleFlags =
            CreateDelegate<SetConsoleFlagsDelegate>(LogEntriesType, "set_consoleFlags", typeof(int));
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
        private static readonly Regex TimestampPrefixRegex = new(
            @"^\[(?<time>\d{1,2}:\d{2}:\d{2})\]\s?",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex RichTextTagRegex = new(
            @"</?(?:color|b|i|u|s|size|material|quad|a|link)\b[^>]*>",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly List<(string TypeName, string MethodName)> HiddenFrameMatchers = new();
        private static readonly HashSet<string> HiddenFrameMatcherKeys = new(StringComparer.Ordinal);
        private static bool _hiddenFrameScanStarted;
        private static bool _hiddenFrameMatchersChanged;

        /// <summary>
        ///     Console options stored per user in EditorPrefs, or read from / written to Unity's native Console
        ///     flags and settings when sync with Unity is enabled.
        /// </summary>
        internal static class ConsoleOptions
        {
            private const string Prefix = "io.github.ykysnk.ui-toolkit-patches.console.";
            private const string NativeLogLineCountKey = "ConsoleWindowLogLineCount";

            internal static bool SyncWithUnity
            {
                get => EditorPrefs.GetBool(Prefix + "sync-with-unity", false);
                set
                {
                    if (SyncWithUnity == value) return;
                    EditorPrefs.SetBool(Prefix + "sync-with-unity", value);
                    NotifyOptionsChanged();
                }
            }

            private static bool NativeFlag(int flag) => GetNativeConsoleFlag(flag);

            private static void SetNative(int flag, bool value) => SetNativeConsoleFlag(flag, value);

            internal static bool Collapse
            {
                get => SyncWithUnity ? NativeFlag(CollapseFlag) : EditorPrefs.GetBool(Prefix + "collapse", true);
                set
                {
                    if (value == Collapse) return;
                    if (SyncWithUnity) SetNative(CollapseFlag, value);
                    else EditorPrefs.SetBool(Prefix + "collapse", value);
                    NotifyOptionsChanged();
                }
            }

            internal static int MaxLines
            {
                get => Mathf.Clamp(SyncWithUnity
                    ? EditorPrefs.GetInt(NativeLogLineCountKey, 4)
                    : EditorPrefs.GetInt(Prefix + "max-lines", 4), 1, 10);
                set
                {
                    value = Mathf.Clamp(value, 1, 10);
                    if (value == MaxLines) return;
                    if (SyncWithUnity) EditorPrefs.SetInt(NativeLogLineCountKey, value);
                    else EditorPrefs.SetInt(Prefix + "max-lines", value);
                    NotifyOptionsChanged();
                }
            }

            internal const int MinLogFontSize = 8;
            internal const int MaxLogFontSize = 24;
            internal const int DefaultLogFontSize = 11;

            internal static int LogFontSize
            {
                get => Mathf.Clamp(EditorPrefs.GetInt(Prefix + "log-font-size", DefaultLogFontSize),
                    MinLogFontSize, MaxLogFontSize);
                set
                {
                    value = Mathf.Clamp(value, MinLogFontSize, MaxLogFontSize);
                    if (value == LogFontSize) return;
                    EditorPrefs.SetInt(Prefix + "log-font-size", value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool ShowTimestamp
            {
                get => SyncWithUnity ? NativeFlag(ShowTimestampFlag) : EditorPrefs.GetBool(Prefix + "show-timestamp", true);
                set
                {
                    if (value == ShowTimestamp) return;
                    if (SyncWithUnity) SetNative(ShowTimestampFlag, value);
                    else EditorPrefs.SetBool(Prefix + "show-timestamp", value);
                    NotifyOptionsChanged();
                }
            }

            internal static ConsoleCallstackMode CallstackMode
            {
                get
                {
                    var value = EditorPrefs.GetInt(Prefix + "callstack-mode", (int)ConsoleCallstackMode.MoveToEnd);
                    return Enum.IsDefined(typeof(ConsoleCallstackMode), value)
                        ? (ConsoleCallstackMode)value
                        : ConsoleCallstackMode.MoveToEnd;
                }
                set
                {
                    if (!Enum.IsDefined(typeof(ConsoleCallstackMode), value)) value = ConsoleCallstackMode.MoveToEnd;
                    if (value == CallstackMode) return;
                    EditorPrefs.SetInt(Prefix + "callstack-mode", (int)value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool Monospace
            {
                get => SyncWithUnity ? NativeFlag(UseMonospaceFontFlag) : EditorPrefs.GetBool(Prefix + "monospace", false);
                set
                {
                    if (value == Monospace) return;
                    if (SyncWithUnity) SetNative(UseMonospaceFontFlag, value);
                    else EditorPrefs.SetBool(Prefix + "monospace", value);
                    NotifyOptionsChanged();
                }
            }

            // These four are always synchronized with Unity's native Console settings.
            internal static bool ClearOnPlay
            {
                get => NativeFlag(ClearOnPlayFlag);
                set
                {
                    if (value == ClearOnPlay) return;
                    SetNative(ClearOnPlayFlag, value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool ClearOnBuild
            {
                get => NativeFlag(ClearOnBuildFlag);
                set
                {
                    if (value == ClearOnBuild) return;
                    SetNative(ClearOnBuildFlag, value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool ClearOnRecompile
            {
                get => NativeFlag(ClearOnRecompileFlag);
                set
                {
                    if (value == ClearOnRecompile) return;
                    SetNative(ClearOnRecompileFlag, value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool ErrorPause
            {
                get => GetConsoleErrorPause != null ? GetConsoleErrorPause() : NativeFlag(ErrorPauseFlag);
                set
                {
                    if (value == ErrorPause) return;
                    try
                    {
                        SetConsoleErrorPause?.Invoke(value);
                    }
                    catch (Exception)
                    {
                        // Error pause can be unavailable outside play mode.
                    }

                    NotifyOptionsChanged();
                }
            }

            internal static bool LogLevelLog
            {
                get => SyncWithUnity ? NativeFlag(LogLevelLogFlag) : EditorPrefs.GetBool(Prefix + "log-level-log", true);
                set
                {
                    if (value == LogLevelLog) return;
                    if (SyncWithUnity) SetNative(LogLevelLogFlag, value);
                    else EditorPrefs.SetBool(Prefix + "log-level-log", value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool LogLevelWarning
            {
                get => SyncWithUnity
                    ? NativeFlag(LogLevelWarningFlag)
                    : EditorPrefs.GetBool(Prefix + "log-level-warning", true);
                set
                {
                    if (value == LogLevelWarning) return;
                    if (SyncWithUnity) SetNative(LogLevelWarningFlag, value);
                    else EditorPrefs.SetBool(Prefix + "log-level-warning", value);
                    NotifyOptionsChanged();
                }
            }

            internal static bool LogLevelError
            {
                get => SyncWithUnity ? NativeFlag(LogLevelErrorFlag) : EditorPrefs.GetBool(Prefix + "log-level-error", true);
                set
                {
                    if (value == LogLevelError) return;
                    if (SyncWithUnity) SetNative(LogLevelErrorFlag, value);
                    else EditorPrefs.SetBool(Prefix + "log-level-error", value);
                    NotifyOptionsChanged();
                }
            }

            internal static float DetailHeight
            {
                get => Mathf.Clamp(EditorPrefs.GetFloat(Prefix + "detail-height", 96f), 48f, 360f);
                set => EditorPrefs.SetFloat(Prefix + "detail-height", Mathf.Clamp(value, 48f, 360f));
            }
        }

        internal enum ConsoleCallstackMode
        {
            None = 0,
            Strip = 1,
            MoveToEnd = 2
        }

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
            public int GlobalLineIndex;
            public int InstanceId;
            public Object? Context;
            public string Key = string.Empty;
            public string RawMessage = string.Empty;
            public string Timestamp = string.Empty;
            public string Formatted = string.Empty;
            public List<string> Lines = new();
            public string SearchText = string.Empty;
            public string File = string.Empty;
            public int Line;
            public int Column;
            public Texture2D? Icon;
            public ConsoleSeverity Severity;
        }

        private readonly struct DetailLink
        {
            internal readonly string Path;
            internal readonly int Line;
            internal readonly int Column;

            internal DetailLink(string path, int line, int column)
            {
                Path = path;
                Line = line;
                Column = column;
            }
        }

        private readonly EditorWindow _window;
        private readonly VisualElement _overlay;
        private readonly VisualElement _body;
        private readonly Button _clearButton;
        private readonly Button _clearMenuButton;
        private readonly Button _collapseButton;
        private readonly Button _errorPauseButton;
        private readonly Button _settingsButton;
        private readonly VisualElement _editorDropdownHost;
        private readonly Label _editorLabel;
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
        private readonly VisualElement _detailSplitter;
        private readonly VisualElement _detailArea;
        private readonly Button _detailCopyButton;
        private readonly Button _detailOpenButton;
        private readonly Label _detailStatusLabel;
        private readonly ScrollView _detailScroll;
        private readonly VisualElement _detailContent;
        private readonly IMGUIContainer _cursorOverlay;
        private readonly Dictionary<int, (Texture2D? Icon, ConsoleSeverity Severity)> _iconCache = new();
        private readonly List<ConsoleLogItem> _items = new();
        private readonly List<DetailLink> _detailLinks = new();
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
        private ConsoleLogItem? _selectedItem;
        private ConsoleLogItem? _renderedDetailItem;
        private VisualElement? _selectedRow;
        private int _selectedGlobalLineIndex = -1;
        private string _selectedKey = string.Empty;
        private object? _consoleAttachState;
        private bool _attachStateResolved;
        private float _detailHeight;
        private bool _resizingDetail;
        private bool _detailHovered;
        private float _detailDragStartY;
        private float _detailDragStartHeight;
        private bool _hasLoadedLogs;
        private int _previousMaxGlobalLineIndex = -1;
        private readonly Dictionary<int, string> _timestampsByGlobalIndex = new();
        private string _lastOptionsSignature = string.Empty;
        private GenericMenu? _pendingMenu;
        private int _pendingMenuRepaints;
        private Font? _monospaceFont;
        private bool _monospaceFontResolved;
        private int _detailFeedbackVersion;
        private bool _pendingLogScrollActive;
        private bool _pendingLogScrollToBottom;
        private Vector2 _pendingLogScrollOffset;
        private LocalizationHelper? _localizationHelper;
        private readonly CancellationTokenSource _lifetimeCts = new();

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
            BindTooltip(_clearButton, "label.console.clear_tooltip");
            _clearButton.clicked += ClearLogs;
            _clearMenuButton = root.Q<Button>("clearMenuButton")!;
            AttachArrowIcon(_clearMenuButton, "utkp-console-arrow-icon");
            BindTooltip(_clearMenuButton, "label.console.clear_menu_tooltip");
            _clearMenuButton.clicked += ShowClearMenu;
            _collapseButton = root.Q<Button>("collapseButton")!;
            BindTooltip(_collapseButton, "label.console.collapse_tooltip");
            _collapseButton.clicked += ToggleCollapse;
            _errorPauseButton = root.Q<Button>("errorPauseButton")!;
            BindTooltip(_errorPauseButton, "label.console.error_pause_tooltip");
            _errorPauseButton.clicked += ToggleErrorPause;

            _editorDropdownHost = root.Q<VisualElement>("editorDropdown")!;
            var editorDropdownContainer = new IMGUIContainer(DrawEditorDropdown)
            {
                name = "utkp-console-editor-dropdown",
                pickingMode = PickingMode.Position
            };
            editorDropdownContainer.AddToClassList("utkp-console-editor-container");
            _editorDropdownHost.Add(editorDropdownContainer);
            _editorLabel = new Label(L10n.Tr("Editor"))
            {
                pickingMode = PickingMode.Ignore
            };
            _editorLabel.AddToClassList("utkp-console-editor-label");
            _editorDropdownHost.Add(_editorLabel);

            _settingsButton = root.Q<Button>("settingsButton")!;
            _settingsButton.text = L10n.Tr("Settings") + " \u25BE";
            BindTooltip(_settingsButton, "label.console.settings_tooltip");
            _settingsButton.clicked += ShowSettingsMenu;

            var searchIcon = root.Q<Image>("searchIcon")!;
            searchIcon.image = EditorGUIUtility.IconContent("Search Icon").image;
            searchIcon.scaleMode = ScaleMode.ScaleToFit;
            _searchField = root.Q<TextField>("searchField")!;
            BindTooltip(_searchField, "label.console.search_tooltip");
            _searchField.RegisterValueChangedCallback(evt =>
            {
                _searchText = evt.newValue ?? string.Empty;
                UpdateToolbarStates();
                ApplyFilter();
            });
            _searchClearButton = root.Q<Button>("searchClearButton")!;
            AttachEmbeddedIcon(_searchClearButton, "clear", "utkp-console-embedded-icon");
            BindTooltip(_searchClearButton, "label.console.search_clear_tooltip");
            _searchClearButton.clicked += ClearSearchInput;
            _searchField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Escape || string.IsNullOrEmpty(_searchField.value)) return;
                ClearSearchInput();
                evt.StopPropagation();
                evt.PreventDefault();
            }, TrickleDown.TrickleDown);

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
            BindTooltip(_logCountButton, "label.console.log_filter_tooltip");
            BindTooltip(_warningCountButton, "label.console.warning_filter_tooltip");
            BindTooltip(_errorCountButton, "label.console.error_filter_tooltip");
            _logCountButton.clicked += () => ToggleLogLevel(LogLevelLogFlag);
            _warningCountButton.clicked += () => ToggleLogLevel(LogLevelWarningFlag);
            _errorCountButton.clicked += () => ToggleLogLevel(LogLevelErrorFlag);

            _body = root.Q<VisualElement>("body")!;
            _emptyLabel = root.Q<Label>("emptyLabel")!;
            _logScroll = root.Q<ScrollView>("logScroll")!;
            _logRows = root.Q<VisualElement>("logRows")!;
            _logScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _logScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _logScroll.contentContainer.style.width = Length.Percent(100);
            _logRows.style.width = Length.Percent(100);
            _detailSplitter = root.Q<VisualElement>("detailSplitter")!;
            _detailArea = root.Q<VisualElement>("detailArea")!;
            _detailCopyButton = root.Q<Button>("detailCopyButton")!;
            UpdateHelper.Bind("label.console.copy_log",
                (_, tooltip) => _detailCopyButton.tooltip = tooltip, _detailCopyButton);
            _detailCopyButton.clicked += CopySelectedLog;
            _detailOpenButton = root.Q<Button>("detailOpenButton")!;
            UpdateHelper.Bind("label.console.open_source",
                (_, tooltip) => _detailOpenButton.tooltip = tooltip, _detailOpenButton);
            _detailOpenButton.clicked += OpenSelectedLogSource;
            _detailStatusLabel = root.Q<Label>("detailStatusLabel")!;
            _detailScroll = root.Q<ScrollView>("detailScroll")!;
            _detailContent = root.Q<VisualElement>("detailContent")!;
            _detailScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _detailScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _detailScroll.contentContainer.style.width = Length.Percent(100);
            _detailContent.style.width = Length.Percent(100);
            _detailHeight = ConsoleOptions.DetailHeight;
            _detailArea.style.height = _detailHeight;
            _logScroll.RegisterCallback<ContextClickEvent>(evt =>
            {
                if (evt.button != 1) return;
                ShowLogListContextMenu();
                evt.StopPropagation();
            });
            _overlay.RegisterCallback<KeyDownEvent>(OnOverlayKeyDown);
            _overlay.focusable = true;

            _cursorOverlay = new IMGUIContainer(DrawDetailSplitterCursor)
            {
                name = "utkp-console-detail-cursor", pickingMode = PickingMode.Ignore
            };
            _cursorOverlay.AddToClassList("utkp-console-cursor-overlay");
            _overlay.Add(_cursorOverlay);
            _overlay.RegisterCallback<PointerDownEvent>(OnOverlayPointerDownForDetail, TrickleDown.TrickleDown);
            _overlay.RegisterCallback<PointerMoveEvent>(OnOverlayPointerMoveForDetail, TrickleDown.TrickleDown);
            _overlay.RegisterCallback<PointerLeaveEvent>(OnOverlayPointerLeaveForDetail);
            _overlay.RegisterCallback<PointerUpEvent>(OnOverlayPointerUpForDetail);
            _overlay.RegisterCallback<PointerCancelEvent>(OnOverlayPointerCancelForDetail);

            var windowRoot = _window.rootVisualElement;
            for (var i = windowRoot.childCount - 1; i >= 0; i--)
            {
                var child = windowRoot[i];
                if (child.name == "utkp-console-rewrite") child.RemoveFromHierarchy();
            }

            windowRoot.Insert(0, _overlay);
            _overlay.RegisterCallback<DetachFromPanelEvent>(OnDetachedFromPanel);
            PollLogsLoopAsync().Forget();
            Application.logMessageReceived += OnLogMessageReceived;
            Application.logMessageReceivedThreaded += OnLogMessageReceivedThreaded;
            SubscribeLocalization();
            EnsureHiddenFrameScan();
            ReloadLogs();
        }

        private void SubscribeLocalization()
        {
            if (_localizationHelper != null) return;
            _localizationHelper = LocalizationHelper.For(typeof(ConsoleRewriteView));
            _localizationHelper.OnLocalizationChanged += OnLocalizationChanged;
            GlobalLocalization.OnLocalizationReload += OnLocalizationReload;
        }

        private void UnsubscribeLocalization()
        {
            if (_localizationHelper != null)
            {
                _localizationHelper.OnLocalizationChanged -= OnLocalizationChanged;
                _localizationHelper = null;
            }

            GlobalLocalization.OnLocalizationReload -= OnLocalizationReload;
        }

        private void OnLocalizationChanged(string language) => RefreshLocalizationTexts();

        private void OnLocalizationReload() => RefreshLocalizationTexts();

        private void RefreshLocalizationTexts()
        {
            if (_disposed) return;
            ClearDetailFeedback();
            UpdateToolbarStates();
            ApplyFilter();
            _window.Repaint();
        }

        private static void BindTooltip(VisualElement element, string key)
        {
            UpdateHelper.Bind(key, (text, _) => element.tooltip = text, element);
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

        private static bool TryNormalizeOpenPath(string raw, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var path = raw.Trim().Trim('"').TrimStart('(').TrimEnd(')');
            if (path.StartsWith("at ", StringComparison.OrdinalIgnoreCase)) path = path.Substring(3).Trim();
            path = path.Replace('\\', '/');
            if (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            if (string.IsNullOrEmpty(path)) return false;

            try
            {
                if (Path.IsPathRooted(path))
                {
                    normalized = path;
                    return true;
                }

                var candidate = Path.GetFullPath(Path.Combine(ProjectRoot, path)).Replace('\\', '/');
                if (File.Exists(candidate))
                {
                    normalized = candidate;
                    return true;
                }
            }
            catch (Exception)
            {
                // Some log lines contain invalid path characters; keep them as plain text instead of throwing.
                return false;
            }

            normalized = path;
            return true;
        }

        private static bool IsCompilerOrImportMode(int rawMode)
        {
            return (rawMode & (64 | 2048 | 4096)) != 0;
        }

        private static List<string> SplitLines(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            var raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var end = raw.Length;
            while (end > 0 && raw[end - 1].Length == 0) end--;
            for (var i = 0; i < end; i++) result.Add(raw[i]);
            if (result.Count == 0) result.Add(string.Empty);
            return result;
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
            _pendingLogScrollActive = false;
            try
            {
                _lifetimeCts.Cancel();
                _lifetimeCts.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by a previous detach.
            }

            UnsubscribeLocalization();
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

        internal static bool GetNativeConsoleFlag(int flag)
        {
            try
            {
                return GetConsoleFlags != null && (GetConsoleFlags() & flag) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static void SetNativeConsoleFlag(int flag, bool value)
        {
            try
            {
                SetConsoleFlag?.Invoke(flag, value);
            }
            catch (Exception)
            {
                // Ignore native flag failures.
            }
        }

        private static string GetOptionsSignature()
        {
            return string.Join("|",
                ConsoleOptions.SyncWithUnity ? "1" : "0",
                ConsoleOptions.Collapse ? "1" : "0",
                ConsoleOptions.MaxLines.ToString(CultureInfo.InvariantCulture),
                ConsoleOptions.LogFontSize.ToString(CultureInfo.InvariantCulture),
                ConsoleOptions.ShowTimestamp ? "1" : "0",
                ((int)ConsoleOptions.CallstackMode).ToString(CultureInfo.InvariantCulture),
                ConsoleOptions.Monospace ? "1" : "0",
                ConsoleOptions.ClearOnPlay ? "1" : "0",
                ConsoleOptions.ClearOnBuild ? "1" : "0",
                ConsoleOptions.ClearOnRecompile ? "1" : "0",
                ConsoleOptions.ErrorPause ? "1" : "0",
                ConsoleOptions.LogLevelLog ? "1" : "0",
                ConsoleOptions.LogLevelWarning ? "1" : "0",
                ConsoleOptions.LogLevelError ? "1" : "0");
        }

        internal static void NotifyOptionsChanged()
        {
            if (Views.Count == 0) return;
            foreach (var view in Views.Values.ToList()) view.OnOptionsChanged();
        }

        private void OnOptionsChanged()
        {
            if (_disposed) return;
            _logsDirty = true;
            ReloadLogs();
            UpdateToolbarStates();
            _window.Repaint();
        }

        private async UniTaskVoid PollLogsLoopAsync()
        {
            var token = _lifetimeCts.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await UniTask.Delay(150, DelayType.Realtime, cancellationToken: token);
                    if (_disposed) return;
                    PollLogs();
                }
            }
            catch (OperationCanceledException)
            {
                // The Console view was detached.
            }
        }

        private void PollLogs()
        {
            if (_disposed || LogEntriesType == null) return;
            var signature = GetOptionsSignature();
            if (!string.Equals(signature, _lastOptionsSignature, StringComparison.Ordinal))
            {
                OnOptionsChanged();
                return;
            }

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
            _lastOptionsSignature = GetOptionsSignature();
            var effectiveCollapse = ConsoleOptions.Collapse;
            var effectiveShowTimestamp = ConsoleOptions.ShowTimestamp;
            var callstackMode = ConsoleOptions.CallstackMode;
            var showLog = ConsoleOptions.LogLevelLog;
            var showWarning = ConsoleOptions.LogLevelWarning;
            var showError = ConsoleOptions.LogLevelError;
            var rawItems = new List<ConsoleLogItem>();
            var errorCount = 0;
            var warningCount = 0;
            var logCount = 0;
            var started = false;
            var flagsBeforeRead = -1;
            var flagsChanged = false;
            try
            {
                if (GetConsoleFlags != null) flagsBeforeRead = GetConsoleFlags();
                if (flagsBeforeRead >= 0 && SetConsoleFlags != null)
                {
                    var readFlags = (flagsBeforeRead &
                                     ~(CollapseFlag | StripLoggingCallstackFlag | LogLevelLogFlag |
                                       LogLevelWarningFlag | LogLevelErrorFlag)) |
                                    ShowTimestampFlag | LogLevelLogFlag | LogLevelWarningFlag | LogLevelErrorFlag;
                    SetConsoleFlags(readFlags);
                    flagsChanged = true;
                }

                if (StartEntries != null)
                {
                    StartEntries();
                    started = true;
                }

                var count = GetLogCount != null ? GetLogCount() : 0;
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
                        entryAccess.Field("globalLineIndex").TryGet<int>(out var globalLineIndex);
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
                        var lines = SplitLines(formatted);
                        var parsedTimestamp = string.Empty;
                        if (lines.Count > 0)
                        {
                            var timestampMatch = TimestampPrefixRegex.Match(lines[0]);
                            if (timestampMatch.Success)
                            {
                                parsedTimestamp = timestampMatch.Groups["time"].Value;
                                lines[0] = lines[0].Substring(timestampMatch.Length);
                            }
                        }

                        if (string.IsNullOrEmpty(parsedTimestamp))
                            parsedTimestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                        if (callstackMode == ConsoleCallstackMode.Strip) lines = ApplyStripCallstack(lines);
                        else if (callstackMode == ConsoleCallstackMode.MoveToEnd) lines = ApplyMoveHiddenCallstackToEnd(lines);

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
                        rawItems.Add(new ConsoleLogItem
                        {
                            RowIndex = row,
                            Count = 1,
                            Mode = mode,
                            RawMode = rawMode,
                            GlobalLineIndex = globalLineIndex,
                            InstanceId = instanceId,
                            Context = context,
                            Key = rawMode.ToString(CultureInfo.InvariantCulture) + "|" +
                                  instanceId.ToString(CultureInfo.InvariantCulture) + "|" + message,
                            RawMessage = message,
                            Timestamp = parsedTimestamp,
                            Lines = lines,
                            Formatted = string.Join("\n", lines),
                            File = file,
                            Line = line,
                            Column = column,
                            Icon = resolved.Icon,
                            Severity = resolved.Severity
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

                if (errorCount < 0 || (errorCount == 0 && warningCount == 0 && logCount == 0 && rawItems.Count > 0))
                {
                    errorCount = 0;
                    warningCount = 0;
                    logCount = 0;
                    foreach (var item in rawItems)
                    {
                        if (item.Severity == ConsoleSeverity.Error) errorCount++;
                        else if (item.Severity == ConsoleSeverity.Warning) warningCount++;
                        else logCount++;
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

                if (flagsChanged && flagsBeforeRead >= 0 && SetConsoleFlags != null)
                {
                    try
                    {
                        SetConsoleFlags(flagsBeforeRead);
                    }
                    catch (Exception)
                    {
                        // Ignore restore failures from the native log store.
                    }
                }
            }

            rawItems.Sort((left, right) => left.GlobalLineIndex.CompareTo(right.GlobalLineIndex));
            var maxGlobal = rawItems.Count > 0 ? rawItems[rawItems.Count - 1].GlobalLineIndex : -1;
            if (_hasLoadedLogs && (rawItems.Count == 0 || maxGlobal < _previousMaxGlobalLineIndex))
            {
                _timestampsByGlobalIndex.Clear();
                _hasLoadedLogs = false;
                _previousMaxGlobalLineIndex = -1;
            }

            var nowTime = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            foreach (var raw in rawItems)
            {
                if (!_hasLoadedLogs)
                {
                    _timestampsByGlobalIndex[raw.GlobalLineIndex] = raw.Timestamp;
                }
                else if (!_timestampsByGlobalIndex.TryGetValue(raw.GlobalLineIndex, out var existingTime))
                {
                    raw.Timestamp = nowTime;
                    _timestampsByGlobalIndex[raw.GlobalLineIndex] = nowTime;
                }
                else
                {
                    raw.Timestamp = existingTime;
                }
            }

            _hasLoadedLogs = true;
            _previousMaxGlobalLineIndex = maxGlobal;

            var visible = new List<ConsoleLogItem>();
            foreach (var raw in rawItems)
            {
                if (raw.Severity == ConsoleSeverity.Error && !showError) continue;
                if (raw.Severity == ConsoleSeverity.Warning && !showWarning) continue;
                if (raw.Severity == ConsoleSeverity.Log && !showLog) continue;
                visible.Add(raw);
            }

            var displayItems = new List<ConsoleLogItem>();
            if (effectiveCollapse)
            {
                var aggregates = new Dictionary<string, ConsoleLogItem>(StringComparer.Ordinal);
                foreach (var raw in visible)
                {
                    if (!aggregates.TryGetValue(raw.Key, out var aggregate))
                    {
                        aggregate = raw;
                        aggregate.Count = 1;
                        aggregates[raw.Key] = aggregate;
                        continue;
                    }

                    aggregate.Count++;
                    CopyLogFields(aggregate, raw);
                }

                displayItems.AddRange(aggregates.Values);
                displayItems.Sort((left, right) => left.GlobalLineIndex.CompareTo(right.GlobalLineIndex));
            }
            else
            {
                foreach (var raw in visible)
                {
                    raw.Count = 1;
                    displayItems.Add(raw);
                }
            }

            foreach (var item in displayItems)
            {
                var lines = new List<string>(item.Lines);
                if (effectiveShowTimestamp && lines.Count > 0)
                    lines[0] = "[" + item.Timestamp + "] " + lines[0];
                item.Lines = lines;
                item.Formatted = string.Join("\n", lines);
                item.SearchText = BuildSearchText(item.Formatted, item.File);
            }

            _items.Clear();
            _items.AddRange(displayItems);
            _errorCount = errorCount;
            _warningCount = warningCount;
            _logCount = logCount;

            ConsoleLogItem? newSelected = null;
            if (_selectedGlobalLineIndex >= 0 || !string.IsNullOrEmpty(_selectedKey))
            {
                foreach (var item in _items)
                {
                    if (item.GlobalLineIndex != _selectedGlobalLineIndex) continue;
                    newSelected = item;
                    break;
                }

                if (newSelected == null && !string.IsNullOrEmpty(_selectedKey))
                {
                    foreach (var item in _items)
                    {
                        if (!string.Equals(item.Key, _selectedKey, StringComparison.Ordinal)) continue;
                        newSelected = item;
                        break;
                    }
                }
            }

            _selectedItem = newSelected;
            _selectedRow = null;
            if (newSelected != null)
            {
                _selectedGlobalLineIndex = newSelected.GlobalLineIndex;
                _selectedKey = newSelected.Key;
            }
            else
            {
                _selectedGlobalLineIndex = -1;
                _selectedKey = string.Empty;
            }

            try
            {
                if (GetLogCount != null) _lastLogCount = GetLogCount();
            }
            catch (Exception)
            {
                _lastLogCount = -1;
            }

            UpdateToolbarStates();
            ApplyFilter();
        }

        private static void CopyLogFields(ConsoleLogItem target, ConsoleLogItem source)
        {
            target.RowIndex = source.RowIndex;
            target.Mode = source.Mode;
            target.RawMode = source.RawMode;
            target.GlobalLineIndex = source.GlobalLineIndex;
            target.InstanceId = source.InstanceId;
            target.Context = source.Context;
            target.Key = source.Key;
            target.RawMessage = source.RawMessage;
            target.Timestamp = source.Timestamp;
            target.Lines = source.Lines;
            target.Formatted = source.Formatted;
            target.File = source.File;
            target.Line = source.Line;
            target.Column = source.Column;
            target.Icon = source.Icon;
            target.Severity = source.Severity;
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

            _selectedItem = null;
            _selectedRow = null;
            _selectedGlobalLineIndex = -1;
            _selectedKey = string.Empty;
            _logsDirty = true;
            ReloadLogs();
            _window.Repaint();
        }

        private void ToggleCollapse()
        {
            ConsoleOptions.Collapse = !ConsoleOptions.Collapse;
        }

        private void ToggleErrorPause()
        {
            ConsoleOptions.ErrorPause = !ConsoleOptions.ErrorPause;
        }

        private void ToggleLogLevel(int flag)
        {
            switch (flag)
            {
                case LogLevelLogFlag:
                    ConsoleOptions.LogLevelLog = !ConsoleOptions.LogLevelLog;
                    break;
                case LogLevelWarningFlag:
                    ConsoleOptions.LogLevelWarning = !ConsoleOptions.LogLevelWarning;
                    break;
                case LogLevelErrorFlag:
                    ConsoleOptions.LogLevelError = !ConsoleOptions.LogLevelError;
                    break;
            }
        }

        private void ShowClearMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(L10n.Tr("Clear on Play")), ConsoleOptions.ClearOnPlay,
                () => ConsoleOptions.ClearOnPlay = !ConsoleOptions.ClearOnPlay);
            menu.AddItem(new GUIContent(L10n.Tr("Clear on Build")), ConsoleOptions.ClearOnBuild,
                () => ConsoleOptions.ClearOnBuild = !ConsoleOptions.ClearOnBuild);
            menu.AddItem(new GUIContent(L10n.Tr("Clear on Recompile")), ConsoleOptions.ClearOnRecompile,
                () => ConsoleOptions.ClearOnRecompile = !ConsoleOptions.ClearOnRecompile);
            ShowNativeMenu(menu);
        }

        private void ShowSettingsMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("label.preferences.console_sync_with_unity".S()),
                ConsoleOptions.SyncWithUnity, () => ConsoleOptions.SyncWithUnity = !ConsoleOptions.SyncWithUnity);
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(L10n.Tr("Collapse")), ConsoleOptions.Collapse,
                () => ConsoleOptions.Collapse = !ConsoleOptions.Collapse);
            menu.AddItem(new GUIContent(L10n.Tr("Show Timestamp")), ConsoleOptions.ShowTimestamp,
                () => ConsoleOptions.ShowTimestamp = !ConsoleOptions.ShowTimestamp);
            var stripLabel = L10n.Tr("Strip logging callstack");
            var moveToEndLabel = "label.preferences.console_callstack_mode_move_to_end".S();
            menu.AddItem(new GUIContent(stripLabel + "/" + L10n.Tr("None")),
                ConsoleOptions.CallstackMode == ConsoleCallstackMode.None,
                () => ConsoleOptions.CallstackMode = ConsoleCallstackMode.None);
            menu.AddItem(new GUIContent(stripLabel + "/" + L10n.Tr("Strip logging callstack")),
                ConsoleOptions.CallstackMode == ConsoleCallstackMode.Strip,
                () => ConsoleOptions.CallstackMode = ConsoleCallstackMode.Strip);
            menu.AddItem(new GUIContent(stripLabel + "/" + moveToEndLabel),
                ConsoleOptions.CallstackMode == ConsoleCallstackMode.MoveToEnd,
                () => ConsoleOptions.CallstackMode = ConsoleCallstackMode.MoveToEnd);
            menu.AddItem(new GUIContent(L10n.Tr("Use Monospace font")), ConsoleOptions.Monospace,
                () => ConsoleOptions.Monospace = !ConsoleOptions.Monospace);
            var fontSizeLabel = "label.preferences.console_log_font_size".S();
            for (var fontSize = ConsoleOptions.MinLogFontSize; fontSize <= ConsoleOptions.MaxLogFontSize; fontSize++)
            {
                var captured = fontSize;
                menu.AddItem(new GUIContent(fontSizeLabel + "/" + captured),
                    ConsoleOptions.LogFontSize == captured,
                    () => ConsoleOptions.LogFontSize = captured);
            }

            menu.AddSeparator(string.Empty);
            for (var lineCount = 1; lineCount <= 10; lineCount++)
            {
                var captured = lineCount;
                var label = L10n.Tr(captured == 1 ? "Log Entry/1 Line" : $"Log Entry/{captured} Lines");
                menu.AddItem(new GUIContent(label), ConsoleOptions.MaxLines == captured,
                    () => ConsoleOptions.MaxLines = captured);
            }

            menu.AddSeparator(string.Empty);
            try
            {
                Reflect.For(_window).Method("AddStackTraceLoggingMenu", menu).TryInvoke(out _);
            }
            catch (Exception)
            {
                // Stack trace logging menu is optional.
            }

            ShowNativeMenu(menu);
        }

        private void ShowNativeMenu(GenericMenu menu)
        {
            if (menu.GetItemCount() == 0) return;
            _pendingMenu = menu;
            _pendingMenuRepaints = 1;
            _window.Repaint();
        }

        private void DrawEditorDropdown()
        {
            if (_disposed || PlayerConnectionGuiType == null || _window == null) return;
            if (!_attachStateResolved)
            {
                _attachStateResolved = true;
                try
                {
                    if (Reflect.For(_window).Field("m_ConsoleAttachToPlayerState").TryGet<object>(out var state))
                        _consoleAttachState = state;
                }
                catch (Exception)
                {
                    _consoleAttachState = null;
                }
            }

            if (_consoleAttachState == null || _editorDropdownHost == null) return;
            try
            {
                var stateAccess = Reflect.For(_consoleAttachState);
                var display = stateAccess.Property("connectionDisplayName").TryGet<string>(out var name) && !string.IsNullOrEmpty(name)
                    ? name
                    : stateAccess.Property("connectionName").TryGet<string>(out var connectionName) && !string.IsNullOrEmpty(connectionName)
                        ? connectionName
                        : L10n.Tr("Editor");
                if (_editorLabel != null && _editorLabel.text != display) _editorLabel.text = display;
            }
            catch (Exception)
            {
                // Keep the fallback Editor label.
            }

            var rect = new Rect(0f, 0f, _editorDropdownHost.contentRect.width, _editorDropdownHost.contentRect.height);
            if (rect.width <= 0f || rect.height <= 0f) return;
            try
            {
                Reflect.For(PlayerConnectionGuiType)
                    .Method("ConnectionTargetSelectionDropdown", rect, _consoleAttachState, EditorStyles.toolbarDropDown)
                    .TryInvoke(out _);
            }
            catch (Exception)
            {
                // Keep the toolbar usable without the native connection dropdown.
            }
        }

        private void UpdateToolbarStates()
        {
            if (_disposed) return;
            _collapseButton.EnableInClassList("utkp-console-toggle--active", ConsoleOptions.Collapse);
            _errorPauseButton.EnableInClassList("utkp-console-toggle--active", ConsoleOptions.ErrorPause);
            _logCountButton.EnableInClassList("utkp-console-count-button--off", !ConsoleOptions.LogLevelLog);
            _warningCountButton.EnableInClassList("utkp-console-count-button--off", !ConsoleOptions.LogLevelWarning);
            _errorCountButton.EnableInClassList("utkp-console-count-button--off", !ConsoleOptions.LogLevelError);
            _logCountLabel.text = _logCount.ToString();
            _warningCountLabel.text = _warningCount.ToString();
            _errorCountLabel.text = _errorCount.ToString();
            _searchClearButton.EnableInClassList("utkp-console-hidden", string.IsNullOrEmpty(_searchField.value));
        }

        private void ClearSearchInput()
        {
            if (_disposed) return;
            _searchField.SetValueWithoutNotify(string.Empty);
            _searchText = string.Empty;
            UpdateToolbarStates();
            ApplyFilter();
        }

        private void OnOverlayKeyDown(KeyDownEvent evt)
        {
            if (_disposed) return;
            if ((evt.ctrlKey || evt.commandKey) && evt.keyCode == KeyCode.F)
            {
                _searchField.Focus();
                _searchField.SelectAll();
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            var focusedElement = _window.rootVisualElement.focusController?.focusedElement;
            if (!ReferenceEquals(focusedElement, _overlay)) return;
            if (evt.keyCode == KeyCode.UpArrow)
            {
                SelectRelativeItem(-1);
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if (evt.keyCode == KeyCode.DownArrow)
            {
                SelectRelativeItem(1);
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                if (_selectedItem == null) return;
                OpenEntryFile(_selectedItem);
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if ((evt.ctrlKey || evt.commandKey) && evt.keyCode == KeyCode.C && _selectedItem != null)
            {
                CopySelectedLog();
                evt.StopPropagation();
                evt.PreventDefault();
                return;
            }

            if (evt.keyCode == KeyCode.Escape && !string.IsNullOrEmpty(_searchText))
            {
                ClearSearchInput();
                evt.StopPropagation();
                evt.PreventDefault();
            }
        }

        private void SelectRelativeItem(int delta)
        {
            if (_filteredItems.Count == 0) return;
            var currentIndex = _selectedItem != null ? _filteredItems.IndexOf(_selectedItem) : -1;
            var nextIndex = currentIndex < 0
                ? (delta >= 0 ? 0 : _filteredItems.Count - 1)
                : Mathf.Clamp(currentIndex + delta, 0, _filteredItems.Count - 1);
            if (nextIndex == currentIndex) return;
            var row = _logRows.Children().ElementAtOrDefault(nextIndex);
            if (row == null) return;
            SelectItem(_filteredItems[nextIndex], row, false);
            _logScroll.ScrollTo(row);
        }

        private void OpenSelectedLogSource()
        {
            if (_selectedItem != null) OpenEntryFile(_selectedItem);
        }

        private void CopySelectedLog()
        {
            if (_selectedItem == null) return;
            CopyLogText(_selectedItem);
        }

        private static string StripRichTextTags(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('<') < 0) return text;
            return RichTextTagRegex.Replace(text, string.Empty);
        }

        private static string GetLogCopyText(ConsoleLogItem item)
        {
            var text = !string.IsNullOrEmpty(item.Formatted)
                ? item.Formatted
                : string.Join("\n", item.Lines);
            return StripRichTextTags(text);
        }

        private void CopyLogText(ConsoleLogItem item)
        {
            if (item == null) return;
            CopyToClipboard(GetLogCopyText(item));
        }

        private static string GetLogMessageText(ConsoleLogItem item)
        {
            if (item == null) return string.Empty;
            var text = !string.IsNullOrEmpty(item.RawMessage)
                ? item.RawMessage
                : item.Lines.Count > 0 ? item.Lines[0] : string.Empty;
            return StripRichTextTags(text);
        }

        private void CopyLogMessage(ConsoleLogItem item)
        {
            if (item == null) return;
            CopyToClipboard(GetLogMessageText(item));
        }

        private void CopyVisibleLogs()
        {
            if (_filteredItems.Count == 0) return;
            var builder = new StringBuilder();
            for (var i = 0; i < _filteredItems.Count; i++)
            {
                if (i > 0) builder.Append("\n\n");
                var item = _filteredItems[i];
                builder.Append(GetLogCopyText(item));
            }

            CopyToClipboard(builder.ToString());
        }

        private void CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                GUIUtility.systemCopyBuffer = text;
                ShowDetailFeedback("label.console.copied".S());
            }
            catch (Exception exception)
            {
                Utils.LogWarning(nameof(ConsoleRewriteView), "Failed to copy Console text: " + exception.Message);
            }
        }

        private void ShowDetailFeedback(string text)
        {
            if (_disposed || _detailStatusLabel == null) return;
            _detailFeedbackVersion++;
            var version = _detailFeedbackVersion;
            _detailStatusLabel.text = text;
            ClearDetailFeedbackDelayedAsync(version).Forget();
        }

        private async UniTaskVoid ClearDetailFeedbackDelayedAsync(int version)
        {
            try
            {
                await UniTask.Delay(1600, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || version != _detailFeedbackVersion || _detailStatusLabel == null) return;
            _detailStatusLabel.text = string.Empty;
        }

        private void ClearDetailFeedback()
        {
            _detailFeedbackVersion++;
            if (_detailStatusLabel != null) _detailStatusLabel.text = string.Empty;
        }

        private static bool HasSourceReference(ConsoleLogItem item)
        {
            if (item == null) return false;
            if (!string.IsNullOrEmpty(item.File) && TryNormalizeOpenPath(item.File, out _)) return true;
            foreach (var line in item.Lines)
            {
                if (TryFindFileReference(line, out var path, out _, out _, out _, out _) &&
                    TryNormalizeOpenPath(path, out _))
                    return true;
            }

            return false;
        }

        private void UpdateDetailActions(ConsoleLogItem? item)
        {
            if (_detailCopyButton != null) _detailCopyButton.SetEnabled(item != null);
            if (_detailOpenButton != null) _detailOpenButton.SetEnabled(item != null && HasSourceReference(item));
        }

        private void ShowLogContextMenu(ConsoleLogItem item)
        {
            if (item == null) return;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("label.console.copy_log".S()), false, () => CopyLogText(item));
            menu.AddItem(new GUIContent("label.console.copy_message".S()), false, () => CopyLogMessage(item));
            if (HasSourceReference(item))
                menu.AddItem(new GUIContent("label.console.open_source".S()), false, () => OpenEntryFile(item));
            if (item.Context != null)
                menu.AddItem(new GUIContent("label.console.select_object".S()), false, () => SelectAndPing(item.Context));
            ShowNativeMenu(menu);
        }

        private void ShowLogListContextMenu()
        {
            var menu = new GenericMenu();
            if (_filteredItems.Count > 0)
            {
                menu.AddItem(new GUIContent("label.console.copy_all_visible".S()), false, CopyVisibleLogs);
                menu.AddSeparator(string.Empty);
            }

            menu.AddItem(new GUIContent(L10n.Tr("Clear")), false, ClearLogs);
            ShowNativeMenu(menu);
        }

        private bool IsLogScrollAtBottom()
        {
            if (_logScroll == null) return true;
            var contentHeight = _logScroll.contentContainer.layout.height;
            var viewportHeight = _logScroll.layout.height;
            if (float.IsNaN(contentHeight) || float.IsNaN(viewportHeight) ||
                contentHeight <= 0f || viewportHeight <= 0f)
                return true;
            if (contentHeight <= viewportHeight + 1f) return true;
            return _logScroll.scrollOffset.y >= contentHeight - viewportHeight - 24f;
        }

        private void RequestLogScroll(bool toBottom, Vector2 offset)
        {
            if (_disposed) return;
            var wasActive = _pendingLogScrollActive;
            _pendingLogScrollActive = true;
            _pendingLogScrollToBottom = toBottom;
            _pendingLogScrollOffset = offset;
            if (_logScroll == null) return;
            if (!wasActive)
                _logScroll.contentContainer.RegisterCallback<GeometryChangedEvent>(OnLogContentGeometryChanged);
            ApplyPendingLogScrollDeferredAsync().Forget();
        }

        private async UniTaskVoid ApplyPendingLogScrollDeferredAsync()
        {
            try
            {
                await UniTask.Delay(50, DelayType.Realtime, cancellationToken: _lifetimeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            ApplyPendingLogScroll();
        }

        private void OnLogContentGeometryChanged(GeometryChangedEvent evt)
        {
            ApplyPendingLogScroll();
        }

        private void ApplyPendingLogScroll()
        {
            if (_disposed || !_pendingLogScrollActive || _logScroll == null) return;
            var contentHeight = _logScroll.contentContainer.layout.height;
            var viewportHeight = _logScroll.layout.height;
            if (float.IsNaN(contentHeight) || float.IsNaN(viewportHeight) ||
                contentHeight <= 0f || viewportHeight <= 0f)
                return;
            _logScroll.scrollOffset = _pendingLogScrollToBottom
                ? new Vector2(0f, Mathf.Max(0f, contentHeight - viewportHeight))
                : new Vector2(0f, _pendingLogScrollOffset.y);
            _pendingLogScrollActive = false;
            _logScroll.contentContainer.UnregisterCallback<GeometryChangedEvent>(OnLogContentGeometryChanged);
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
            if (_selectedItem != null && !_filteredItems.Contains(_selectedItem))
            {
                _selectedItem = null;
                _selectedRow = null;
                _selectedGlobalLineIndex = -1;
                _selectedKey = string.Empty;
            }
            else if (_selectedItem != null)
            {
                _selectedGlobalLineIndex = _selectedItem.GlobalLineIndex;
                _selectedKey = _selectedItem.Key;
            }

            _selectedRow = null;
            var followTail = IsLogScrollAtBottom();
            var previousOffset = _logScroll.scrollOffset;
            var hadRows = _logRows.childCount > 0;
            _logRows.Clear();
            foreach (var item in _filteredItems)
            {
                var row = MakeLogRow();
                BindLogRow(row, item);
                if (_selectedItem != null && ReferenceEquals(item, _selectedItem))
                {
                    _selectedRow = row;
                    row.AddToClassList("utkp-console-row--selected");
                }

                _logRows.Add(row);
            }

            _emptyLabel.EnableInClassList("utkp-console-hidden", filtered.Count > 0);
            _emptyLabel.text = string.IsNullOrWhiteSpace(_searchText)
                ? "label.console.empty".S()
                : "label.console.no_results".S();
            RenderDetail(_selectedItem);
            RequestLogScroll(!hadRows || followTail, previousOffset);
        }

        private VisualElement MakeLogRow()
        {
            var row = new VisualElement();
            row.AddToClassList("utkp-console-row");
            row.RegisterCallback<ContextClickEvent>(evt =>
            {
                if (evt.button != 1 || row.userData is not ConsoleLogItem item) return;
                evt.StopPropagation();
                if (!ReferenceEquals(_selectedItem, item)) SelectItem(item, row, false);
                ShowLogContextMenu(item);
            });
            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0 || row.userData is not ConsoleLogItem item) return;
                if (evt.clickCount >= 2)
                {
                    OpenEntryFile(item);
                    evt.StopPropagation();
                    return;
                }

                SelectItem(item, row);
            });
            return row;
        }

        private static string SanitizeTextForLabel(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\\') < 0) return text;
            var builder = new StringBuilder(text.Length + 8);
            for (var i = 0; i < text.Length; i++)
            {
                builder.Append(text[i]);
                if (text[i] == '\\' && i + 1 < text.Length &&
                    (text[i + 1] == 'u' || text[i + 1] == 'U'))
                    builder.Append('\u200B');
            }

            return builder.ToString();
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

            var maxLines = ConsoleOptions.MaxLines;
            var lineCount = Math.Min(maxLines, item.Lines.Count);
            for (var i = 0; i < lineCount; i++)
            {
                var text = SanitizeTextForLabel(item.Lines[i]);
                if (i == lineCount - 1 && item.Lines.Count > maxLines) text += " \u2026";
                var label = new Label(text)
                {
                    pickingMode = PickingMode.Ignore,
                    enableRichText = true,
                    parseEscapeSequences = false
                };
                label.AddToClassList("utkp-console-line");
                ApplyLogFont(label);
                ApplyMonospace(label);
                content.Add(label);
            }

            if (ConsoleOptions.Collapse && item.Count > 0)
            {
                var countLabel = new Label(item.Count.ToString()) { pickingMode = PickingMode.Ignore };
                countLabel.AddToClassList("utkp-console-count-badge");
                var fontSize = ConsoleOptions.LogFontSize;
                var badgeSize = Mathf.Max(18f, fontSize + 7f);
                countLabel.style.fontSize = Mathf.Max(9, fontSize - 1);
                countLabel.style.height = badgeSize;
                countLabel.style.minWidth = badgeSize;
                countLabel.style.borderTopLeftRadius = badgeSize * 0.5f;
                countLabel.style.borderTopRightRadius = badgeSize * 0.5f;
                countLabel.style.borderBottomLeftRadius = badgeSize * 0.5f;
                countLabel.style.borderBottomRightRadius = badgeSize * 0.5f;
                countLabel.style.marginTop = Mathf.Max(1f, (fontSize - ConsoleOptions.DefaultLogFontSize) * 0.5f + 1f);
                element.Add(countLabel);
            }
        }

        private void SelectItem(ConsoleLogItem item, VisualElement row, bool pingContext = true)
        {
            if (_selectedRow != null) _selectedRow.RemoveFromClassList("utkp-console-row--selected");
            _selectedItem = item;
            _selectedRow = row;
            _selectedGlobalLineIndex = item.GlobalLineIndex;
            _selectedKey = item.Key;
            row.AddToClassList("utkp-console-row--selected");
            RenderDetail(item);
            _overlay.Focus();
            if (pingContext && item.Context != null) SelectAndPing(item.Context);
        }

        private void OpenEntryFile(ConsoleLogItem item)
        {
            if (!string.IsNullOrEmpty(item.File) && TryNormalizeOpenPath(item.File, out var itemPath))
            {
                OpenFileAtLine(itemPath, item.Line, item.Column);
                return;
            }

            foreach (var rawLine in item.Lines)
            {
                if (!TryFindFileReference(rawLine, out var path, out var lineNumber, out var column, out _, out _))
                    continue;
                if (!TryNormalizeOpenPath(path, out var openPath)) continue;
                OpenFileAtLine(openPath, lineNumber, column);
                return;
            }
        }

        private void RenderDetail(ConsoleLogItem? item)
        {
            if (_detailContent == null) return;
            var itemChanged = !ReferenceEquals(_renderedDetailItem, item);
            _detailContent.Clear();
            _detailLinks.Clear();
            UpdateDetailActions(item);
            if (itemChanged) ClearDetailFeedback();
            if (item == null)
            {
                _renderedDetailItem = null;
                return;
            }

            var builder = new StringBuilder();
            var hasAnyLink = false;
            foreach (var rawLine in item.Lines)
            {
                if (builder.Length > 0) builder.Append('\n');
                if (TryFindFileReference(rawLine, out var path, out var lineNumber, out var column, out var start,
                        out var length) &&
                    TryNormalizeOpenPath(path, out var openPath))
                {
                    var index = _detailLinks.Count;
                    _detailLinks.Add(new DetailLink(openPath, lineNumber, column));
                    var matched = rawLine.Substring(start, length);
                    builder.Append(rawLine, 0, start);
                    builder.Append("<a href=\"").Append(index).Append("\"><color=#6CB6FF>").Append(matched)
                        .Append("</color></a>");
                    builder.Append(rawLine, start + length, rawLine.Length - start - length);
                    hasAnyLink = true;
                }
                else
                {
                    builder.Append(rawLine);
                }
            }

            var label = new Label(SanitizeTextForLabel(builder.ToString()))
            {
                pickingMode = PickingMode.Position,
                enableRichText = true,
                parseEscapeSequences = false,
                focusable = true
            };
            label.AddToClassList("utkp-console-detail-line");
            ApplyLogFont(label);
            ApplyMonospace(label);
            if (hasAnyLink) label.RegisterCallback<PointerUpLinkTagEvent>(OnDetailLinkUp);
            _detailContent.Add(label);
            try
            {
                label.selection.isSelectable = true;
                label.selection.selectionColor = new Color(0.18f, 0.36f, 0.56f, 0.85f);
                label.selection.cursorColor = Color.white;
                label.selection.doubleClickSelectsWord = true;
                label.selection.tripleClickSelectsLine = true;
            }
            catch (Exception)
            {
                // Text selection may be unavailable on older editor versions.
            }

            if (itemChanged)
            {
                _renderedDetailItem = item;
                _detailScroll.scrollOffset = Vector2.zero;
            }

            if (item.Context != null)
            {
                var context = item.Context;
                var contextButton = new Button();
                contextButton.AddToClassList("utkp-console-detail-context-button");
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
                BindTooltip(contextButton, "label.console.select_object_tooltip");
                contextButton.clicked += () => SelectAndPing(context);
                _detailContent.Add(contextButton);
            }
        }

        private void OnDetailLinkUp(PointerUpLinkTagEvent evt)
        {
            if (evt.button != 0) return;
            if (evt.target is TextElement textElement && textElement.selection != null &&
                textElement.selection.HasSelection()) return;
            if (!int.TryParse(evt.linkID, out var index) || index < 0 || index >= _detailLinks.Count) return;
            var link = _detailLinks[index];
            OpenFileAtLine(link.Path, link.Line, link.Column);
            evt.StopPropagation();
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

        private static bool IsBreakAfter(char c)
        {
            return c == '/' || c == '\\' || c == '.' || c == '_' || c == '(' || c == ')' || c == '[' || c == ']' ||
                   c == ',' || c == ';' || c == ':' || c == '=' || c == '&' || c == '?';
        }

        private static string InsertWrapOpportunities(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var builder = new StringBuilder(text.Length + 16);
            var inTag = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                builder.Append(c);
                if (inTag)
                {
                    if (c == '>') inTag = false;
                    continue;
                }

                if (c == '<')
                {
                    inTag = true;
                    continue;
                }

                if (IsBreakAfter(c) && i + 1 < text.Length && text[i + 1] != '\u200B' && text[i + 1] != ' ')
                    builder.Append('\u200B');
            }

            return builder.ToString();
        }

        private static void AddHiddenFrameMatcher(MethodInfo? method)
        {
            var declaringType = method?.DeclaringType;
            if (method == null || declaringType == null) return;
            AddHiddenFrameMatcherName(declaringType.Name, method.Name);
        }

        private static void AddHiddenFrameMatcherName(string typeName, string methodName)
        {
            if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(methodName)) return;
            if (!HiddenFrameMatcherKeys.Add(typeName + ":" + methodName)) return;
            HiddenFrameMatchers.Add((typeName, methodName));
            _hiddenFrameMatchersChanged = true;
        }

        private static void EnsureHiddenFrameScan()
        {
            if (_hiddenFrameScanStarted) return;
            _hiddenFrameScanStarted = true;
            try
            {
                if (ConsoleWindowType != null &&
                    Reflect.For(ConsoleWindowType).Field("s_MethodsToHideInCallstack")
                        .TryGet<IEnumerable<MethodInfo>>(out var nativeMethods) && nativeMethods != null)
                {
                    foreach (var method in nativeMethods) AddHiddenFrameMatcher(method);
                }
            }
            catch (Exception)
            {
                // Fall through to attribute scanning below.
            }

            var hideAttribute = ReflectionUtils.FindType("UnityEngine.HideInCallstackAttribute");
            var stackTraceHiddenAttribute = ReflectionUtils.FindType("System.Diagnostics.StackTraceHiddenAttribute");
            _hiddenFrameMatchersChanged = false;
            if (hideAttribute == null && stackTraceHiddenAttribute == null) return;

            Assembly[] assemblies;
            try
            {
                assemblies = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(assembly => !assembly.IsDynamic)
                    .ToArray();
            }
            catch (Exception)
            {
                return;
            }

            ScanHiddenFrameMatchersAsync(assemblies, hideAttribute, stackTraceHiddenAttribute).Forget();
        }

        private static async UniTaskVoid ScanHiddenFrameMatchersAsync(Assembly[] assemblies,
            Type? hideAttribute, Type? stackTraceHiddenAttribute)
        {
            List<(string TypeName, string MethodName)> found;
            try
            {
                found = await UniTask.RunOnThreadPool(
                    () => ScanAssembliesForHiddenFrames(assemblies, hideAttribute, stackTraceHiddenAttribute),
                    cancellationToken: CancellationToken.None);
            }
            catch (Exception)
            {
                return;
            }

            await UniTask.SwitchToMainThread();
            foreach (var pair in found) AddHiddenFrameMatcherName(pair.TypeName, pair.MethodName);
            if (_hiddenFrameMatchersChanged)
            {
                _hiddenFrameMatchersChanged = false;
                ReloadAllViewsForHiddenFrameMatchers();
            }
        }

        private static List<(string TypeName, string MethodName)> ScanAssembliesForHiddenFrames(Assembly[] assemblies,
            Type? hideAttribute, Type? stackTraceHiddenAttribute)
        {
            var found = new List<(string TypeName, string MethodName)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assembly in assemblies)
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException exception)
                {
                    types = exception.Types.Where(type => type != null).Cast<Type>().ToArray();
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var type in types) ScanTypeForHiddenFrames(type, hideAttribute, stackTraceHiddenAttribute, found, seen);
            }

            return found;
        }

        private static void ScanTypeForHiddenFrames(Type type, Type? hideAttribute, Type? stackTraceHiddenAttribute,
            List<(string TypeName, string MethodName)> found, HashSet<string> seen)
        {
            if (type == null) return;
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.Instance | BindingFlags.Static);
            }
            catch (Exception)
            {
                return;
            }

            foreach (var method in methods)
            {
                try
                {
                    if ((hideAttribute == null || !method.IsDefined(hideAttribute, false)) &&
                        (stackTraceHiddenAttribute == null || !method.IsDefined(stackTraceHiddenAttribute, false)))
                        continue;
                    var typeName = method.DeclaringType?.Name;
                    if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(method.Name)) continue;
                    var nonNullTypeName = typeName!;
                    if (!seen.Add(nonNullTypeName + ":" + method.Name)) continue;
                    found.Add((nonNullTypeName, method.Name));
                }
                catch (Exception)
                {
                    // Ignore types whose methods cannot be inspected.
                }
            }
        }

        private static void ReloadAllViewsForHiddenFrameMatchers()
        {
            if (Views.Count == 0) return;
            foreach (var view in Views.Values.ToList())
            {
                if (view._disposed) continue;
                try
                {
                    view.ReloadLogs();
                    view._window.Repaint();
                }
                catch (Exception)
                {
                    // Keep the Console usable if one view cannot reload.
                }
            }
        }

        private static List<(string TypeName, string MethodName)> GetHiddenFrameMatchers()
        {
            EnsureHiddenFrameScan();
            return HiddenFrameMatchers;
        }

        private static bool LineMatchesHiddenFrame(string line, List<(string TypeName, string MethodName)> matchers)
        {
            if (string.IsNullOrEmpty(line)) return false;
            foreach (var matcher in matchers)
            {
                var needle = ":" + matcher.MethodName;
                var searchFrom = 0;
                while (searchFrom < line.Length)
                {
                    var position = line.IndexOf(needle, searchFrom, StringComparison.Ordinal);
                    if (position < 0) break;
                    var after = position + needle.Length;
                    if (after >= line.Length || line[after] == ' ' || line[after] == '(' || line[after] == '<' ||
                        line[after] == '[')
                    {
                        if (line.IndexOf(matcher.TypeName, 0, position, StringComparison.Ordinal) >= 0) return true;
                    }

                    searchFrom = position + 1;
                }
            }

            return false;
        }

        private static List<string> ApplyStripCallstack(List<string> lines)
        {
            if (lines.Count <= 1) return lines;
            var matchers = GetHiddenFrameMatchers();
            if (matchers.Count == 0) return lines;
            var visible = new List<string>(lines.Count);
            foreach (var line in lines)
            {
                if (!LineMatchesHiddenFrame(line, matchers)) visible.Add(line);
            }

            return visible.Count == lines.Count ? lines : visible;
        }

        private static List<string> ApplyMoveHiddenCallstackToEnd(List<string> lines)
        {
            if (lines.Count <= 1) return lines;
            var matchers = GetHiddenFrameMatchers();
            if (matchers.Count == 0) return lines;
            var visible = new List<string>(lines.Count);
            var hidden = new List<string>();
            foreach (var line in lines)
            {
                if (LineMatchesHiddenFrame(line, matchers)) hidden.Add(line);
                else visible.Add(line);
            }

            if (hidden.Count == 0 || visible.Count == 0) return lines;
            visible.AddRange(hidden);
            return visible;
        }

        private Font? GetMonospaceFont()
        {
            if (_monospaceFontResolved) return _monospaceFont;
            _monospaceFontResolved = true;
            try
            {
                if (ConsoleWindowType != null &&
                    Reflect.For(ConsoleWindowType).Field("m_MonospaceFont").TryGet<Font>(out var nativeFont) &&
                    nativeFont != null)
                    _monospaceFont = nativeFont;
                if (_monospaceFont == null)
                    _monospaceFont = EditorGUIUtility.Load("Fonts/RobotoMono-Regular.ttf") as Font;
                if (_monospaceFont == null)
                    _monospaceFont = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Courier New" }, 11);
            }
            catch (Exception)
            {
                _monospaceFont = null;
            }

            return _monospaceFont;
        }

        private static void ApplyLogFont(Label label)
        {
            label.style.fontSize = ConsoleOptions.LogFontSize;
        }

        private void ApplyMonospace(Label label)
        {
            if (!ConsoleOptions.Monospace) return;
            var font = GetMonospaceFont();
            if (font == null) return;
            try
            {
                label.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromFont(font));
            }
            catch (Exception)
            {
                // Ignore unsupported font definition on this editor version.
            }
        }

        private bool IsOverDetailSplitter(Vector2 panelPosition)
        {
            if (_detailSplitter == null) return false;
            var bounds = _detailSplitter.worldBound;
            return panelPosition.x >= bounds.xMin && panelPosition.x <= bounds.xMax &&
                   panelPosition.y >= bounds.yMin - 3f && panelPosition.y <= bounds.yMax + 3f;
        }

        private float ClampDetailHeight(float height)
        {
            var bodyHeight = _body != null ? _body.layout.height : 300f;
            if (float.IsNaN(bodyHeight) || bodyHeight <= 0f) bodyHeight = 300f;
            var max = Mathf.Max(48f, bodyHeight - 48f);
            return Mathf.Clamp(height, 48f, max);
        }

        private void OnOverlayPointerDownForDetail(PointerDownEvent evt)
        {
            if (evt.button != 0 || _resizingDetail) return;
            if (!IsOverDetailSplitter(evt.position)) return;
            _resizingDetail = true;
            _detailHovered = true;
            _detailDragStartY = evt.position.y;
            _detailDragStartHeight = _detailHeight;
            try
            {
                _overlay.CapturePointer(evt.pointerId);
            }
            catch (Exception)
            {
                // Pointer capture is best-effort.
            }

            evt.StopPropagation();
            _window.Repaint();
        }

        private void OnOverlayPointerMoveForDetail(PointerMoveEvent evt)
        {
            if (_disposed) return;
            if (_resizingDetail)
            {
                var delta = evt.position.y - _detailDragStartY;
                _detailHeight = ClampDetailHeight(_detailDragStartHeight - delta);
                _detailArea.style.height = _detailHeight;
                _detailHovered = true;
                _window.Repaint();
                return;
            }

            var hovered = IsOverDetailSplitter(evt.position);
            if (hovered == _detailHovered) return;
            _detailHovered = hovered;
            _window.Repaint();
        }

        private void OnOverlayPointerLeaveForDetail(PointerLeaveEvent evt)
        {
            if (_resizingDetail || !_detailHovered) return;
            _detailHovered = false;
            _window.Repaint();
        }

        private void OnOverlayPointerUpForDetail(PointerUpEvent evt)
        {
            EndDetailResize(evt.pointerId);
        }

        private void OnOverlayPointerCancelForDetail(PointerCancelEvent evt)
        {
            EndDetailResize(evt.pointerId);
        }

        private void EndDetailResize(int pointerId)
        {
            if (!_resizingDetail) return;
            _resizingDetail = false;
            try
            {
                if (_overlay.HasPointerCapture(pointerId)) _overlay.ReleasePointer(pointerId);
            }
            catch (Exception)
            {
                // Pointer capture may already be released.
            }

            ConsoleOptions.DetailHeight = _detailHeight;
            _window.Repaint();
        }

        private void DrawDetailSplitterCursor()
        {
            if (_disposed || _detailSplitter == null || _overlay == null) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (_pendingMenu != null)
            {
                if (_pendingMenuRepaints > 0)
                {
                    _pendingMenuRepaints--;
                    _window.Repaint();
                }
                else
                {
                    var menu = _pendingMenu;
                    _pendingMenu = null;
                    menu.ShowAsContext();
                    return;
                }
            }

            var splitterBounds = _detailSplitter.worldBound;
            var overlayBounds = _overlay.worldBound;
            var rect = new Rect(splitterBounds.xMin - overlayBounds.xMin, splitterBounds.yMin - overlayBounds.yMin - 3f,
                splitterBounds.width, splitterBounds.height + 6f);
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeVertical);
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
