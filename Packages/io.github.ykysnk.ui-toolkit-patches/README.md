# UI Toolkit Patches

Editor-only patches for Unity that replace the Animator state machine inspector and the Prefab Overrides window
with UI Toolkit views.

[Documentation](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Overview.html)

## Installation

The package is `io.github.ykysnk.ui-toolkit-patches`, distributed through the repository at
<https://t2penbix99wcoxkv3a4g.github.io/VPM/>. Add that listing to ALCOM or the VPM CLI, then install the package.

It depends on `io.github.ykysnk.utils` and `io.github.ykysnk.localization`, which VPM installs with it. The editor
assembly also uses UniTask from VRChat SDK Base (`com.vrchat.base`); it is referenced directly by the assembly and not
listed in `package.json`, because VPM does not support UPM dependencies there. Unity 2022.3 or newer.

## What is included

| Feature | What it does |
| --- | --- |
| Animator State Machine Inspector | A UI Toolkit view in place of Unity's Animator state machine inspector |
| Prefab Overrides Window | A UI Toolkit view in place of Unity's Prefab Overrides window |
| Prefab Comparison | Source and override columns, Revert and Apply in the override comparison popup |
| Preferences | Switches for overrides, memory cleanup options and the language selector |
| Memory maintenance | Periodic and manual unused-asset cleanup, armature-lock and NDMF preview throttles |

### Animator State Machine Inspector

Replaces Unity's Animator state machine inspector with a UI Toolkit view. State machine behaviours with UI Toolkit
inspectors render their UI Toolkit trees; behaviours with IMGUI inspectors keep using their own editors inside the
view. The header carries help, preset and more buttons, plus Add Behaviour. The behaviour context menu offers Edit
Script, Reset, Save changes in PlayMode, Remove, Move Up/Down, Copy and Paste Behaviour As New/Values. If an error
occurs, the view falls back to the native inspector.

### Prefab Overrides Window

Replaces Unity's Prefab Overrides window and its comparison popup with UI Toolkit views driven by Unity's own data.
It includes the override tree, Revert/Apply All and Revert/Apply Selected, the unused overrides button, warnings and
help boxes, and Escape to close.

### Prefab Comparison

The comparison popup shows Prefab Source and Override columns with Revert and an Apply dropdown. Component editors
that provide a UI Toolkit inspector render with UI Toolkit; IMGUI-only editors continue inside an `IMGUIContainer`.
Property context menus (Copy Property Path, Apply to Prefab, Revert, etc.) keep working. Tall content scrolls
within a capped height. The popup opens wider by default and can be resized by dragging either side edge; the chosen
width is remembered across popups. Added-only and removed-only previews open at half the comparison width.

### Preferences

`Preferences > UI Toolkit Patches` is a UI Toolkit page (UXML/USS) with grouped cards, inline descriptions and a
live language picker (English, Japanese, Simplified Chinese, Traditional Chinese). It has options to disable the
Animator State Machine Inspector override and the Prefab Overrides window override. Both are enabled by default;
disabling one returns Unity's native IMGUI view. A dedicated Project Browser section groups Rewrite Project Browser,
Show File Suffix (on by default) and the project row appearance options (all on by default): Alternating Row
Backgrounds, Folder & Subasset Hierarchy Lines, Folder Content Overlay, Custom Icon Overlays, Asset Marker Colors,
Unitypackage Import Highlight, Prefab Info Badges, Material Variant Badge, Material Render Queue Badge and Material
Shader Badge. A separate Console section contains the Rewrite Console Window toggle and the Console options (Sync
with Unity Console Settings, Collapse, Show Timestamp, Strip logging callstack mode, Use Monospace font, Log Entry
Lines, Clear on Play/Build/Recompile and Error Pause). A Project & Search Tools section groups the picker, previewer
and Unity Search options. Sliders
for cleanup and update-rate settings disable themselves while their toggle is off.

Performance and memory options (all disabled by default):

