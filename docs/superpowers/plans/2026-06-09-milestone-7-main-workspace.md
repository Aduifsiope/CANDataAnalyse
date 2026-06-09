# Milestone 7 Main Workspace Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Integrate DBC loading, searchable signal selection, ASC/CSV generation, diagnostics, and the milestone 6 chart control into the production WPF workspace.

**Architecture:** Keep workflow state and validation in a testable `MainWorkspaceController`, expose lightweight observable tree items to WPF, and reuse `ChartLogSeriesLoader` for the complete parse/decode path. The window owns dialogs and bindings but does not duplicate Core parsing or decoding logic.

**Tech Stack:** .NET 8, WPF, NUnit, ScottPlot.WPF 5.1.58.

---

### Task 1: Workspace contracts and signal tree

- [ ] Add failing tests for DBC-order signal nodes, filtering, selection persistence, stable identity, stable colors, and clear-selection.
- [ ] Implement observable message/signal tree items and a fixed chart color palette.
- [ ] Run the workspace controller tests and confirm they pass.

### Task 2: Main workspace controller

- [ ] Add failing tests for DBC replacement rules, file/template state, generation prerequisites, and curve invalidation rules.
- [ ] Implement `MainWorkspaceController` with injectable DBC parser and chart loader boundaries.
- [ ] Verify failed DBC loads preserve previous state and selection changes preserve the current generated chart.

### Task 3: Statistics and generation pipeline

- [ ] Add failing tests for point count, minimum, maximum, average, DBC-order output, cancellation, and ASC/CSV sample generation.
- [ ] Add immutable `ChartSeriesStatistics` cached by `ChartSeriesSource`.
- [ ] Implement workspace generation result composition using `ChartLogSeriesLoader`.
- [ ] Run Core charting and workspace generation tests.

### Task 4: V2 WPF workspace

- [ ] Add WPF structure tests for the two-column layout, absent selected-signal panel, virtualized tree, disabled milestone 8 commands, and chart binding.
- [ ] Replace the current parsing skeleton with the V2 toolbar, signal tree, splitter, chart workspace, progress, and diagnostics.
- [ ] Bind search, checkboxes, clear selection, mode switching, generate, and cancel actions.
- [ ] Verify generation keeps the UI responsive and only cancel remains enabled while running.

### Task 5: CSV template handoff and application icon

- [ ] Add tests for `LastSavedTemplatePath` and project/window icon configuration.
- [ ] Return the last saved template path from the editor and let the main window adopt it.
- [ ] package `can-analyzer.ico`, configure `ApplicationIcon`, and apply the icon to production windows.
- [ ] Run the focused WPF tests.

### Task 6: Acceptance and cleanup

- [ ] Run DBC + ASC and DBC + CSV repository sample integration tests.
- [ ] Run charting and main-workspace focused test suites.
- [ ] Run the full solution build and test suite.
- [ ] Launch the WPF app and verify search, selection, generation, cancellation, chart modes, diagnostics, responsiveness, and icons.
- [ ] Run `git diff --check` and leave implementation changes uncommitted for review.
