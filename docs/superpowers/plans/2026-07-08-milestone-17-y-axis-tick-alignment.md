# Milestone 17 Y Axis Tick Alignment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add an overlay-view feature that lets users align independent visible Y axes by a user-chosen tick value, so equal values such as `12.5 V`, `0 A`, or `50 %` can appear on the same horizontal grid line without merging the axes.

**Architecture:** Store tick-alignment state in `ChartWorkspaceController`, expose it through `ChartRenderSnapshot` and `ChartSignalValueItem`, and let `ScottPlotChartAdapter` convert each aligned axis into a matching display range. The UI stays in the existing chart legend/current-value panel and keeps the left signal tree separate.

**Tech Stack:** C# / .NET 8 WPF, ScottPlot 5, NUnit tests, existing app localization resources.

---

## Design Source

Use the current throwaway prototype as the visual reference:

- `.superpowers/brainstorm/m17-y-axis-tick-alignment-demo.html`

The accepted design is:

1. Only overlay mode supports tick alignment.
2. Each visible curve keeps its own Y axis and real physical values.
3. Users choose the reference axis.
4. Users choose which curves participate.
5. Each curve has an editable alignment value and tick step.
6. Example use cases: voltage curves align at `12.5 V`, current curves align at `0 A`, SOC aligns at `50 %`.
7. Hover values, A/B cursor values, `DeltaY`, Excel export values, and decoded data remain real values.
8. PNG export should preserve the current chart display and mark aligned curves in the legend text.

## File Map

- Create: `code/src/CanDataAnalyse.App/Charting/ChartYAxisTickAlignment.cs`
  - New small immutable record for per-series alignment state.
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartRenderSnapshot.cs`
  - Carry alignment state into rendering.
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartLegendItem.cs`
  - Carry alignment status to legend view models.
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartSignalValueItem.cs`
  - Expose `IsYAxisAlignmentParticipant`, `YAxisAlignmentValue`, `YAxisAlignmentStep`, and status text.
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs`
  - Own alignment state, validation, reset behavior, and snapshot projection.
- Modify: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
  - Apply aligned display ranges to individual ScottPlot Y axes.
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
  - Add compact controls in the legend panel.
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
  - Wire UI events to controller methods and refresh rendering.
- Modify: `code/src/CanDataAnalyse.App/Exporting/PngExportLegendItem.cs`
  - Allow export legend labels to show alignment state.
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml` only if the chart control needs more horizontal room after implementation.
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`
  - Add Chinese labels and validation messages.
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`
  - Add English labels and validation messages.
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`
  - Controller behavior tests.
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`
  - Adapter and WPF surface tests.
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs`
  - PNG legend text behavior.
- Modify: `code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs`
  - Resource coverage stays green after adding UI text.

## Core Behavior

The display range for an aligned axis is derived from a shared anchor pixel concept:

```csharp
// target: alignValue appears at the same relative position for all aligned axes
var unitsBelowAnchor = visibleTicksBelowAnchor * alignment.Step;
var unitsAboveAnchor = visibleTicksAboveAnchor * alignment.Step;
var minimum = alignment.Value - unitsBelowAnchor;
var maximum = alignment.Value + unitsAboveAnchor;
```

The implementation should start with a deterministic default relative position instead of trying to expose low-level pixel math in the UI:

```csharp
private const double AlignmentAnchorFractionFromBottom = 0.44d;
```

For a visible Y range:

```csharp
var span = autoRange.Span > 0 ? autoRange.Span : alignment.Step * 8d;
var unitsBelowAnchor = span * AlignmentAnchorFractionFromBottom;
var minimum = alignment.Value - unitsBelowAnchor;
var maximum = minimum + span;
```

This gives all aligned axes the same anchor position. The user-visible `step` controls tick spacing intent and validation; if ScottPlot automatic tick generation cannot be made exact in the first coding pass, the first implementation must still guarantee the aligned value lands at the same vertical position on all participating axes.

## Task 1: Alignment State Model

**Files:**
- Create: `code/src/CanDataAnalyse.App/Charting/ChartYAxisTickAlignment.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartRenderSnapshot.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartLegendItem.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`

- [ ] **Step 1: Write failing tests for the new immutable state**

Add this test class section to `ChartWorkspaceControllerTests.cs`:

