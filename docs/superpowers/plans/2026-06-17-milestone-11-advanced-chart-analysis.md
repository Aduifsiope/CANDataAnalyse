# Milestone 11: Advanced Chart Analysis Plan

> **For agentic workers:** Use TDD. Implement in small reviewable slices and do not commit implementation code before review passes.

## Goal

Add advanced chart analysis on top of the accepted M10 workspace:

- Oscilloscope-style A/B measurement cursors.
- Per-series independent Y display ranges in overlay mode.
- Per-signal `Y轴` buttons that can display multiple physical Y axes in overlay mode.
- `Fit Y Only` and full M11 `Reset Global`.

M11 does not change log parsing, DBC decoding, signal selection, project save, PNG dimensions, or real-time log following.

## Branch And Versioning

- M10 is fast-forward merged into local `master`.
- Branch: `codex/milestone-11-advanced-chart-analysis`
- Plan commit: `milestone 11: define advanced chart analysis plan`
- Implementation code remains uncommitted until review passes.
- Local Git only; do not push GitHub.

## M11A: Measurement Cursors

Add oscilloscope-style A/B measurement cursors without introducing a separate cursor mode.

Acceptance:

- Normal mouse hover readout remains available.
- Toolbar exposes one measurement-cursor toggle, not `Single Cursor` / `Dual Cursor` radio buttons.
- When enabled, the chart shows cursor A and cursor B as two vertical measurement lines.
- Users can place the two cursors to define a time interval.
- Top status displays A time, B time, and `Delta T`.
- Visible series display A value, B value, and `Delta Y`.
- A/B values are nearest real samples only; interpolation points are never selected.
- Equal nearest distances choose the earlier sample.

Implementation notes:

- Keep measurement cursor state in the chart control/controller.
- Do not reparse logs or rebuild source series when toggling cursors.
- Do not make measurement cursor selection mutually exclusive with overlay/stacked chart mode.

## M11B: Independent Y Range Model

Add per-series Y display range state used by overlay rendering.

Acceptance:

- Each visible series has an automatic Y range based on its finite real samples.
- `Fit Y Only` adapts each visible series Y range from the current X window only.
- `Fit X Only` preserves all Y ranges.
- M11 `Reset Global` restores full X range and resets all Y ranges to automatic full-data ranges.
- Hidden series keep their range state but do not affect rendering.
- Hidden series do not consume the 4 visible physical Y-axis quota.
- Same signal names in different messages remain isolated by `ChartSeriesKey`.
- Automatic and user-adjusted Y ranges are distinguishable in the left-side signal value list.
- Ordinary X-range zooming and panning must not mark a series as manually adjusted.

Implementation notes:

- Keep Y range state keyed by `ChartSeriesKey`.
- Remove range state for sources no longer present when `SetSources()` is called.
- M11 does not expose a standalone manual min/max range dialog.

## M11C: Multiple Physical Y Axes

Replace the old Y range editor with direct per-signal axis toggles.

Acceptance:

- Each left-side signal row has a compact `Y轴` button.
- Each left-side signal row acts as the external clickable legend item and toggles curve visibility.
- Clicking `Y轴` toggles that signal's physical Y axis.
- `Y轴` buttons are shown only in overlay mode; stacked per-signal plots already have their own Y axes and do not show these buttons.
- Overlay mode always shows at least one default physical Y axis for visible data.
- Physical Y axes default to the left side.
- Up to 4 physical Y axes can be visible at the same time.
- Clicking another signal's `Y轴` adds its axis when fewer than 4 axes are visible.
- Clicking an active signal's `Y轴` hides that axis.
- Trying to show a fifth physical Y axis is rejected with a readable Chinese message.
- Each visible physical Y axis uses the corresponding signal's color and physical Y range.
- Overlay mode binds each series to its own ScottPlot Y axis using real physical values; it no longer normalizes series to a shared 0..1 axis.
- User-adjusted Y axis ranges are preserved across viewport refreshes instead of being forced back to data min/max.
- Preserved render ranges do not by themselves switch the left-side range label from automatic to manual.
- Direct Y-axis range interaction is committed to controller state when the X range did not change.
- Preserved Y-axis range commits apply only in overlay mode; stacked subplot automatic padding must not mark series as manual.
- Stacked mode keeps per-subplot Y behavior and does not apply overlay normalization.

Implementation notes:

- Do not show a Y range modal/popup for M11.
- The visible axes are the user's physical references for selected signals.
- Keep raw `ChartDisplaySeries` values for plotting and cursor queries.

## Test Plan

- Controller tests:
  - Automatic Y range uses finite real samples.
  - `Fit Y Only` uses current X-window samples.
  - `Reset Global` clears fitted ranges and restores full-time viewport behavior.
  - Same signal names remain isolated by `ChartSeriesKey`.
  - Measurement A/B returns `Delta T` and per-series A/B/`Delta Y` from real samples.

- UI/adapter tests:
  - Overlay/stacked mode controls and measurement cursor toggle are independent.
  - No `Single Cursor` / `Dual Cursor` radio pair remains.
  - No Y range modal window remains.
  - Clicking a left-side signal legend row hides or shows that curve.
  - Signal row `Y轴` buttons toggle membership in the visible physical-axis set.
  - Signal row `Y轴` buttons are hidden in stacked per-signal mode.
  - Overlay mode has a default visible left Y axis before any signal axis is toggled.
  - Overlay normalization uses each series' physical Y range.
  - Visible physical Y axes show their series' physical ranges and colors.
  - Left signal rows show whether each Y range is automatic or manual.
  - Hiding a series frees its physical Y-axis quota.
  - Y-axis-only interaction is persisted, while X-range interaction does not mark series as manual.
  - Stacked mode refreshes do not write subplot padded Y ranges into controller manual range state.
  - PNG export restores A/B measurement cursor visibility after hiding temporary cursor UI for the exported image.
  - The fifth visible physical Y axis is blocked with Chinese feedback.

Final verification:

```powershell
dotnet test D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
dotnet build D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
git diff --check
```

Manual checks:

- Overlay and stacked mode switching.
- Measurement cursor toggle and A/B placement.
- `Delta T`, A value, B value, and `Delta Y` readouts.
- Per-signal `Y轴` buttons show/hide up to 4 physical Y axes.
- Default left Y axis, auto/manual range labels, and user-adjusted range preservation.
- `Fit X Only`, `Fit Y Only`, and `Reset Global`.
- PNG export remains usable and excludes temporary cursor UI.
