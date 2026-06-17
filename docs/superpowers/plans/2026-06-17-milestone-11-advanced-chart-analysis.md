# Milestone 11: Advanced Chart Analysis Plan

> **For agentic workers:** Use `superpowers:executing-plans` and TDD. Implement in small reviewable slices: cursor model, Y range model, UI integration, adapter rendering, then final verification. Do not commit implementation code before review passes.

## Goal

Add advanced chart analysis on top of the accepted M10 workspace:

- Dual-cursor measurement.
- Per-series independent Y display ranges in overlay mode.
- Per-series Y range editor.
- Selected-series dedicated Y axis.
- `Fit Y Only` and full M11 `Reset Global`.

M11 does not change log parsing, DBC decoding, signal selection, project save, PNG dimensions, or real-time log following.

## Branch And Versioning

- M10 is fast-forward merged into local `master`.
- Branch: `codex/milestone-11-advanced-chart-analysis`
- Plan commit: `milestone 11: define advanced chart analysis plan`
- Implementation code remains uncommitted until review passes.
- Local Git only; do not push GitHub.

## M11A: Cursor Model And Dual-Cursor Values

Add chart cursor mode and dual cursor state.

Acceptance:

- Toolbar exposes `Single Cursor` and `Dual Cursor`.
- Single cursor keeps the M10 behavior.
- Dual cursor stores cursor A and cursor B timestamps.
- `Delta T` uses the two unified cursor timestamps, not per-series snapped sample times.
- Visible series display A value, B value, and `Delta Y`.
- A/B values are nearest real samples only; interpolation points are never selected.
- Equal nearest distances choose the earlier sample.

Implementation notes:

- Add `ChartCursorMode` and `ChartDualCursorState`.
- Extend `ChartSignalValueItem` for A/B/Delta fields.
- Keep cursor state in `ChartWorkspaceControl` or `ChartWorkspaceController`; do not reparse or rebuild source series when switching modes.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M11B: Independent Y Range Model

Add per-series Y display range state.

Acceptance:

- Each visible series has an automatic Y range based on its finite real samples.
- Manual range is accepted only when min/max are finite and `min < max`.
- Manual range affects only that series.
- Hidden series keep their range state but do not affect rendering.
- Same signal names in different messages remain isolated by `ChartSeriesKey`.

Implementation notes:

- Add `ChartYAxisRangeMode` and `ChartYAxisRange`.
- Store ranges by `ChartSeriesKey` in `ChartWorkspaceController`.
- Remove range state for sources no longer present when `SetSources()` is called.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M11C: View Operations And Y Range Editor

Add user-facing Y operations.

Acceptance:

- Toolbar adds `Fit Y Only`.
- `Fit Y Only` adapts each visible series Y range from the current X window only.
- `Fit X Only` preserves all Y ranges.
- M11 `Reset Global` restores full X range and resets all Y ranges to automatic full-data ranges.
- Each left-side series row has a Y range settings button.
- The range editor is a lightweight modal window with auto/manual, min, max, apply, and cancel.
- Invalid manual values show a Chinese validation message and do not apply.

Implementation notes:

- Use a WPF dialog; do not add an inline editor to the list.
- The editor operates on the selected `ChartSeriesKey`.
- Keep generated chart sources unchanged.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting|FullyQualifiedName~MainWindowLayoutTests"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M11D: Overlay Y Mapping And Dedicated Axis

Render independent Y ranges in overlay mode.

Acceptance:

- Overlay mode maps each series into a common normalized drawing range according to its own Y range.
- Cursor and left-side values continue showing physical values, not normalized values.
- Selecting a series row marks it as the active series.
- The active series displays a dedicated Y axis using its current physical Y range.
- Dedicated Y axis defaults to the right side and supports left/right switching.
- When no series is selected, the dedicated axis is hidden.
- Stacked mode keeps per-subplot Y behavior and does not apply overlay normalization.

Implementation notes:

- Keep raw `ChartDisplaySeries` values available for cursor queries.
- Add adapter-level rendering support for normalized overlay values and a physical axis label generator for the active series.
- Do not show multiple dedicated Y axes at the same time.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting"
dotnet test code\tests\CanDataAnalyse.Core.Tests\CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## Final Acceptance

Run after all slices pass:

```powershell
dotnet test D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
dotnet build D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
git diff --check
```

Manual checks:

- Single cursor and dual cursor switching.
- Cursor A/B placement and `Delta T`/`Delta Y` readouts.
- Per-series manual Y range editing.
- `Fit X Only`, `Fit Y Only`, and `Reset Global`.
- Selected-series dedicated Y axis on left and right.
- Overlay and stacked mode switching without reparsing.
- PNG export remains usable and excludes temporary cursor UI.