```csharp
[Test]
public void TickAlignmentRejectsNonFiniteValues()
{
    var key = ChartSeriesKey.Create("Msg", "Voltage");

    Assert.Multiple(() =>
    {
        Assert.Throws<ArgumentException>(() => new ChartYAxisTickAlignment(key, double.NaN, 0.5d, true, true));
        Assert.Throws<ArgumentException>(() => new ChartYAxisTickAlignment(key, 12.5d, double.PositiveInfinity, true, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChartYAxisTickAlignment(key, 12.5d, 0d, true, true));
    });
}

[Test]
public void RenderSnapshotCarriesTickAlignmentState()
{
    var key = ChartSeriesKey.Create("Msg", "Voltage");
    var alignment = new ChartYAxisTickAlignment(key, 12.5d, 0.5d, isReference: true, isParticipant: true);
    var snapshot = new ChartRenderSnapshot(
        ChartDisplayMode.Overlay,
        Array.Empty<ChartDisplaySeries>(),
        Array.Empty<ChartSeriesDiagnostic>(),
        0,
        sharedXAxis: false,
        hasInconsistentUnits: false,
        yAxisTickAlignments: new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>
        {
            [key] = alignment
        });

    Assert.That(snapshot.YAxisTickAlignments[key], Is.EqualTo(alignment));
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceControllerTests"
```

Expected: fail because `ChartYAxisTickAlignment` and `yAxisTickAlignments` do not exist.

- [ ] **Step 3: Add the state record**

Create `ChartYAxisTickAlignment.cs`:

```csharp
using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartYAxisTickAlignment
{
    public ChartYAxisTickAlignment(
        ChartSeriesKey key,
        double value,
        double step,
        bool isReference,
        bool isParticipant)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Alignment value must be finite.", nameof(value));
        }

        if (!double.IsFinite(step))
        {
            throw new ArgumentException("Alignment step must be finite.", nameof(step));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);

        Key = key;
        Value = value;
        Step = step;
        IsReference = isReference;
        IsParticipant = isParticipant;
    }

    public ChartSeriesKey Key { get; }

    public double Value { get; }

    public double Step { get; }

    public bool IsReference { get; }

    public bool IsParticipant { get; }
}
```

- [ ] **Step 4: Extend `ChartRenderSnapshot`**

Add the optional constructor parameter and property:

```csharp
IReadOnlyDictionary<ChartSeriesKey, ChartYAxisTickAlignment>? yAxisTickAlignments = null)
```

Inside the constructor:

```csharp
YAxisTickAlignments = yAxisTickAlignments is null
    ? new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>()
    : new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>(yAxisTickAlignments);
```

Add the property:

```csharp
public IReadOnlyDictionary<ChartSeriesKey, ChartYAxisTickAlignment> YAxisTickAlignments { get; }
```

- [ ] **Step 5: Extend `ChartLegendItem`**

Replace the record with:

```csharp
using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartLegendItem(
    ChartSeriesKey Key,
    string DisplayName,
    string SignalName,
    string Unit,
    string Color,
    bool IsVisible,
    string StatisticsText,
    ChartYAxisTickAlignment? YAxisTickAlignment = null);
```

- [ ] **Step 6: Run task tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceControllerTests"
```

Expected: pass for the two new tests after constructor call sites are updated.

- [ ] **Step 7: Commit**

```powershell
git add code/src/CanDataAnalyse.App/Charting/ChartYAxisTickAlignment.cs code/src/CanDataAnalyse.App/Charting/ChartRenderSnapshot.cs code/src/CanDataAnalyse.App/Charting/ChartLegendItem.cs code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs
git commit -m "milestone 17: add y axis tick alignment state"
```

## Task 2: Controller Behavior

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`

- [ ] **Step 1: Write failing controller tests**

Add these tests:

```csharp
[Test]
public void TickAlignmentCanSetReferenceAndParticipantsIndependently()
{
    var controller = CreateControllerWithVoltageAndCurrentSources();
    var voltageA = controller.LegendItems.Single(item => item.SignalName == "VoltageA").Key;
    var voltageB = controller.LegendItems.Single(item => item.SignalName == "VoltageB").Key;
    var current = controller.LegendItems.Single(item => item.SignalName == "Current").Key;

    controller.SetYAxisTickReference(voltageA);
    controller.SetYAxisTickAlignment(voltageA, 12.5d, 0.5d, true);
    controller.SetYAxisTickAlignment(voltageB, 12.5d, 0.5d, true);
    controller.SetYAxisTickAlignment(current, 0d, 10d, false);

    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.Multiple(() =>
    {
        Assert.That(snapshot.YAxisTickAlignments[voltageA].IsReference, Is.True);
        Assert.That(snapshot.YAxisTickAlignments[voltageA].IsParticipant, Is.True);
        Assert.That(snapshot.YAxisTickAlignments[voltageB].Value, Is.EqualTo(12.5d));
        Assert.That(snapshot.YAxisTickAlignments[voltageB].IsParticipant, Is.True);
        Assert.That(snapshot.YAxisTickAlignments[current].Value, Is.EqualTo(0d));
        Assert.That(snapshot.YAxisTickAlignments[current].IsParticipant, Is.False);
    });
}

[Test]
public void TickAlignmentOnlyAppearsInOverlaySnapshots()
{
    var controller = CreateControllerWithVoltageAndCurrentSources();
    var voltageA = controller.LegendItems.Single(item => item.SignalName == "VoltageA").Key;
    var voltageB = controller.LegendItems.Single(item => item.SignalName == "VoltageB").Key;
    controller.SetYAxisTickReference(voltageA);
    controller.SetYAxisTickAlignment(voltageB, 12.5d, 0.5d, true);

    controller.SetMode(ChartDisplayMode.StackedSignals);
    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.That(snapshot.YAxisTickAlignments, Is.Empty);
}

[Test]
public void ResetViewClearsTickAlignmentExceptReferenceDefault()
{
    var controller = CreateControllerWithVoltageAndCurrentSources();
    var voltageA = controller.LegendItems.Single(item => item.SignalName == "VoltageA").Key;
    var voltageB = controller.LegendItems.Single(item => item.SignalName == "VoltageB").Key;

    controller.SetYAxisTickReference(voltageA);
    controller.SetYAxisTickAlignment(voltageB, 12.5d, 0.5d, true);
    controller.ClearYAxisTickAlignments();

    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.That(snapshot.YAxisTickAlignments.Values.Count(item => item.IsParticipant), Is.EqualTo(1));
    Assert.That(snapshot.YAxisTickAlignments.Values.Single(item => item.IsReference).Key, Is.EqualTo(voltageA));
}
```

