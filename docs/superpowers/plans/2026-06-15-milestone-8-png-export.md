# Milestone 8 PNG Export Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add native ScottPlot PNG export for the current chart view and remove the abandoned project open/save commands.

**Architecture:** Keep file-dialog ownership in `MainWindow`, size selection in a small WPF dialog, and rendering inside the existing chart adapter. Export the current `Multiplot` directly so mode, viewport, layout, and visible-series state remain identical without parsing or decoding again.

**Tech Stack:** .NET 8, WPF, NUnit, ScottPlot.WPF 5.1.58.

---

## File Map

- Create `code/src/CanDataAnalyse.App/Exporting/PngExportOptions.cs`: validated export dimensions.
- Create `code/src/CanDataAnalyse.App/Exporting/PngExportFileDefaults.cs`: deterministic default directory and filename generation.
- Create `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml`: two-option export-size dialog.
- Create `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml.cs`: dialog state and result.
- Modify `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`: native `Multiplot.SavePng` and transient cursor suppression.
- Modify `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`: export state, dimensions, event, and public export boundary.
- Modify `code/src/CanDataAnalyse.App/MainWindow.xaml`: remove project commands and wire PNG export.
- Modify `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`: export flow and button-state coordination.
- Create `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportOptionsTests.cs`.
- Create `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportFileDefaultsTests.cs`.
- Create `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportWindowTests.cs`.
- Create `code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs`.
- Modify `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`.

### Task 1: Export value objects and file defaults

**Files:**
- Create: `code/src/CanDataAnalyse.App/Exporting/PngExportOptions.cs`
- Create: `code/src/CanDataAnalyse.App/Exporting/PngExportFileDefaults.cs`
- Create: `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportOptionsTests.cs`
- Create: `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportFileDefaultsTests.cs`

- [ ] **Step 1: Write failing option validation tests**

```csharp
[TestCase(0, 100)]
[TestCase(100, 0)]
[TestCase(-1, 100)]
public void ConstructorRejectsNonPositiveDimensions(int width, int height)
{
    Assert.Throws<ArgumentOutOfRangeException>(
        () => new PngExportOptions(width, height));
}

[Test]
public void FullHdUsesExpectedDimensions()
{
    Assert.That(PngExportOptions.FullHd, Is.EqualTo(
        new PngExportOptions(1920, 1080)));
}
```

- [ ] **Step 2: Write failing filename tests**

```csharp
[Test]
public void CreateUsesLogDirectoryStemAndTimestamp()
{
    var result = PngExportFileDefaults.Create(
        @"D:\logs\temp2.csv",
        new DateTimeOffset(2026, 6, 15, 14, 5, 6, TimeSpan.FromHours(8)));

    Assert.Multiple(() =>
    {
        Assert.That(result.InitialDirectory, Is.EqualTo(@"D:\logs"));
        Assert.That(result.FileName, Is.EqualTo(
            "temp2_曲线_20260615_140506.png"));
    });
}
```

Also cover a missing log path with a stable fallback filename and no initial directory.

- [ ] **Step 3: Run focused tests and verify failure**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~PngExportOptionsTests|FullyQualifiedName~PngExportFileDefaultsTests"
```

Expected: FAIL because the exporting types do not exist.

- [ ] **Step 4: Implement the minimal value objects**

Use this public shape:

```csharp
public sealed record PngExportOptions
{
    public PngExportOptions(int width, int height);
    public int Width { get; }
    public int Height { get; }
    public static PngExportOptions FullHd { get; }
}

public sealed record PngExportFileDefaults(
    string FileName,
    string? InitialDirectory)
{
    public static PngExportFileDefaults Create(
        string? logPath,
        DateTimeOffset timestamp);
}
```

Sanitize only invalid filename characters in the log stem. Use `CAN日志` when no usable stem exists.

- [ ] **Step 5: Run focused tests**

Expected: all new value-object tests PASS.

### Task 2: Native ScottPlot export boundary

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Create: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs`

