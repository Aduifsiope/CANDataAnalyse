# M18: Generation Entry and Window Bounds

## Scope

M18 improves three parts of the desktop workflow that should remain visible and immediately usable on constrained displays:

- `Generate Chart` becomes the primary command in the main toolbar. It receives a distinct primary treatment, a larger hit target, an explicit tooltip, and the `Ctrl+G` shortcut. The shortcut must use the same availability checks and generation path as the button.
- The main window keeps its caption and drag region inside the active monitor work area. On first display and after restore/maximize transitions, its size and top position are clamped so the top edge never renders above the work area. The configured desktop size remains the preferred size when the monitor can accommodate it.
- The CSV template editor accepts CSV files dropped directly onto the editor window. Dropping a CSV loads or replaces the editor preview sample, using the same preview-file validation and parsing path as the existing sample-file selection button.

## Implementation Plan

1. Keep the main-toolbar generation command on the existing generation path, give it the local primary-command style, and route `Ctrl+G` through the same enabled-state check.
2. Clamp the restored main-window bounds to `SystemParameters.WorkArea` after first render and after returning to the normal state. The clamp reduces the preferred minimum size only when the active work area is smaller, so the caption remains reachable.
3. Add a CSV-editor-only drag target with a transient drop overlay. Both the file picker and drop handler call one preview-sample selection method that validates exactly one existing `.csv` file, clears old preview output, updates the selected path, and sets the same localized status.
4. Add focused regression coverage for the primary command contract, work-area clamping, and accepted/rejected CSV preview-sample selection. Run the affected App test project, then the solution build and whitespace check.

## Acceptance

- The generation command is visually distinguishable from normal toolbar commands, remains readable in Chinese and English, and `Ctrl+G` invokes it only when it is enabled.
- A low-resolution monitor opens the application with a reachable title bar. Restored windows remain draggable after resolution/work-area changes.
- In the CSV template editor, dragging one `.csv` file over the window shows a clear drop hint; releasing it loads that file as the preview sample and refreshes the preview/test state.
- CSV template editor drag-and-drop rejects folders, unsupported extensions, and multiple files with localized feedback.
- Dropping a CSV into the CSV template editor does not replace the main workspace log file, does not trigger main-window template auto-discovery, and does not change the current DBC, selected signals, or generated curves.
- The editor drop path and the existing browse button share the same validation, encoding handling, preview parsing, and error messages.
- Existing DBC/CSV import, generation cancellation, exports, realtime following, and localization behavior remain unchanged.

## Exclusions

- No new generation workflow, no hotkey customization UI, no window-position persistence, and no changes to parsing or chart rendering.
- No DBC/log import behavior is added to the CSV template editor; drag-and-drop there is only for selecting the CSV preview sample used while editing a template.