Add or reuse a helper that creates three sources with units `V`, `V`, and `A`. The helper must use existing chart test factory patterns in the same file.

- [ ] **Step 2: Run tests to verify they fail**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceControllerTests"
```

Expected: fail because controller methods are missing.

- [ ] **Step 3: Add controller fields**

Add fields to `ChartWorkspaceController`:

```csharp
private readonly Dictionary<ChartSeriesKey, ChartYAxisTickAlignment> _yAxisTickAlignmentsByKey = new();
private ChartSeriesKey? _yAxisTickReferenceKey;
```

- [ ] **Step 4: Clean stale alignment state in `SetSources`**

Inside `SetSources`, after line-width cleanup:

```csharp
foreach (var key in _yAxisTickAlignmentsByKey.Keys.ToArray())
{
    if (!activeKeys.Contains(key))
    {
        _yAxisTickAlignmentsByKey.Remove(key);
    }
}

if (_yAxisTickReferenceKey.HasValue && !activeKeys.Contains(_yAxisTickReferenceKey.Value))
{
    _yAxisTickReferenceKey = activeKeys.FirstOrDefault();
}
```

- [ ] **Step 5: Add public controller methods**

Add:

```csharp
public void SetYAxisTickReference(ChartSeriesKey key)
{
    EnsureKnownKey(key);
    _yAxisTickReferenceKey = key;

    var existing = GetYAxisTickAlignmentOrDefault(key);
    _yAxisTickAlignmentsByKey[key] = existing with
    {
        IsReference = true,
        IsParticipant = true
    };

    foreach (var otherKey in _yAxisTickAlignmentsByKey.Keys.ToArray())
    {
        if (!otherKey.Equals(key))
        {
            var other = _yAxisTickAlignmentsByKey[otherKey];
            _yAxisTickAlignmentsByKey[otherKey] = other with { IsReference = false };
        }
    }
}

public void SetYAxisTickAlignment(
    ChartSeriesKey key,
    double value,
    double step,
    bool isParticipant)
{
    EnsureKnownKey(key);
    var isReference = _yAxisTickReferenceKey.Equals(key);
    _yAxisTickAlignmentsByKey[key] = new ChartYAxisTickAlignment(
        key,
        value,
        step,
        isReference,
        isParticipant || isReference);
}

public void ClearYAxisTickAlignments()
{
    var referenceKey = _yAxisTickReferenceKey ?? _sources.FirstOrDefault()?.Key;
    _yAxisTickAlignmentsByKey.Clear();
    _yAxisTickReferenceKey = referenceKey;

    if (referenceKey.HasValue)
    {
        _yAxisTickAlignmentsByKey[referenceKey.Value] =
            CreateDefaultYAxisTickAlignment(referenceKey.Value, isReference: true, isParticipant: true);
    }
}
```

Add helpers:

```csharp
private ChartYAxisTickAlignment GetYAxisTickAlignmentOrDefault(ChartSeriesKey key)
{
    if (_yAxisTickAlignmentsByKey.TryGetValue(key, out var alignment))
    {
        return alignment;
    }

    return CreateDefaultYAxisTickAlignment(
        key,
        _yAxisTickReferenceKey.Equals(key),
        _yAxisTickReferenceKey.Equals(key));
}