- [ ] **Step 1: Write failing adapter export tests**

Create deterministic overlay and stacked sources, render the control at a fixed size, export to a temporary `.png`, then decode it with `PngBitmapDecoder`.

```csharp
Assert.Multiple(() =>
{
    Assert.That(frame.PixelWidth, Is.EqualTo(640));
    Assert.That(frame.PixelHeight, Is.EqualTo(360));
    Assert.That(new FileInfo(path).Length, Is.GreaterThan(0));
});
```

Add tests for:

- overlay and stacked exports;
- current viewport remaining unchanged before and after export;
- hidden series color absent from the exported bitmap;
- visible crosshair absent from the exported bitmap and restored after export;
- no visible series and non-positive dimensions rejected before file creation.

- [ ] **Step 2: Run the chart export tests and verify failure**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter FullyQualifiedName~ChartPngExportTests
```

Expected: FAIL because export APIs are absent.

- [ ] **Step 3: Add adapter export**

Add:

```csharp
public void SavePng(string path, int width, int height)
```

Validate arguments, snapshot each crosshair's `IsVisible`, hide crosshairs, call:

```csharp
_plotControl.Multiplot.SavePng(path, width, height);
```

Restore crosshair visibility in `finally` and refresh the WPF plot. Do not rebuild the chart or alter axes.

- [ ] **Step 4: Add chart-control export state**

Expose:

```csharp
public event EventHandler? ExportAvailabilityChanged;
public bool HasVisibleSeries { get; }
public Size PlotPixelSize { get; }
public void ExportPng(string path, PngExportOptions options);
```

`PlotPixelSize` uses rounded `PlotControl.ActualWidth` and `ActualHeight`. Raise `ExportAvailabilityChanged` after `SetSources` and every visibility toggle. Reject export when the adapter is unavailable or no visible series exists.

- [ ] **Step 5: Run charting tests**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~ChartPngExportTests|FullyQualifiedName~ChartWorkspace"
```

Expected: all chart export and existing chart workspace tests PASS.

### Task 3: PNG export settings window

**Files:**
- Create: `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml`
- Create: `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml.cs`
- Create: `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportWindowTests.cs`

- [ ] **Step 1: Write failing dialog tests**

Verify:

- the window icon is not null;
- only current size and `1920 × 1080` options exist;
- current size text includes the supplied dimensions;
- current size is disabled when either dimension is below 1;
- confirming each option returns the expected `PngExportOptions`;
- cancel returns no options.

Use a small internal test hook or invoke command handlers on the STA thread; do not open a blocking modal during tests.

- [ ] **Step 2: Run the dialog tests and verify failure**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter FullyQualifiedName~PngExportWindowTests
```

Expected: FAIL because the window does not exist.

- [ ] **Step 3: Implement the dialog**

The window must:

- use `/CanDataAnalyse.App;component/Assets/can-analyzer.ico`;
- use radio buttons for the two mutually exclusive sizes;
- show `当前尺寸（宽 × 高）` and `高清（1920 × 1080）`;
- expose `PngExportOptions? SelectedOptions`;
- use “导出” and “取消” buttons;
- contain no custom dimension, DPI, margin, or preview controls.

- [ ] **Step 4: Run dialog and production-window icon tests**

Expected: all focused tests PASS.

### Task 4: Main-window workflow and command removal

**Files:**
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`

- [ ] **Step 1: Update failing layout tests**

Replace the milestone 7 assertions with:

```csharp
Assert.That(
    typeof(MainWindow).GetField(
        "OpenProjectButton",
        BindingFlags.Instance | BindingFlags.NonPublic),
    Is.Null);
Assert.That(
    typeof(MainWindow).GetField(
        "SaveProjectButton",
        BindingFlags.Instance | BindingFlags.NonPublic),
    Is.Null);
Assert.That(GetField<Button>(window, "ExportPngButton"), Is.Not.Null);
```

