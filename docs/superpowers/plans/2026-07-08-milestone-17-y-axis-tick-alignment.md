# Milestone 17 Y Axis Tick Alignment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** In overlay chart mode, allow users to align selected physical Y axes by a chosen tick value, so values like `12.5 V`, `0 A`, or `50 %` appear on the same horizontal grid line while every curve still uses real physical values.

**Architecture:** Add a small tick-alignment state model owned by `ChartWorkspaceController`, pass it through `ChartRenderSnapshot`, and let `ScottPlotChartAdapter` calculate per-axis display ranges from that state. The UI exposes this through a compact popup in the chart toolbar, avoiding more controls in each legend row.

**Tech Stack:** .NET 8, WPF, ScottPlot.WPF 5.1.58, NUnit, existing localization resources.

---

## Current Context

M17 must start only after M16 is accepted and version-managed. The current working tree contains M16 CSV template auto-discovery changes and a small chart marker visibility fix; do not create a real M17 branch or commit M17 implementation on top of an unreviewed dirty M16 state.

When M16 is accepted:

1. Commit M16 implementation.
2. Merge accepted M16 into local `master`.
3. Create `codex/milestone-17-y-axis-tick-alignment` from `master`.
4. Commit this plan first with:

```powershell
git add docs/superpowers/plans/2026-07-08-milestone-17-y-axis-tick-alignment.md
git commit -m "milestone 17: define y axis tick alignment plan"
```

## Scope

### In Scope

- Overlay mode only.
- Multiple visible physical Y axes still use real decoded physical values.
- User chooses:
  - a reference signal axis;
  - which visible signals participate;
  - an alignment value for each participating signal;
  - a positive tick step hint for each participating signal.
- The same alignment value position must map to the same vertical pixel fraction for all participating axes.
- Hover values, A/B measurement values, `DeltaY`, Excel export, CSV/ASC parsing and decoded time series remain unchanged real values.
- PNG export keeps the current visible chart and marks aligned curves in the export legend.

### Out of Scope

- No multi-axis editor with saved presets.
- No automatic unit conversion.
- No custom per-axis color selection.
- No changes to DBC decoding, log parsing, real-time follow reading, or Excel data semantics.
- No stacked-mode tick alignment; stacked plots already have independent plot areas.

## User-Facing Behavior

1. Chart toolbar adds a compact rounded button: `刻度对齐`.
2. Button opens a popup:
   - reference signal dropdown, only visible overlay signals;
   - participant list, one row per visible signal;
   - each participant row has `参与` checkbox, `对齐值`, `步长`;
   - actions: `应用`, `清除`.
3. Popup is disabled in per-signal subplot mode and shows text `仅单图叠加可用`.
4. Hidden curves do not participate in alignment and do not consume visible Y-axis quota.
5. If a curve is shown again, its last alignment settings are retained but not applied until it is visible and participating.
6. If the user manually drags or zooms a participating Y axis, that signal exits alignment and becomes manual range. This prevents the chart from fighting the user's manual view.
7. `恢复全局` clears all manual Y ranges and tick alignment state.
8. `仅适配 Y 轴` clears tick alignment for affected visible signals and applies normal viewport Y fitting.
9. `仅适配 X 轴` does not change Y ranges or tick alignment state.

## Data Model

Create `code/src/CanDataAnalyse.App/Charting/ChartYAxisTickAlignment.cs`:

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

Extend `ChartRenderSnapshot` with:

```csharp
public IReadOnlyDictionary<ChartSeriesKey, ChartYAxisTickAlignment> YAxisTickAlignments { get; }
```

Constructor rule:

```csharp
YAxisTickAlignments = yAxisTickAlignments is null
    ? new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>()
    : new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>(yAxisTickAlignments);
```

Extend `ChartLegendItem` or `ChartSignalValueItem` only with display status, not with business logic. The controller remains the owner of alignment state.

## Range Algorithm

The chosen aligned value must land at a consistent relative vertical position on all participating axes. Use one deterministic anchor fraction:

```csharp
private const double AlignmentAnchorFractionFromBottom = 0.44d;
private const double MinimumTickCountAroundAnchor = 8d;
```

For each participating series:

```csharp
var baseRange = existingRange; // auto or manual unless user preserved mouse range wins
var minimumSpan = alignment.Step * MinimumTickCountAroundAnchor;
var span = Math.Max(baseRange.Span, minimumSpan);
var minimum = alignment.Value - (span * AlignmentAnchorFractionFromBottom);
var maximum = minimum + span;
```

Rules:

- Preserved mouse Y range wins over alignment for that render and should remove the signal from participation.
- Non-participating axes keep existing M11/M14 Y behavior.
- Alignment never changes `ChartSeriesSource`, `SignalTimeSeries`, cursor samples, exported Excel values, or statistics.