- **Auto Unload Unused Assets** (default off, interval default 120 seconds): when enabled, periodically calls
  `EditorUtility.UnloadUnusedAssetsImmediate(true)` while the editor is idle, skipped while compiling, importing,
  playing or building. When a cleanup frees less than 16 MB, the automatic interval backs off up to 4x (capped at
  3600 seconds), because on a large project each call still scans the loaded objects for ~350 ms on the main thread
  even when it releases almost nothing. A memory-pressure check every 5 seconds also runs cleanup when allocated
  memory is above the threshold (default 2048 MB) and has grown by at least 256 MB since the last cleanup, with a
  30 second cooldown. A **Clean Up Editor Memory Now** button (and `Tools > UI Toolkit Patches > Clean Up Editor
  Memory` menu) is always available and runs a full managed garbage collection on demand.
- **Trim Working Set After Cleanup (Windows)** (default off): calls `SetProcessWorkingSetSize(-1, -1)` after
  cleanup to page out unused working-set pages; lowers reported memory but can briefly reload pages from disk.
- **Throttle Modular Avatar Armature Lock** (default off): runs Modular Avatar's armature-lock editor update at
  30 Hz instead of every editor tick, reducing per-frame CPU and Burst job scheduling on avatars with many merged
  armatures (measured ~0.44 ms/frame in a large project; preview transforms may lag up to 33 ms).
- **Throttle NDMF Property Monitor** (default off): runs NDMF's `PropertyMonitor.CheckAllObjects` recheck at 30 Hz
  instead of every editor update. While an NDMF preview is active this monitor walks every registered object
  (~385 in a large project) and fires its listeners on each focused frame (measured ~2 ms/frame); throttling saves
  that CPU while preview property changes may lag up to 33 ms.
- **Speed Up Advanced Object Picker** (default off): removes the unindexed `adb` (Asset Database) provider from
  Unity's advanced object picker context. That provider enumerates every matching asset with
  `HierarchyProperty.pptrValue`, which loads the full asset data (a Texture filter loads every Texture2D); the
  indexed Project and Hierarchy providers stay and return filter-only searches such as `t:Texture` in milliseconds.
  Built-in Unity resources are no longer listed in the picker while enabled.
- **Fix Asset Previewer Repaint Loop** (default off): patches Asset Previewer so its hover preview no longer forces
  Unity's IMGUI Project window to repaint on every editor update while the cursor rests over an item. In a large
  project the Project window repaint costs ~9 ms/frame (~half a core); the preview still follows mouse movement and
  hides when the cursor leaves.
- **Speed Up Unity Search Index** (default off): excludes serialized object properties from Unity's default Search
  index (`UserSettings/Search.index`). Property indexing walks every serialized object property of every asset and
  makes the index much larger and slower to build and refresh; file, type, label, and folder searches keep working,
  but `p:` property queries no longer match assets. Toggling the option reloads the default Unity Search index and
  builds the index artifact for the selected mode in the background.
- **Fix Unity Search Folder Error** (default off): fixes Unity's `AssetProvider.ComputeSearchDocumentScore` throwing
  `IndexOutOfRangeException` on folder paths that end with `/` during filter-only queries; leaves the folder's score
  unchanged instead and prevents `Failed to get fetch Project provider items` from aborting the Project results.
