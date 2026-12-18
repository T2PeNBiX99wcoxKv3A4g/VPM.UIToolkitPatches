# UI Toolkit Patches

Patches for Unity UI Toolkit.

## Animator State Machine Inspector

Replaces Unity's Animator state machine inspector with a UI Toolkit view. State machine behaviours with UI Toolkit inspectors render their UI Toolkit trees; behaviours with IMGUI inspectors keep using their own editors inside the view.

## Prefab Overrides Window

Replaces Unity's Prefab Overrides window and its override comparison popup with UI Toolkit views. The override tree and actions stay driven by Unity's own data. The comparison popup hosts the source and override inspectors inside UI Toolkit, so property context menus such as Copy Property Path, Apply to Prefab and Revert keep working, and the Apply dropdown is shown with a UI Toolkit dropdown menu.

## Preferences

`Preferences > UI Toolkit Patches` has options to disable the Animator State Machine Inspector override and the Prefab Overrides window override. Both are enabled by default.