private ChartYAxisTickAlignment CreateDefaultYAxisTickAlignment(
    ChartSeriesKey key,
    bool isReference,
    bool isParticipant)
{
    var source = _sources.First(source => source.Key.Equals(key));
    var range = _yRangesByKey.TryGetValue(key, out var manualRange)
        ? manualRange
        : GetAutoYAxisRange(source, new ChartWorkspaceViewport(source.Statistics.StartSeconds, source.Statistics.EndSeconds, 800));
    var center = (range.Minimum + range.Maximum) / 2d;
    var step = Math.Max((range.Maximum - range.Minimum) / 8d, 1d);

    return new ChartYAxisTickAlignment(key, center, step, isReference, isParticipant);
}
```

If the current code does not expose `GetAutoYAxisRange`, reuse the internal method that currently feeds `GetYAxisRangeForSnapshot`; keep the helper private.

- [ ] **Step 6: Include alignment in `BuildSnapshot`**

In `BuildSnapshot`, create:

```csharp
var tickAlignments = Mode == ChartDisplayMode.Overlay
    ? displaySeriesArray
        .Select(series => GetYAxisTickAlignmentOrDefault(series.Source.Key))
        .ToDictionary(alignment => alignment.Key)
    : new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>();
```

Pass it to `ChartRenderSnapshot`:

```csharp
yAxisTickAlignments: tickAlignments
```

- [ ] **Step 7: Extend `LegendItems`**

When creating `ChartLegendItem`, pass:

```csharp
GetYAxisTickAlignmentOrDefault(source.Key)
```

- [ ] **Step 8: Run controller tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceControllerTests"
```

Expected: pass.

- [ ] **Step 9: Commit**

```powershell
git add code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs
git commit -m "milestone 17: add tick alignment controller behavior"
```

## Task 3: ScottPlot Axis Range Alignment

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`

- [ ] **Step 1: Write failing adapter test**

Add:

```csharp
[Test]
public void OverlayAlignedYAxesPlaceAlignmentValueAtSameRelativePosition()
{
    var adapter = new ScottPlotChartAdapter(new WpfPlot());
    var controller = CreateControllerWithTwoVoltageSources();
    var first = controller.LegendItems.Single(item => item.SignalName == "VoltageA").Key;
    var second = controller.LegendItems.Single(item => item.SignalName == "VoltageB").Key;

    controller.ToggleDedicatedYAxis(first);
    controller.ToggleDedicatedYAxis(second);
    controller.SetYAxisTickReference(first);
    controller.SetYAxisTickAlignment(first, 12.5d, 0.5d, true);
    controller.SetYAxisTickAlignment(second, 12.5d, 0.5d, true);

    var viewport = new ChartWorkspaceViewport(0d, 10d, 800);
    adapter.Render(controller.BuildSnapshot(viewport), viewport, preservedYRanges: null);

    var ranges = adapter.CaptureYRanges();
    var firstRange = ranges[ChartPlotKey.ForSeries(first)];
    var secondRange = ranges[ChartPlotKey.ForSeries(second)];
    var firstFraction = (12.5d - firstRange.Min) / firstRange.Span;
    var secondFraction = (12.5d - secondRange.Min) / secondRange.Span;

    Assert.That(secondFraction, Is.EqualTo(firstFraction).Within(0.0001d));
}
```

- [ ] **Step 2: Run test to verify it fails**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~OverlayAlignedYAxesPlaceAlignmentValueAtSameRelativePosition"
```

Expected: fail because `ResolveYRange` ignores tick alignment.

- [ ] **Step 3: Add alignment range resolver**

In `ScottPlotChartAdapter`, add constants and helper:

```csharp
private const double AlignmentAnchorFractionFromBottom = 0.44d;
private const double AlignmentMinimumSpanMultiplier = 8d;

private static CoordinateRange ResolveAlignedYRange(
    ChartSeriesKey key,
    ChartRenderSnapshot snapshot,
    CoordinateRange baseRange)
{
    if (!snapshot.YAxisTickAlignments.TryGetValue(key, out var alignment) ||
        !alignment.IsParticipant)
    {
        return baseRange;
    }

    var minimumSpan = alignment.Step * AlignmentMinimumSpanMultiplier;
    var span = Math.Max(baseRange.Span, minimumSpan);
    var unitsBelowAnchor = span * AlignmentAnchorFractionFromBottom;
    var minimum = alignment.Value - unitsBelowAnchor;
    return new CoordinateRange(minimum, minimum + span);
}
```

- [ ] **Step 4: Apply resolver inside `ResolveYRange`**

Change the end of `ResolveYRange` to:

```csharp
var range = snapshot.YAxisRanges.GetValueOrDefault(key) ??
    ChartYAxisRange.Auto(-1, 1);
var baseRange = new CoordinateRange(range.Minimum, range.Maximum);
return ResolveAlignedYRange(key, snapshot, baseRange);
```