- **Rewrite Project Browser (Trial)** (default off): replaces the Project window's IMGUI content with a UI Toolkit
  view while keeping the native Project window as the host, so focus, layout, the Project tab, and UI Toolkit toolbar
  extensions attached to the Project window keep working. Includes the native Favorites saved-search tree (All Materials,
  All Models, All Prefabs from `SavedSearchFilters`, custom saved searches, and browser bookmarks added from the
  `Assets/Add to Favorites` menu), a persistent search scope bar (All / In Packages / In Assets / Selected
  folder), an in-field clear button, and project-wide or scoped search via `AssetDatabase.FindAssets`; clicking a
  folder while searching exits search and browses that folder. Folder icons show small content-type overlays for the
  files inside, and a thin draggable pane divider, the framed
  Create (+) menu with a dropdown arrow, a rounded project search box with an embedded magnifier and
  advanced Search window jump button, square framed type/label/import-log filter buttons with hover highlight and
  native searchable `PopupList` menus, Save search, hidden packages visibility toggle with the hidden package count
  (state persisted per project and refreshed on package registration changes), resizable two-column folder tree
  built on UI Toolkit `TreeView` (Favorites, Assets and Packages expansion state persisted; Favorites defaults to open),
  registered package nodes shown by
  package display name, breadcrumb bar with package display names and clickable arrow menus listing subfolders
  (including after the current folder), UI Toolkit `TreeView` asset list with native foldout arrows for collapsible
  subassets, natural base-name sorting, empty-folder hint,
  bottom selected-path bar with an item icon and an icon-size slider (leftmost is list/tree mode; dragging right
  switches to icon grid; grid cells load async `AssetPreview` thumbnails for models, materials and other assets;
  normal browsing and search results keep independent size settings, defaulting to list 16px for browsing and
  32px grid for search), and
  Unity's native `Assets/` context menu for rows, the folder tree and empty areas; right-clicking a file or folder
  selects that item (including its tree row) before the context menu opens. Assets and folders can be dragged onto
  folder rows in the tree/list or breadcrumb segments to move them with
  `AssetDatabase.MoveAsset`; drags also start a native `DragAndDrop` operation, so tools such as Editor Patcher's
  Object Shelf tray can react to and accept the dragged asset. Files and folders dragged from the OS file manager into
  the right pane, a folder row or a breadcrumb segment are copied into the target `Assets` folder (name collisions get
  a numbered suffix, `.unitypackage` files open the package importer); dragging into the current folder works anywhere
  in the right pane. Folder and subasset hierarchy guide lines, folder
  content overlays, custom icon overlays, asset marker highlights, unitypackage import highlights, and prefab/material
  info badges (render queue, shader, variant, prefab type) are drawn with UI Toolkit elements in the rows themselves;
  in search results badges follow the full asset location instead of overlapping it. The toolbar also carries
  Back/Forward folder navigation history buttons (also Ctrl+[ / Ctrl+]), a
  favorite toggle button (adding or removing the selected asset or folder from Favorites) and a Tags button. The
  Tags popup creates named tags with a color picker and hex input, toggles assignments on the selected assets/folders
  and deletes tags; tags are stored per project, drawn as colored badges on asset rows, and listed in a
  left-tree Tags section grouped by tag name so assets or folders with several tags appear under every matching
  group. Selecting a tag group filters the right pane to its assets. When lilEditorToolbox is installed, its
  UnityEnginepackage selector button is replaced with a UI Toolkit toolbar button using the same icon, import
  history and popup-menu behavior; its own toolbar root is hidden while the rewrite is active. Extension callbacks
  (`EditorApplication.projectWindowItemOnGUI` and `projectWindowItemInstanceOnGUI`) are still invoked through an
  IMGUIContainer overlay with matching native indentation rects, including subasset rows, so other editor plugins and
  custom project extension components keep receiving their callbacks. While the rewrite is active, the built-in
  lilEditorToolbox Project Extension components are patched to skip their own IMGUI drawing so they do not double-draw
  over the UI Toolkit decorations, while the callback events themselves remain connected. Right-click context menus
  are queued until after a repaint so the clicked row is visibly highlighted before the native menu opens. Assets and
  folders can be renamed inline with F2 or the native `Assets/Rename` context-menu command; Enter opens the selected
  asset, Ctrl+F focuses the search field, Escape clears the active search and Delete / Ctrl+D / Ctrl+C / Ctrl+X /
  Ctrl+V use Unity's native asset commands. When YKYToolkit is installed,
  Delete is routed to its Delete Selected command first so its custom delete dialog and protections apply. Selected
  rows keep their blue selection highlight when the Project window is not focused. The folder tree width is saved per
  project. Clicking a blank area in the asset
  list clears the current file or folder selection, and interactive Project Browser and Console controls use USS
  background/color transitions for hover and selection changes. Turn off to restore the native Project window.
