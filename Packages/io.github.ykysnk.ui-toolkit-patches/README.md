# UI Toolkit Patches

Patches for Unity UI Toolkit.

## Animator State Machine Inspector

Replaces Unity's Animator state machine inspector with a UI Toolkit view. State machine behaviours with UI Toolkit inspectors render their UI Toolkit trees; behaviours with IMGUI inspectors keep using their own editors inside the view.

## Preferences

`Preferences > UI Toolkit Patches` has an option to disable the Animator State Machine Inspector override. The override is enabled by default.