Preserved manual ranges from direct mouse drag must keep priority. If `preservedYRanges` exists for the series, return the preserved range before applying alignment.

- [ ] **Step 5: Add tick generator configuration when practical**

Inside `CreateOverlayAxes`, after `axis.TickGenerator = new NumericAutomatic();`, add a narrowly scoped helper call:

```csharp
ApplyTickAlignmentHint(axis, key, snapshot);
```

Add:

```csharp
private static void ApplyTickAlignmentHint(
    IYAxis axis,
    ChartSeriesKey key,
    ChartRenderSnapshot snapshot)
{
    if (!snapshot.YAxisTickAlignments.TryGetValue(key, out var alignment) ||
        !alignment.IsParticipant)
    {
        return;
    }

    if (axis.TickGenerator is NumericAutomatic numeric)
    {
        numeric.TargetTickCount = 9;
    }
}
```

This keeps the first implementation stable without depending on a custom ScottPlot tick generator. Exact tick text customization can be refined during coding if ScottPlot exposes a simple major tick override.

- [ ] **Step 6: Run adapter tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceInteractionTests"
```

Expected: pass.

- [ ] **Step 7: Commit**

```powershell
git add code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs
git commit -m "milestone 17: align overlay y axis tick positions"
```

## Task 4: Legend UI Interaction

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartSignalValueItem.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`

- [ ] **Step 1: Write failing view-model test**

Add:

```csharp
[Test]
public void SignalValueItemExposesYAxisTickAlignmentFields()
{
    var key = ChartSeriesKey.Create("Msg", "VoltageA");
    var item = new ChartSignalValueItem(new ChartLegendItem(
        key,
        "VoltageA",
        "VoltageA",
        "V",
        "#2563EB",
        true,
        "min 10 max 15",
        new ChartYAxisTickAlignment(key, 12.5d, 0.5d, true, true)));

    Assert.Multiple(() =>
    {
        Assert.That(item.IsYAxisAlignmentReference, Is.True);
        Assert.That(item.IsYAxisAlignmentParticipant, Is.True);
        Assert.That(item.YAxisAlignmentValueText, Is.EqualTo("12.5"));
        Assert.That(item.YAxisAlignmentStepText, Is.EqualTo("0.5"));
        Assert.That(item.YAxisAlignmentStatusText, Does.Contain("12.5"));
    });
}
```

- [ ] **Step 2: Write failing WPF surface test**

Add:

```csharp
[Test]
public void ChartWorkspaceLayoutContainsYAxisTickAlignmentControls()
{
    var control = new ChartWorkspaceControl();

    Assert.Multiple(() =>
    {
        Assert.That(GetField<ComboBox>(control, "YAxisTickReferenceComboBox"), Is.Not.Null);
        Assert.That(GetField<Button>(control, "ApplyYAxisTickAlignmentButton"), Is.Not.Null);
        Assert.That(GetField<Button>(control, "ClearYAxisTickAlignmentButton"), Is.Not.Null);
    });
}
```

- [ ] **Step 3: Run tests to verify they fail**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~SignalValueItemExposesYAxisTickAlignmentFields|FullyQualifiedName~ChartWorkspaceLayoutContainsYAxisTickAlignmentControls"
```

Expected: fail because UI fields and properties do not exist.

- [ ] **Step 4: Extend `ChartSignalValueItem`**

Add fields:

```csharp
private bool _isYAxisAlignmentReference;
private bool _isYAxisAlignmentParticipant;
private string _yAxisAlignmentValueText = string.Empty;
private string _yAxisAlignmentStepText = string.Empty;
private string _yAxisAlignmentStatusText = string.Empty;
```

Add properties:

```csharp
public bool IsYAxisAlignmentReference
{
    get => _isYAxisAlignmentReference;
    private set => SetField(ref _isYAxisAlignmentReference, value);
}

public bool IsYAxisAlignmentParticipant
{
    get => _isYAxisAlignmentParticipant;
    set => SetField(ref _isYAxisAlignmentParticipant, value);
}

public string YAxisAlignmentValueText
{
    get => _yAxisAlignmentValueText;
    set => SetField(ref _yAxisAlignmentValueText, value);
}

public string YAxisAlignmentStepText
{
    get => _yAxisAlignmentStepText;
    set => SetField(ref _yAxisAlignmentStepText, value);
}