- **Show File Suffix in Project Browser** (default on): appends the file extension (for example `.cs`, `.prefab`,
  `.asset`) to asset names in the rewritten Project Browser; turn it off to show names without extensions.
- **Rewrite Console Window (Trial)** (default off): replaces Unity's native Console window content with a UI Toolkit
  view while keeping the native Console window, tab and log store. Clear on Play, Clear on Build, Clear on Recompile and
  Error Pause always read from and write to Unity's native Console settings. The remaining options are stored in
  EditorPrefs independently; enabling Sync with Unity Console Settings makes those options read from and write to
  Unity's native flags and `ConsoleWindowLogLineCount` instead. The callstack strip mode is always independent from
  Unity's boolean setting. The toolbar carries Clear with a dropdown (Clear on Play, Clear on Build, Clear on Recompile),
  Collapse,
  Error Pause, the native Editor / player connection dropdown, a Settings menu, a search field and clickable
  info/warning/error counters. The Settings menu and the Preferences Console section expose the same options: Sync
  with Unity Console Settings, Collapse, Show Timestamp, Strip logging callstack mode (None, Strip logging callstack,
  or Move hidden frames to end (default)), Use Monospace font, Log Entry/1-10 Lines (the per-block line limit,
  default 4 lines), Clear on Play/Build/Recompile, Error Pause and the native Stack Trace Logging submenu. Log blocks
  in the scrolling list show the native icon, a duplicate count bubble
  when Collapse is active and up to the configured number of single-line clipped message/stack lines. Log order is
  chronological by latest occurrence: whenever a new log arrives, including an identical duplicate, its entry moves to
  the bottom and its timestamp updates, whether Collapse is on or off. The resizable bottom detail panel has a toolbar
  with Copy Log and Open Source buttons (with copied feedback), shows the full selected log with wrap, multi-line text
  selection/copy and clickable file-path hyperlinks (compiler messages and stack frames open at the recorded line);
  hyperlinks are only present in the detail panel. Right-clicking a log block opens a menu to copy the full log, copy
  only its message, open its source file, or select/ping its context object; right-clicking empty list space can copy
  all currently visible logs or clear the Console. Single-clicking a log block selects it and, when the log was created
  with an object context, selects and pings that object; if there is no context it only selects the block.
  Double-clicking a log block opens its source file. The list follows new logs when already at the bottom and preserves
  the scroll position when scrolled up. Ctrl+F focuses the search field, Escape clears it, and when a log block is
  selected the Up/Down arrows move the selection, Enter opens its source and Ctrl+C copies the selected log. The
  callstack strip mode has three choices: None leaves the
  stack untouched; Strip logging callstack removes frames whose methods are marked with `HideInCallstack` or
  `StackTraceHidden` (Unity-like stripping extended to both attributes); Move hidden frames to end (default) keeps
  those frames but moves them after the visible callstack so the real call site stays first while hidden frames remain
  available at the end. Turn off to restore the native Console window.
- **Project Browser appearance options** (all on by default): **Alternating Row Backgrounds** shades alternate rows
  in the folder tree and asset list/grid; **Folder & Subasset Hierarchy Lines** draws UI Toolkit guide lines between
  folders and subassets; **Folder Content Overlay** overlays a small icon of the dominant file type on folder icons;
  **Custom Icon Overlays** draws per-asset overlay textures from existing Icon Overlay data (read from
  lilEditorToolbox when installed); **Asset Marker Colors** applies marker colors as list row tints and grid icon
  tints; **Unitypackage Import Highlight** highlights assets from the currently selected unitypackage and marks
  folders containing them; **Prefab Info Badges**, **Material Variant Badge**, **Material Render Queue Badge** and
  **Material Shader Badge** append the corresponding info badges to asset-list rows. Asset markers have their own
  toolbar palette button in the rewritten Project Browser that opens a UI Toolkit color dropdown (preset swatches,
  custom color field and Remove Marker); marker colors are stored per project. While the rewrite is active,
  lilEditorToolbox's own asset marker and UnityEnginepackage selector toolbar buttons are hidden and replaced by
  the UI Toolkit favorite, tag and UnityEnginepackage buttons.
