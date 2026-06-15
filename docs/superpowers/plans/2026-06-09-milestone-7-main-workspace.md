# Milestone 7 Main Workspace Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Integrate DBC loading, searchable signal selection, ASC/CSV generation, diagnostics, and the milestone 6 chart control into the production WPF workspace.

**Architecture:** Keep workflow state and validation in a testable `MainWorkspaceController`, expose lightweight observable tree items to WPF, and reuse `ChartLogSeriesLoader` for the complete parse/decode path. The window owns dialogs and bindings but does not duplicate Core parsing or decoding logic.

**Tech Stack:** .NET 8, WPF, NUnit, ScottPlot.WPF 5.1.58.

---

### Task 1: Workspace contracts and signal tree

- [ ] Add failing tests for DBC-order signal nodes, search matching, selection persistence, stable identity, stable colors, and clear-selection.
- [ ] Add failing tests that search expands matching messages, highlights matching signals, retains sibling signals with reduced emphasis, and clearing search expands only messages containing selected signals.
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

- [ ] Add WPF structure tests for the two-column layout, absent selected-signal panel, virtualized tree, disabled PNG export command, and chart binding. Do not add project open/save commands.
- [ ] Replace the current parsing skeleton with the V2 toolbar, signal tree, splitter, chart workspace, progress, and diagnostics.
- [ ] Bind search, checkboxes, clear selection, mode switching, generate, and cancel actions.
- [ ] Keep stacked subplot DataRects aligned within one pixel across varying Y-axis label widths and all viewport interactions.
- [ ] Measure and unify subplot horizontal padding dynamically, show shared X labels only on the bottom subplot, and keep the current-value column compact and resizable.
- [ ] Omit repeated subplot titles and use the left signal-value list as the sole color-coded signal identity.
- [ ] Verify generation keeps the UI responsive and only cancel remains enabled while running.

### Task 5: CSV template handoff and application icon

- [ ] Add tests for the application template directory, template discovery, invalid-template state, selection cancellation, `LastSavedTemplatePath`, and project/window icon configuration.
- [ ] Use `AppContext.BaseDirectory\Templates` as the only user template directory, create it when absent, and scan only its first-level `*.cantemplate` files.
- [ ] Add an application-owned template selection window with refresh, confirm, and cancel; do not expose a system template file picker.
- [ ] Make editor Open reuse the selection window, and make Save and Save As write only to the application template directory.
- [ ] Return the last saved template path from the editor and let the main window adopt it.
- [ ] package `can-analyzer.ico`, configure `ApplicationIcon`, and apply the icon to production windows.
- [ ] Run the focused WPF tests.

### Task 6: Acceptance and cleanup

- [ ] Run DBC + ASC and DBC + CSV repository sample integration tests.
- [ ] Run charting and main-workspace focused test suites.
- [ ] Run the full solution build and test suite.
- [ ] Launch the WPF app and verify search expansion/highlighting, selection, template-library selection and saving, generation, cancellation, chart modes, diagnostics, responsiveness, and icons.
- [ ] Run `git diff --check` and leave implementation changes uncommitted for review.
