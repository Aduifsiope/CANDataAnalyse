# Milestone 6 Charting Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a bounded-memory chart display pipeline and ScottPlot 5 WPF control for overlay and synchronized subplot analysis.

**Architecture:** Keep raw `SignalTimeSeries` unchanged in Core, derive viewport-sized display arrays with binary search, min/max bucket decimation, hold interpolation, and real-point cursor lookup, then render through a thin ScottPlot adapter. A separate WPF demo project supplies deterministic interactive acceptance data without implementing the milestone 7 application workflow.

**Tech Stack:** .NET 8, C# 12, WPF, NUnit, ScottPlot.WPF 5.1.58.

---

### Task 1: Chart contracts and validation

**Files:**
- Create: `code/src/CanDataAnalyse.Core/Charting/*.cs`
- Create: `code/tests/CanDataAnalyse.Core.Tests/Charting/ChartDisplayDataBuilderTests.cs`

- [ ] Add failing tests for empty, single-point, repeated-time, non-finite, and descending-time series.
- [ ] Implement immutable chart source, viewport, diagnostic, display-series, and cursor-result contracts.
- [ ] Validate each source independently so one invalid source does not block other signals.
- [ ] Run focused tests.

### Task 2: Viewport selection and decimation

**Files:**
- Modify: `code/src/CanDataAnalyse.Core/Charting/ChartDisplayDataBuilder.cs`
- Modify: `code/tests/CanDataAnalyse.Core.Tests/Charting/ChartDisplayDataBuilderTests.cs`

- [ ] Add failing tests for binary-search viewport boundaries and one neighbor on each side.
- [ ] Implement ordered lower/upper bound lookup without copying the full source.
- [ ] Add failing tests proving first, last, minimum, maximum, and narrow spikes survive decimation.
- [ ] Implement pixel buckets with stable source-order output and bounded point count.
- [ ] Add a one-million-point test asserting output scales with pixel width.

### Task 3: Hold interpolation and cursor queries

**Files:**
- Modify: `code/src/CanDataAnalyse.Core/Charting/ChartDisplayDataBuilder.cs`
- Create: `code/src/CanDataAnalyse.Core/Charting/ChartTimeFormatter.cs`
- Modify: `code/tests/CanDataAnalyse.Core.Tests/Charting/ChartDisplayDataBuilderTests.cs`

- [ ] Add failing tests for gaps below, equal to, and above two seconds.
- [ ] Implement horizontal hold segments and `NaN` separators without adding interpolated real points.
- [ ] Add failing tests for nearest-point lookup, earlier-point tie breaking, formatting, and Value Table labels.
- [ ] Implement binary-search cursor lookup against original samples.

### Task 4: ScottPlot WPF adapter

**Files:**
- Modify: `code/src/CanDataAnalyse.App/CanDataAnalyse.App.csproj`
- Create: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- Create: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
- Create: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Create: `code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj`

- [ ] Add ScottPlot.WPF 5.1.58 and an app test project.
- [ ] Add failing adapter/controller tests for overlay plot count, subplot count, shared X behavior, visibility persistence, and mode changes.
- [ ] Render display line and real-point plottables with configured colors.
- [ ] Implement external WPF legend, overlay/subplot switching, and inconsistent-unit state.
- [ ] Implement duration tick labels and refresh throttling.

### Task 5: Interaction

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`

- [ ] Add controller tests for reset bounds, visibility changes, cursor state, and mode changes.
- [ ] Wire ScottPlot wheel zoom and drag pan.
- [ ] Implement Shift-drag range selection and double-click reset.
- [ ] Add synchronized crosshair and real-sample readout for overlay and subplot modes.
- [ ] Rebuild viewport display data after a 50 ms trailing throttle.

### Task 6: Chart demo and acceptance

**Files:**
- Create: `code/src/CanDataAnalyse.ChartDemo/*`
- Modify: `code/CANDataAnalyse.sln`

- [ ] Add a WPF demo with overlay/subplot segmented controls and the chart workspace.
- [ ] Generate deterministic million-point, gap, Value Table, and descending-time sources.
- [ ] Display diagnostics without blocking valid series.
- [ ] Run Core and app tests.
- [ ] Build the solution and run `git diff --check`.
- [ ] Launch the demo and manually verify zoom, pan, range zoom, reset, cursor, legend, synchronized X axes, and responsive million-point interaction.