## File Map

- Create: `code/src/CanDataAnalyse.App/Charting/ChartYAxisTickAlignment.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartRenderSnapshot.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartLegendItem.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartSignalValueItem.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs`

## Task 1: State and Snapshot

**Files:**

- Create: `code/src/CanDataAnalyse.App/Charting/ChartYAxisTickAlignment.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartRenderSnapshot.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartLegendItem.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`

- [ ] Add failing tests:

```csharp
[Test]
public void TickAlignmentRejectsInvalidValues()
{
    var key = ChartSeriesKey.Create(0x100, "Msg", CanIdFormat.Standard, "Voltage");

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
    var key = ChartSeriesKey.Create(0x100, "Msg", CanIdFormat.Standard, "Voltage");
    var alignment = new ChartYAxisTickAlignment(key, 12.5d, 0.5d, true, true);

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

- [ ] Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~TickAlignment"
```

Expected before implementation: tests fail because the new type/snapshot property does not exist.

- [ ] Implement `ChartYAxisTickAlignment` and snapshot property.
- [ ] Update constructor call sites to pass default empty alignment state.
- [ ] Run the same filtered tests until green.

## Task 2: Controller Ownership

**Files:**

- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceControllerTests.cs`

- [ ] Add controller tests:

```csharp
[Test]
public void TickAlignmentCanChooseReferenceAndParticipants()
{
    var controller = CreateControllerWithVoltageAndCurrentSources();
    var voltage = controller.LegendItems.Single(item => item.SignalName == "Voltage").Key;
    var current = controller.LegendItems.Single(item => item.SignalName == "Current").Key;

    controller.SetYAxisTickReference(voltage);
    controller.SetYAxisTickAlignment(voltage, 12.5d, 0.5d, true);
    controller.SetYAxisTickAlignment(current, 0d, 10d, true);

    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.Multiple(() =>
    {
        Assert.That(snapshot.YAxisTickAlignments[voltage].IsReference, Is.True);
        Assert.That(snapshot.YAxisTickAlignments[voltage].IsParticipant, Is.True);
        Assert.That(snapshot.YAxisTickAlignments[current].Value, Is.EqualTo(0d));
        Assert.That(snapshot.YAxisTickAlignments[current].Step, Is.EqualTo(10d));
    });
}

[Test]
public void TickAlignmentIsOverlayOnly()
{
    var controller = CreateControllerWithVoltageAndCurrentSources();
    var voltage = controller.LegendItems.Single(item => item.SignalName == "Voltage").Key;

    controller.SetYAxisTickReference(voltage);
    controller.SetYAxisTickAlignment(voltage, 12.5d, 0.5d, true);
    controller.SetMode(ChartDisplayMode.StackedSignals);

    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.That(snapshot.YAxisTickAlignments, Is.Empty);
}

[Test]
public void ResetAllYAxisRangesClearsTickAlignment()
{
    var controller = CreateControllerWithVoltageAndCurrentSources();
    var voltage = controller.LegendItems.Single(item => item.SignalName == "Voltage").Key;

    controller.SetYAxisTickReference(voltage);
    controller.SetYAxisTickAlignment(voltage, 12.5d, 0.5d, true);
    controller.ResetAllYAxisRanges();

    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.That(snapshot.YAxisTickAlignments.Values.Any(item => item.IsParticipant), Is.False);
}
```

- [ ] Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceControllerTests"
```

- [ ] Add controller fields:

```csharp
private readonly Dictionary<ChartSeriesKey, ChartYAxisTickAlignment> _yAxisTickAlignmentsByKey = new();
private ChartSeriesKey? _yAxisTickReferenceKey;
```

- [ ] Add public methods:

```csharp
public void SetYAxisTickReference(ChartSeriesKey key)
public void SetYAxisTickAlignment(ChartSeriesKey key, double value, double step, bool isParticipant)
public void ClearYAxisTickAlignments()
public void RemoveYAxisTickAlignment(ChartSeriesKey key)
```

- [ ] In `SetSources`, remove alignment entries for stale keys.
- [ ] In `BuildSnapshot`, include alignment state only when `Mode == ChartDisplayMode.Overlay`.
- [ ] In `ToggleVisibility`, hidden series should no longer participate in the snapshot.
- [ ] In `ResetAllYAxisRanges`, clear alignment state.
- [ ] Run controller tests again.

## Task 3: ScottPlot Range Application

**Files:**