Add tests that `ExportPngButton` starts disabled and `PngExportWindow` participates in the production-window icon test.

- [ ] **Step 2: Run layout tests and verify failure**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter FullyQualifiedName~MainWindowLayoutTests
```

Expected: FAIL because project buttons still exist and export is not wired.

- [ ] **Step 3: Remove project commands and wire export**

Delete `OpenProjectButton` and `SaveProjectButton` from XAML. Add `Click="ExportPng_Click"` to `ExportPngButton`.

Implement:

```csharp
private void ExportPng_Click(object sender, RoutedEventArgs e);
private void RefreshExportAvailability();
```

The click flow is:

1. Recheck `ChartWorkspace.HasVisibleSeries`.
2. Open `PngExportWindow` with `ChartWorkspace.PlotPixelSize`.
3. Build defaults from `_controller.LogPath` and `DateTimeOffset.Now`.
4. Open `SaveFileDialog` with PNG filter, `.png` default extension, overwrite prompt, filename, and optional initial directory.
5. Call `ChartWorkspace.ExportPng`.
6. Show the saved path in `DiagnosticSummaryText`.
7. Catch file, permission, argument, and ScottPlot rendering failures and show a Chinese blocking error without clearing the chart.

Subscribe to `ChartWorkspace.ExportAvailabilityChanged`. Refresh availability after source clearing, generation success/failure/cancel, and generation state changes.

- [ ] **Step 4: Verify button-state behavior**

Add tests or extract a small internal predicate so these states are covered:

- startup: disabled;
- successful generated visible series: enabled;
- all series hidden: disabled;
- any series shown again: enabled;
- generation running: disabled;
- result cleared, failed, canceled, or dependencies changed: disabled.

- [ ] **Step 5: Run workspace and export tests**

Expected: all focused tests PASS.

### Task 5: Documentation and acceptance

**Files:**
- Verify: `input/CAN数据分析上位机_需求与里程碑.md`
- Verify: `docs/superpowers/specs/2026-06-09-milestone-7-main-workspace-design.md`
- Verify: `docs/superpowers/specs/2026-06-15-milestone-8-png-export-design.md`

- [ ] **Step 1: Check abandoned commands are absent from current product requirements**

Run:

```powershell
rg -n "打开工程|保存工程|工程保存|工程恢复|cananalysis" input/CAN数据分析上位机_需求与里程碑.md docs/superpowers/specs/2026-06-09-milestone-7-main-workspace-design.md docs/superpowers/specs/2026-06-15-milestone-8-png-export-design.md
```

Expected: no active requirement for project persistence. Historical milestone documents outside these files may still describe earlier plans.

- [ ] **Step 2: Run focused automated tests**

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~PngExport|FullyQualifiedName~ChartPngExport|FullyQualifiedName~MainWindowLayout"
```

Expected: all focused tests PASS.

- [ ] **Step 3: Run full verification**

```powershell
dotnet build code/CANDataAnalyse.sln --no-restore
dotnet test code/CANDataAnalyse.sln --no-build
git diff --check
```

Expected: build and tests PASS; only the known NU1900 network warnings are acceptable; whitespace check is clean.

- [ ] **Step 4: Perform manual WPF acceptance**

Using real DBC + ASC and DBC + CSV chains:

1. Generate overlay curves, zoom to a local range, hide one curve, export both sizes, and verify dimensions and visible content.
2. Generate stacked curves, pan/zoom, export both sizes, and verify all subplots remain aligned in one image.
3. Move the cursor over the plot before export and confirm no crosshair appears in the file.
4. Confirm the toolbar has no project open/save commands.
5. Confirm export is unavailable with no curves, all curves hidden, or generation active.
6. Confirm canceling either dialog changes no chart state.

- [ ] **Step 5: Leave implementation uncommitted for review**

Do not commit implementation code until milestone 8 review passes. Keep this milestone local and do not push GitHub.