public string YAxisAlignmentStatusText
{
    get => _yAxisAlignmentStatusText;
    private set => SetField(ref _yAxisAlignmentStatusText, value);
}
```

Add method:

```csharp
public void ApplyYAxisTickAlignment(ChartYAxisTickAlignment? alignment)
{
    IsYAxisAlignmentReference = alignment?.IsReference == true;
    IsYAxisAlignmentParticipant = alignment?.IsParticipant == true;
    YAxisAlignmentValueText = alignment is null ? string.Empty : FormatValue(alignment.Value);
    YAxisAlignmentStepText = alignment is null ? string.Empty : FormatValue(alignment.Step);
    YAxisAlignmentStatusText = alignment is null
        ? T("Chart.YAxisAlignment.None", "未对齐")
        : F(
            alignment.IsReference
                ? "Chart.YAxisAlignment.ReferenceFormat"
                : "Chart.YAxisAlignment.ValueFormat",
            alignment.IsReference
                ? "参考 {0} {1}"
                : "对齐 {0} {1}",
            FormatValue(alignment.Value),
            Unit);
}
```

Call this from the constructor and `ApplyLegend`:

```csharp
ApplyYAxisTickAlignment(legend.YAxisTickAlignment);
```

- [ ] **Step 5: Add compact top controls in `ChartWorkspaceControl.xaml`**

In the top-right toolbar area, before fit buttons, add:

```xml
<ComboBox x:Name="YAxisTickReferenceComboBox"
          Width="130"
          Margin="0,0,6,0"
          DisplayMemberPath="DisplayName"
          SelectionChanged="YAxisTickReferenceComboBox_SelectionChanged" />
<Button x:Name="ApplyYAxisTickAlignmentButton"
        Content="{DynamicResource Chart.YAxisAlignment.ApplySelected}"
        Padding="10,3"
        Margin="0,0,6,0"
        Click="ApplyYAxisTickAlignment_Click" />
<Button x:Name="ClearYAxisTickAlignmentButton"
        Content="{DynamicResource Chart.YAxisAlignment.ClearAll}"
        Padding="10,3"
        Margin="0,0,12,0"
        Click="ClearYAxisTickAlignment_Click" />
```

This is intentionally compact. If it feels crowded during coding, move these three controls into a popup launched by a `Y 对齐` button while preserving the same names for tests.

- [ ] **Step 6: Add row controls in the legend item template**

Below the line-width/Y button row, add a new compact row:

```xml
<StackPanel Grid.Row="2"
            Grid.Column="1"
            Grid.ColumnSpan="3"
            Orientation="Horizontal"
            Margin="2,5,0,0">
    <CheckBox Content="{DynamicResource Chart.YAxisAlignment.Participate}"
              IsChecked="{Binding IsYAxisAlignmentParticipant, Mode=TwoWay}"
              Checked="YAxisTickAlignmentField_Changed"
              Unchecked="YAxisTickAlignmentField_Changed" />
    <TextBox Width="52"
             Margin="6,0,0,0"
             Text="{Binding YAxisAlignmentValueText, Mode=TwoWay, UpdateSourceTrigger=LostFocus}"
             LostFocus="YAxisTickAlignmentField_LostFocus" />
    <TextBlock Text="{Binding Unit}"
               Foreground="#64748B"
               VerticalAlignment="Center"
               Margin="3,0,0,0" />
    <TextBox Width="48"
             Margin="8,0,0,0"
             Text="{Binding YAxisAlignmentStepText, Mode=TwoWay, UpdateSourceTrigger=LostFocus}"
             LostFocus="YAxisTickAlignmentField_LostFocus" />
    <TextBlock Text="{Binding YAxisAlignmentStatusText}"
               Foreground="#64748B"
               FontSize="11"
               VerticalAlignment="Center"
               Margin="6,0,0,0" />
</StackPanel>
```

Add a third row to the template grid:

```xml
<RowDefinition Height="Auto" />
```

- [ ] **Step 7: Wire code-behind events**

Add handlers:

```csharp
private void YAxisTickReferenceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
{
    if (YAxisTickReferenceComboBox.SelectedItem is not ChartSignalValueItem item)
    {
        return;
    }

    _controller.SetYAxisTickReference(item.Key);
    RefreshSignalItems(resetValues: false);
    RenderCurrentViewport(preserveYRanges: false);
}

private void ApplyYAxisTickAlignment_Click(object sender, RoutedEventArgs e)
{
    ApplyYAxisTickAlignmentFromSignalItems();
}

private void ClearYAxisTickAlignment_Click(object sender, RoutedEventArgs e)
{
    _controller.ClearYAxisTickAlignments();
    RefreshSignalItems(resetValues: false);
    RenderCurrentViewport(preserveYRanges: false);
}

private void YAxisTickAlignmentField_Changed(object sender, RoutedEventArgs e)
{
    ApplyYAxisTickAlignmentFromSignalItems();
}