- **Limit Editor Update Rate** (default off, 120 Hz default): throttling heavy callbacks can make Unity spin
  `EditorApplication.update` thousands of times per second, which overdrives Armature Lock Burst jobs and other
  per-frame work. When enabled, the limiter sleeps the main thread to the configured rate while editing (skipped
  while compiling, importing, playing or building).
- **Increase Asset Import Workers** (default off, worker count default 8): sets this project's
  `EditorUserSettings.desiredImportWorkerCount` to the configured count (1 to the logical CPU count). More workers
  parallelize batch imports such as packages, textures and models; single-file imports and script domain reloads are
  not sped up. The previous project value is stored while enabled and restored when the option is turned off.
- **Optimize lilEditorToolbox Hierarchy Polygon Counter** (default off): when lilEditorToolbox is installed, replaces
  `PolygonCounter.OnGUI`'s repeated `GetComponentsInChildren<SkinnedMeshRenderer/MeshFilter>()` calls and
  `mesh.triangles` array allocations with a per-frame cached subtree index count. Active child handling matches
  Unity's default `GetComponentsInChildren` behavior and the same polygon count/label is drawn, while large Hierarchy
  repaints avoid repeatedly walking every descendant for each visible row.
- **Optimize Mochie Shader Upgrader** (default off): when Mochie's Unity Shaders is installed, stops package imports
  from mistaking the main `MochieShaderMaterialAutoUpgrade.cs` file for an upgrade-list change and retriggering the
  project-wide scan, prefilters material files by shader GUID, variant parent and version stamp in the background before
  loading only candidate Materials, and replaces the blocking EditorUtility scan/upgrade progress bars with Unity's
  background Progress API and cancellation for the material and animation-clip upgrader flows.

When all options are off, the package stops its maintenance/limiter loops entirely and caches the hot preference
values, so it adds no per-frame EditorPrefs or update callback overhead.

## Links to the other packages

| Package | Why |
| --- | --- |
| [`io.github.ykysnk.utils`](https://github.com/T2PeNBiX99wcoxKv3A4g/VPM.Utils) | Shared editor helpers and the Harmony patch framework |
| [`io.github.ykysnk.localization`](https://github.com/T2PeNBiX99wcoxKv3A4g/VPM.Localization) | The editor strings and language selector |
| `com.vrchat.base` (VRChat SDK Base) | Provides the embedded UniTask runtime used by editor async work |

## Documentation

The documentation site covers both overrides, the comparison popup and the preferences page:

- [Overview](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Overview.html) - what the
  package patches
- [Installation](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Installation.html) - the
  listing and first steps
- [Animator State Machine Inspector](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Animator-State-Machine-Inspector.html) -
  the behaviour list, header buttons and context menu
- [Prefab Overrides Window](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Prefab-Overrides-Window.html) -
  the override tree and its actions
- [Prefab Comparison](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Prefab-Comparison.html) -
  source and override columns, Revert and Apply
- [Preferences](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Preferences.html) - the
  override switches and language selector
- [Features](https://t2penbix99wcoxkv3a4g.github.io/VPM-Docs/en-US/ui-toolkit-patches/Features.html) - what each
  patch changes

The site is available in English, Japanese, Simplified Chinese and Traditional Chinese; the links above open the
English text and the language picker in the corner switches the rest.

## Credits

- [lilEditorToolbox](https://github.com/lilxyzw/lilEditorToolbox) by lilxyzw - inspiration and behavioral reference for
  the Project Browser project-extension features (folder hierarchy lines, file/folder overlay icons, prefab/material
  info badges, asset markers and unitypackage highlighting). The UI Toolkit implementations in this package were
  written independently; no lilEditorToolbox source code was copied.

## License

MIT, see [LICENSE](LICENSE).