- Modify: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`

- [ ] Add adapter test:

```csharp
[Test]
public void OverlayAlignedYAxesPlaceAlignmentValueAtSameRelativePosition()
{
    var adapter = new ScottPlotChartAdapter(new WpfPlot());
    var controller = CreateControllerWithTwoVoltageSources();
    var first = controller.LegendItems[0].Key;
    var second = controller.LegendItems[1].Key;

    controller.ToggleDedicatedYAxis(first);
    controller.ToggleDedicatedYAxis(second);
    controller.SetYAxisTickReference(first);
    controller.SetYAxisTickAlignment(first, 12.5d, 0.5d, true);
    controller.SetYAxisTickAlignment(second, 12.5d, 0.5d, true);

    var viewport = new ChartWorkspaceViewport(0d, 10d, 800);
    adapter.Render(controller.BuildSnapshot(viewport), viewport);

    var ranges = adapter.CaptureYRanges();
    var firstRange = ranges[ChartPlotKey.ForSeries(first)];
    var secondRange = ranges[ChartPlotKey.ForSeries(second)];
    var firstFraction = (12.5d - firstRange.Min) / firstRange.Span;
    var secondFraction = (12.5d - secondRange.Min) / secondRange.Span;

    Assert.That(secondFraction, Is.EqualTo(firstFraction).Within(0.0001d));
}
```

- [ ] Run:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~OverlayAlignedYAxesPlaceAlignmentValueAtSameRelativePosition"
```

- [ ] Implement range resolver in `ScottPlotChartAdapter.ResolveYRange`.
- [ ] Preserve current M11/M14 behavior:
  - dedicated Y axis colors remain per signal;
  - line width still applies;
  - marker visibility still uses real data points;
  - hidden curves are not rendered;
  - mouse-preserved Y ranges win and should remove alignment participation through the controller.
- [ ] Run all chart interaction tests.

## Task 4: Compact Popup UI

**Files:**

- Modify: `code/src/CanDataAnalyse.App/Charting/ChartSignalValueItem.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`
- Modify: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs`

- [ ] Add WPF surface test:

```csharp
[Test]
public void ChartWorkspaceLayoutContainsTickAlignmentPopupControls()
{
    var control = new ChartWorkspaceControl();

    Assert.Multiple(() =>
    {
        Assert.That(GetField<Button>(control, "YAxisTickAlignmentButton"), Is.Not.Null);
        Assert.That(GetField<Popup>(control, "YAxisTickAlignmentPopup"), Is.Not.Null);
        Assert.That(GetField<ComboBox>(control, "YAxisTickReferenceComboBox"), Is.Not.Null);
        Assert.That(GetField<Button>(control, "ApplyYAxisTickAlignmentButton"), Is.Not.Null);
        Assert.That(GetField<Button>(control, "ClearYAxisTickAlignmentButton"), Is.Not.Null);
    });
}
```

- [ ] Add view model properties:

```csharp
public bool IsYAxisAlignmentReference { get; }
public bool IsYAxisAlignmentParticipant { get; set; }
public string YAxisAlignmentValueText { get; set; }
public string YAxisAlignmentStepText { get; set; }
public string YAxisAlignmentStatusText { get; }
```

- [ ] Add toolbar button and popup:

```xml
<Button x:Name="YAxisTickAlignmentButton"
        Content="{DynamicResource Chart.YAxisAlignment.Button}"
        Click="YAxisTickAlignmentButton_Click" />
<Popup x:Name="YAxisTickAlignmentPopup"
       PlacementTarget="{Binding ElementName=YAxisTickAlignmentButton}"
       Placement="Bottom"
       StaysOpen="False">
    <!-- Reference ComboBox, participant ListBox, Apply, Clear -->
</Popup>
```

- [ ] Popup layout rules:
  - rounded border, white background, light border;
  - width around `360`;
  - participant rows use compact text boxes, not large buttons;
  - no controls are added into the already dense signal tree;
  - no extra always-visible columns in the legend list.
- [ ] Code-behind parses numbers using current culture first, then invariant culture.
- [ ] Invalid values show localized diagnostic text and do not apply partial state.
- [ ] Stacked mode disables the button and closes the popup.
- [ ] Add localization keys:
  - `Chart.YAxisAlignment.Button`
  - `Chart.YAxisAlignment.Reference`
  - `Chart.YAxisAlignment.Participate`
  - `Chart.YAxisAlignment.Value`
  - `Chart.YAxisAlignment.Step`
  - `Chart.YAxisAlignment.Apply`
  - `Chart.YAxisAlignment.Clear`
  - `Chart.YAxisAlignment.OverlayOnly`
  - `Chart.YAxisAlignment.InvalidValue`
  - `Chart.YAxisAlignment.InvalidStep`

## Task 5: Manual Interaction Rules

**Files:**

- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceController.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`

- [ ] Add test:

```csharp
[Test]
public void PreservedMouseYRangeRemovesSignalFromTickAlignment()
{
    var controller = CreateControllerWithTwoVoltageSources();
    var key = controller.LegendItems[0].Key;
    controller.SetYAxisTickReference(key);
    controller.SetYAxisTickAlignment(key, 12.5d, 0.5d, true);

    controller.ApplyPreservedYAxisRanges(new Dictionary<ChartPlotKey, CoordinateRange>
    {
        [ChartPlotKey.ForSeries(key)] = new CoordinateRange(10d, 20d)
    });

    var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 10d, 800));

    Assert.That(snapshot.YAxisTickAlignments[key].IsParticipant, Is.False);
}
```

- [ ] In `ApplyPreservedYAxisRanges`, when a user-driven range becomes manual, call `RemoveYAxisTickAlignment(key)`.
- [ ] Ensure `FitYAxisToViewport` removes alignment for affected visible signals.
- [ ] Ensure `FitXAxis` keeps alignment unchanged.
- [ ] Ensure `ResetView` clears all alignment.

## Task 6: PNG and Export Semantics

**Files:**

- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartPngExportTests.cs`

- [ ] Add PNG label test:

```csharp
[Test]
public void PngExportLegendMarksTickAlignedCurves()
{
    var control = new ChartWorkspaceControl();
    var sources = CreateTwoVoltageSources();
    control.SetSources(sources);
    var controller = GetField<ChartWorkspaceController>(control, "_controller");
    var key = controller.LegendItems[0].Key;

    controller.SetYAxisTickReference(key);
    controller.SetYAxisTickAlignment(key, 12.5d, 0.5d, true);

    var label = InvokePrivate<string>(
        control,
        "FormatExportLegendLabel",
        controller.LegendItems[0]);

    Assert.That(label, Does.Contain("12.5"));
}
```

- [ ] Export legend label format:
  - Chinese: `信号名 (单位) - 刻度对齐 12.5`
  - English: `Signal (unit) - aligned at 12.5`
- [ ] Excel export tests should remain unchanged. M17 must not add alignment columns or transformed Y values to Excel.

## Task 7: Verification

- [ ] Run targeted tests:

```powershell
dotnet test code/CANDataAnalyse.sln --filter "FullyQualifiedName~ChartWorkspaceControllerTests|FullyQualifiedName~ChartWorkspaceInteractionTests|FullyQualifiedName~ChartPngExportTests|FullyQualifiedName~HardcodedUiTextTests" --no-restore
```

- [ ] Run full tests:

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
```

- [ ] Build:

```powershell
dotnet build code/CANDataAnalyse.sln --no-restore
```

- [ ] Whitespace check:

```powershell
git diff --check
```

- [ ] Manual acceptance:
  - load existing DBC and ASC sample;
  - select at least two voltage signals and one current signal;
  - generate overlay chart;
  - show dedicated Y axes for at least two signals;
  - align voltage signals at `12.5 V`;
  - align current at `0 A`;
  - verify the chosen values are on the same horizontal level;
  - hover and A/B measurement still show real physical values;
  - hide a curve and verify it stops participating;
  - manually zoom a Y axis and verify that curve exits alignment;
  - `仅适配 X 轴` keeps alignment;
  - `仅适配 Y 轴` clears alignment for visible signals;
  - `恢复全局` clears alignment;
  - PNG export marks aligned curves;
  - Excel export still contains real curve values only.

## Version Management

M17 must not be committed on top of unaccepted M16 work. After M16 is accepted:

```powershell
git switch master
git merge --ff-only codex/milestone-16-csv-template-auto-discovery
git switch -c codex/milestone-17-y-axis-tick-alignment
```

Plan commit:

```powershell
git add docs/superpowers/plans/2026-07-08-milestone-17-y-axis-tick-alignment.md
git commit -m "milestone 17: define y axis tick alignment plan"
```

Implementation commit after review passes:

```powershell
git add code/src/CanDataAnalyse.App/Charting code/src/CanDataAnalyse.App/Resources/Localization code/tests/CanDataAnalyse.App.Tests
git commit -m "milestone 17: implement y axis tick alignment"
```

No GitHub push for this milestone unless explicitly requested.

## Self-Review

- Spec coverage: reference axis, participants, alignment value, step, overlay-only behavior, hidden curves, mouse manual range, PNG label and unchanged real data exports are all covered.
- Scope control: no log parsing, decoding, real-time following, Excel semantics, or broad UI redesign is included.
- UI density: controls live in a popup, not as permanent row clutter.
- Data safety: alignment changes axis display ranges only; original time series and decoded values are untouched.
- Testability: controller behavior, adapter pixel-position semantics, WPF surface, localization, PNG legend and manual interaction rules all have test hooks.