private void YAxisTickAlignmentField_LostFocus(object sender, RoutedEventArgs e)
{
    ApplyYAxisTickAlignmentFromSignalItems();
}
```

Add helper:

```csharp
private void ApplyYAxisTickAlignmentFromSignalItems()
{
    foreach (var item in _signalItems)
    {
        if (!double.TryParse(item.YAxisAlignmentValueText, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
            !double.TryParse(item.YAxisAlignmentValueText, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            DiagnosticText.Text = F("Chart.YAxisAlignment.InvalidValue", "Y 轴对齐值无效：{0}", item.DisplayName);
            return;
        }

        if (!double.TryParse(item.YAxisAlignmentStepText, NumberStyles.Float, CultureInfo.CurrentCulture, out var step) &&
            !double.TryParse(item.YAxisAlignmentStepText, NumberStyles.Float, CultureInfo.InvariantCulture, out step))
        {
            DiagnosticText.Text = F("Chart.YAxisAlignment.InvalidStep", "Y 轴每格值无效：{0}", item.DisplayName);
            return;
        }

        _controller.SetYAxisTickAlignment(item.Key, value, step, item.IsYAxisAlignmentParticipant);
    }

    DiagnosticText.Text = string.Empty;
    RefreshSignalItems(resetValues: false);
    RenderCurrentViewport(preserveYRanges: false);
}
```

- [ ] **Step 8: Populate reference combo in `RefreshSignalItems`**

After refreshing `_signalItems`, set:

```csharp
YAxisTickReferenceComboBox.ItemsSource = _signalItems;
YAxisTickReferenceComboBox.SelectedItem = _signalItems.FirstOrDefault(item => item.IsYAxisAlignmentReference);
```

Only show or enable the controls in overlay mode:

```csharp
var showAlignment = _controller.Mode == ChartDisplayMode.Overlay;
YAxisTickReferenceComboBox.IsEnabled = showAlignment;
ApplyYAxisTickAlignmentButton.IsEnabled = showAlignment;
ClearYAxisTickAlignmentButton.IsEnabled = showAlignment;
```

- [ ] **Step 9: Run WPF tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceInteractionTests"
```

Expected: pass.

- [ ] **Step 10: Commit**

```powershell
git add code/src/CanDataAnalyse.App/Charting/ChartSignalValueItem.cs code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs
git commit -m "milestone 17: add y axis tick alignment controls"
```

## Task 5: Localization and PNG Export Labels

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Exporting/PngExportLegendItem.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs`

- [ ] **Step 1: Write failing PNG legend test**

Add:

```csharp
[Test]
public void PngExportLegendMarksTickAlignedCurves()
{
    var control = new ChartWorkspaceControl();
    var sources = CreateTwoVoltageSources();
    control.SetSources(sources);
    var controller = GetField<ChartWorkspaceController>(control, "_controller");
    var first = controller.LegendItems[0].Key;
    var second = controller.LegendItems[1].Key;

    controller.SetYAxisTickReference(first);
    controller.SetYAxisTickAlignment(first, 12.5d, 0.5d, true);
    controller.SetYAxisTickAlignment(second, 12.5d, 0.5d, true);

    var labels = controller.LegendItems
        .Where(item => item.IsVisible)
        .Select(item => InvokePrivate<string>(control, "FormatExportLegendLabel", item))
        .ToArray();

    Assert.That(labels, Has.Some.Contains("12.5"));
}
```

Use the existing reflection helper style in `ChartPngExportTests.cs`.

- [ ] **Step 2: Add localization keys**

In `Strings.zh-CN.xaml`:

```xml
<system:String x:Key="Chart.YAxisAlignment.ApplySelected">对齐所选</system:String>
<system:String x:Key="Chart.YAxisAlignment.ClearAll">取消对齐</system:String>
<system:String x:Key="Chart.YAxisAlignment.Participate">参与对齐</system:String>
<system:String x:Key="Chart.YAxisAlignment.None">未对齐</system:String>
<system:String x:Key="Chart.YAxisAlignment.ReferenceFormat">参考 {0} {1}</system:String>
<system:String x:Key="Chart.YAxisAlignment.ValueFormat">对齐 {0} {1}</system:String>
<system:String x:Key="Chart.YAxisAlignment.InvalidValue">Y 轴对齐值无效：{0}</system:String>
<system:String x:Key="Chart.YAxisAlignment.InvalidStep">Y 轴每格值无效：{0}</system:String>
<system:String x:Key="Chart.YAxisAlignment.ExportFormat">刻度对齐 {0} {1}</system:String>
```

In `Strings.en-US.xaml`:

```xml
<system:String x:Key="Chart.YAxisAlignment.ApplySelected">Align Selected</system:String>
<system:String x:Key="Chart.YAxisAlignment.ClearAll">Clear Align</system:String>
<system:String x:Key="Chart.YAxisAlignment.Participate">Align</system:String>
<system:String x:Key="Chart.YAxisAlignment.None">Not aligned</system:String>
<system:String x:Key="Chart.YAxisAlignment.ReferenceFormat">Reference {0} {1}</system:String>
<system:String x:Key="Chart.YAxisAlignment.ValueFormat">Aligned {0} {1}</system:String>
<system:String x:Key="Chart.YAxisAlignment.InvalidValue">Invalid Y-axis alignment value: {0}</system:String>
<system:String x:Key="Chart.YAxisAlignment.InvalidStep">Invalid Y-axis tick step: {0}</system:String>
<system:String x:Key="Chart.YAxisAlignment.ExportFormat">Tick aligned {0} {1}</system:String>
```

- [ ] **Step 3: Mark export legend labels**

Update `FormatExportLegendLabel` in `ChartWorkspaceControl.xaml.cs`:

```csharp
private static string FormatExportLegendLabel(ChartLegendItem item)
{
    var baseLabel = string.IsNullOrWhiteSpace(item.Unit)
        ? item.DisplayName
        : $"{item.DisplayName} ({item.Unit})";

    if (item.YAxisTickAlignment is { IsParticipant: true } alignment)
    {
        return $"{baseLabel} - {F("Chart.YAxisAlignment.ExportFormat", "刻度对齐 {0} {1}", FormatValue(alignment.Value), item.Unit)}";
    }

    return baseLabel;
}
```

If `FormatExportLegendLabel` is currently static and cannot call `F`, make it an instance method or use `LocalizationRuntime.FormatOrFallback`.

- [ ] **Step 4: Run localization and export tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartPngExportTests|FullyQualifiedName~HardcodedUiTextTests"
```

Expected: pass.

- [ ] **Step 5: Commit**

```powershell
git add code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs code/src/CanDataAnalyse.App/Exporting/PngExportLegendItem.cs code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs
git commit -m "milestone 17: localize and export tick alignment state"
```

## Task 6: Integration Verification

**Files:**
- Modify only if tests expose issues:
  - `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
  - `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
  - `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs`

- [ ] **Step 1: Run full test suite**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln
```

Expected: all tests pass.

- [ ] **Step 2: Manual app verification**

Run the app with the existing launch pattern:

```powershell
dotnet run --project code/src/CanDataAnalyse.App/CanDataAnalyse.App.csproj
```

Manual checks:

1. Load DBC and a sample log.
2. Select at least two same-unit voltage signals.
3. Switch to overlay mode.
4. Show their Y axes.
5. Set reference axis to one voltage signal.
6. Set both voltage signals to participate with value `12.5` and step `0.5`.
7. Verify `12.5 V` appears on the same horizontal level for both visible Y axes.
8. Change one signal to value `13.0`; verify its `13.0 V` tick aligns to the reference line.
9. Add a current signal with value `0` and step `10`; verify it can align without using a voltage-only shortcut.
10. Switch to stacked mode; verify alignment controls are disabled or visually inactive.
11. Switch back to overlay mode; verify previous settings are still visible.
12. Hover the chart; verify values are real physical values.
13. Enable A/B measurement; verify `DeltaY` uses real values.
14. Export PNG; verify legend marks tick-aligned curves.
15. Export Excel; verify Excel values are unchanged real/interpolated values.

- [ ] **Step 3: Check worktree**

Run:

```powershell
git status --short
```

Expected: only intended M17 files are modified before final commit.

- [ ] **Step 4: Final commit**

```powershell
git add code/src/CanDataAnalyse.App/Charting code/src/CanDataAnalyse.App/Exporting code/src/CanDataAnalyse.App/Resources/Localization code/tests/CanDataAnalyse.App.Tests
git commit -m "milestone 17: implement y axis tick alignment"
```

## Self-Review

Spec coverage:

1. User-chosen reference axis is covered by Tasks 2 and 4.
2. User-chosen participants are covered by Tasks 2 and 4.
3. Per-curve alignment value and step are covered by Tasks 2, 3, and 4.
4. Voltage/current/SOC flexibility is covered by Task 4 and manual verification.
5. Independent axes remain independent because Task 3 adjusts per-series ranges, not shared axis binding.
6. Real hover/cursor/export data remains unchanged because the plan does not touch decoded series values, cursor sample lookup, or Excel export.
7. PNG export marking is covered by Task 5.
8. Overlay-only behavior is covered by Task 2 and Task 6.

Placeholder scan:

- No incomplete placeholder marker remains in this plan.
- The only intentionally flexible item is ScottPlot exact tick generator customization; the plan still defines a concrete first-pass behavior: align the chosen value to the same relative Y position.

Type consistency:

- `ChartYAxisTickAlignment` is introduced in Task 1 and reused in Tasks 2-5.
- `YAxisTickAlignments` is introduced in Task 1 and consumed by `ScottPlotChartAdapter` in Task 3.
- UI names in Task 4 match the WPF test field names.
