# CANDataAnalyse

CANDataAnalyse is a Windows desktop tool for offline CAN log analysis. It loads DBC files, parses ASC or CSV logs, decodes selected CAN signals, and displays interactive engineering charts for inspection, comparison, and export.

The project is built with .NET 8, WPF, NUnit, and ScottPlot 5.

## Current Milestone

M20: Excel per-second summaries and analysis reliability (2026-09-07).
This version adds a three-second previous-value limit for per-second Excel
exports, preserves full chart samples with visibility-only markers, improves DBC
and CSV handling, and hardens aligned Y-axis ticks and Excel file replacement.
See [M20 scope and verification](docs/superpowers/plans/2026-09-07-milestone-20-analysis-reliability.md).
The scoped code review has passed; live following is excluded from this
acceptance, and million-point WPF interaction performance remains to be verified.

## Highlights

- Load DBC files and browse messages/signals in a searchable tree.
- Parse Vector-style ASC logs and template-based CSV logs.
- Auto-discover matching CSV templates and show detailed mismatch diagnostics.
- Decode selected Classic CAN signals into physical time series.
- Plot signals in overlay mode or per-signal subplot mode.
- Inspect charts with pan, zoom, hover values, measurement cursors, multiple Y axes, line width controls, and Y-axis tick alignment.
- Follow growing log files for near-real-time analysis.
- Export the current chart to PNG and decoded signal data to Excel.
- Switch UI language between Chinese and English.

## Typical Use Cases

- BMS and battery pack log analysis.
- Vehicle CAN log inspection.
- Comparing voltage, current, SOC, temperature, and fault signals over time.
- Checking CSV log compatibility when different tools export different column layouts.
- Producing quick screenshots or Excel extracts for debugging reports.

## Supported Inputs

| Type | Status |
| --- | --- |
| DBC | Message and signal parsing through the project DBC adapter |
| ASC | Streaming Classic CAN log parsing |
| CSV | Template-driven parsing with auto-discovery support |
| CAN FD | Not in current scope |

CSV templates are stored in the application root template directory. The template editor is included in the desktop app and supports preview, validation, and saving reusable templates.

## Chart Features

The chart workspace is designed for engineering analysis rather than presentation-only plotting:

- Overlay and per-signal subplot views.
- Stable signal colors based on DBC order.
- Real sample based hover values and measurement cursor values.
- Hidden/visible curve toggling without deleting data.
- Multiple physical Y axes for overlay analysis.
- Y-axis tick alignment so values such as `12.5 V`, `0 A`, or `50 %` can line up on the same grid line.
- PNG export with a compact legend.

Displayed lines may use visualization helpers such as hold interpolation, but cursor readings, statistics, Excel export, and decoded values are based on real samples.

## Repository Layout

```text
code/
  CANDataAnalyse.sln
  src/
    CanDataAnalyse.Core/        Core parsing, templates, decoding, chart data
    CanDataAnalyse.App/         WPF desktop application
    CanDataAnalyse.ChartDemo/   Standalone chart demo and manual validation app
  tests/
    CanDataAnalyse.Core.Tests/
    CanDataAnalyse.App.Tests/
assets/                         Sample files and validation assets
docs/superpowers/               Milestone plans, specs, and acceptance notes
scripts/                        Helper scripts for samples and validation
source/                         Source assets such as application icons
```

## Build

Prerequisites:

- Windows 10/11
- .NET 8 SDK
- Visual Studio 2022 or the .NET CLI

Build from the repository root:

```powershell
dotnet build code\CANDataAnalyse.sln --no-restore
```

If packages have not been restored yet, run:

```powershell
dotnet restore code\CANDataAnalyse.sln
dotnet build code\CANDataAnalyse.sln
```

## Run

From Visual Studio, open:

```text
code/CANDataAnalyse.sln
```

Set `CanDataAnalyse.App` as the startup project and run it.

From the command line:

```powershell
dotnet run --project code\src\CanDataAnalyse.App\CanDataAnalyse.App.csproj
```

## Test

Run all tests:

```powershell
dotnet test code\CANDataAnalyse.sln --no-restore
```

Run the app/chart tests only:

```powershell
dotnet test code\tests\CanDataAnalyse.App.Tests\CanDataAnalyse.App.Tests.csproj --no-restore
```

Some environments may show `NU1900` warnings if NuGet vulnerability metadata cannot be reached. These warnings do not indicate test failures.

## Project Status

This repository is under active milestone-based development. The current focus is a practical offline CAN analysis workflow:

1. Import DBC.
2. Import ASC or CSV log.
3. Select signals.
4. Generate charts.
5. Inspect, align, measure, and export results.

The project is suitable for engineering experimentation and internal analysis workflows. It is not yet presented as a polished commercial release.

## Notes

- Current CAN support focuses on Classic CAN frames.
- CSV compatibility is handled through templates rather than hard-coded formats.
- Large-file work is designed around streaming parsers and bounded UI rendering paths.
- Real-time follow mode is intended for growing log files, not direct CAN hardware capture.
