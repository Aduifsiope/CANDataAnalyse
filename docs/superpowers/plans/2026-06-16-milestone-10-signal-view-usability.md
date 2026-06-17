# Milestone 10: Signal And View Usability Plan

> **For agentic workers:** Use `superpowers:executing-plans` and TDD. Implement M10A, M10B, M10C, and M10D as separate reviewable batches. Do not mix code from later batches into earlier ones.

## Goal

Improve the main analysis workspace usability after the M9 import workflow:

- Make the signal tree easier to filter and collapse.
- Mark messages and signals missing from the latest generated log result.
- Add basic viewport reset operations and stacked subplot collapse.
- Add a compact legend to exported PNG files.

M10 does not change core log parsing, DBC decoding, or chart data generation algorithms except for the minimum result metadata needed for missing-in-log hints.

## Branch And Versioning

- Branch: `codex/milestone-10-signal-view-usability`
- Plan commit: `milestone 10: define signal view usability plan`
- Implementation code is not committed until review passes.
- Local Git only; do not push GitHub.

## M10A: Signal Tree And Left Panel Usability

Add "only selected signals", search clear, and left-panel collapse.

Acceptance:

- Normal mode shows the full DBC tree.
- Only-selected mode shows only selected signals and their parent messages.
- Search filters within the current display mode.
- Search in only-selected mode searches only selected signals.
- Clearing search does not change signal selection.
- Clearing search restores the full list for the current display mode.
- The app starts with the signal panel expanded.
- Collapsing hides only the signal tree and search area, keeps a narrow expand rail, and lets the chart fill the freed space.

Implementation notes:

- Add `ShowOnlySelectedSignals` and `IsSignalPanelCollapsed` state to `MainWorkspaceController`.
- Generate the filtered tree in the controller, not in ad hoc UI event logic.
- Keep DBC order and stable color assignment unchanged.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~MainWorkspaceControllerTests|FullyQualifiedName~MainWindowLayoutTests"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M10B: Missing-In-Log State Hints

After a successful generation, dim messages and signals that did not appear in the latest log result.

Acceptance:

- A message is marked missing when no generated frame matched its message ID and frame format.
- A signal is marked missing when its parent message is missing, or when it was selected and produced no real samples.
- Missing items show `日志中未出现`, are dimmed, and remain selectable.
- Replacing the log clears missing state.
- Replacing the DBC clears missing state.
- Canceled or failed generation does not write new missing state.
- Old async work cannot overwrite newer workspace state.

Implementation notes:

- Extend generation/decoding results with observed message keys.
- Update `WorkspaceGenerationResult` so the UI can apply coverage state without scanning logs.
- Add `IsMissingInLatestLog` and `CoverageText` to signal tree items.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~MainWorkspaceControllerTests|FullyQualifiedName~WorkspaceGenerationTests"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M10C: Viewport Reset And Stacked Subplot Collapse

Add "fit X only", redefine M10 "reset global", and allow individual stacked subplots to collapse.

Acceptance:

- `仅适配 X 轴` restores the full generated time range and preserves current Y ranges.
- `恢复全局` in M10 also restores the full generated time range and preserves current Y ranges.
- Full Y reset is left for M11.
- Stacked subplot collapse hides only that subplot's drawing area.
- Collapsed signals stay in the analysis state, current-value list, and visibility state.
- Expanding restores the subplot to the current shared X window.
- Collapse and expand re-render existing data only; they do not reparse logs.

Implementation notes:

- Store collapsed subplot keys in `ChartWorkspaceController` using stable signal identity.
- Reuse existing viewport/render throttling in `ChartWorkspaceControl`.
- Do not use signal name as a unique key.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting"
dotnet test code\tests\CanDataAnalyse.Core.Tests\CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~Charting"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## M10D: Exported PNG Legend

Add a compact legend to exported PNG files.

Acceptance:

- Exported PNG contains chart plus bottom legend.
- Legend is horizontal and includes color, signal name, and unit.
- Hidden curves are omitted from both chart and legend.
- Toolbar, signal tree, status bar, and cursor UI remain excluded.
- If the visible legend cannot fit, block export with a Chinese message telling the user to hide some curves.
- Do not auto-shrink the legend into unreadable text.

Implementation notes:

- Compose final PNG from chart bitmap plus a bottom legend area.
- Keep existing M8 export dimensions, validation, and user-facing error flow.
- Add a small export layout service so overflow behavior is unit-testable.

Review gate:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Exporting|FullyQualifiedName~Charting"
dotnet build code\CANDataAnalyse.sln --no-restore
git diff --check
```

## Final Acceptance

Run after all four batches pass their gates:

```powershell
dotnet build code\CANDataAnalyse.sln --no-restore
dotnet test code\CANDataAnalyse.sln --no-build
git diff --check
```

Manual checks:

- Signal filtering, search clear, and left-panel collapse.
- Missing-in-log hints after ASC and CSV generation.
- Replacing DBC/log clears missing state.
- Fit X only and reset global preserve Y ranges.
- Stacked subplot collapse/expand keeps shared X behavior.
- PNG export includes visible-curve legend and blocks overflow.

