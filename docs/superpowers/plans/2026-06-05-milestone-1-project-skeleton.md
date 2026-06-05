# Milestone 1 Project Skeleton Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the first compilable .NET 8 solution skeleton for the CAN data analysis desktop application, including a WPF shell, a core domain library, and unit tests for the core model.

**Architecture:** Keep the UI and core domain separated from the start. `CanDataAnalyse.Core` owns CAN/DBC/log/project domain types with no WPF dependency; `CanDataAnalyse.App` is the WPF entry point; `CanDataAnalyse.Core.Tests` verifies model behavior before parser and chart implementation begin.

**Tech Stack:** .NET 8, C# 12, WPF, NUnit, nullable reference types, implicit usings.

---

## File Structure

- Create `code/CANDataAnalyse.sln`: solution containing all projects.
- Create `code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj`: domain library.
- Create `code/src/CanDataAnalyse.Core/Domain/*.cs`: small immutable domain records and enums.
- Create `code/src/CanDataAnalyse.App/CanDataAnalyse.App.csproj`: WPF shell project.
- Create `code/src/CanDataAnalyse.App/App.xaml`: WPF application entry.
- Create `code/src/CanDataAnalyse.App/MainWindow.xaml`: first workbench shell.
- Create `code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj`: NUnit test project.
- Create `code/tests/CanDataAnalyse.Core.Tests/Domain/*.cs`: unit tests for model invariants.

## Task 1: Create Solution And Projects

**Files:**
- Create: `code/CANDataAnalyse.sln`
- Create: `code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj`
- Create: `code/src/CanDataAnalyse.App/CanDataAnalyse.App.csproj`
- Create: `code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj`

- [ ] **Step 1: Scaffold the solution**

Run:

```powershell
Set-Location D:\aTemporaryProject\CANDataAnalyse
dotnet new sln -n CANDataAnalyse -o code -f sln
dotnet new classlib -n CanDataAnalyse.Core -o code/src/CanDataAnalyse.Core -f net8.0
dotnet new wpf -n CanDataAnalyse.App -o code/src/CanDataAnalyse.App -f net8.0-windows
dotnet new nunit -n CanDataAnalyse.Core.Tests -o code/tests/CanDataAnalyse.Core.Tests -f net8.0
dotnet sln code/CANDataAnalyse.sln add code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj
dotnet sln code/CANDataAnalyse.sln add code/src/CanDataAnalyse.App/CanDataAnalyse.App.csproj
dotnet sln code/CANDataAnalyse.sln add code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj
dotnet add code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj reference code/src/CanDataAnalyse.Core/CanDataAnalyse.Core.csproj
```

Expected: all commands exit with code 0.

- [ ] **Step 2: Normalize project files**

Set `CanDataAnalyse.Core.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <LangVersion>12.0</LangVersion>
  </PropertyGroup>
</Project>
```

Set `CanDataAnalyse.App.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\CanDataAnalyse.Core\CanDataAnalyse.Core.csproj" />
  </ItemGroup>
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>12.0</LangVersion>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
</Project>
```

Expected: WPF depends on core, core has no UI dependency.

## Task 2: Add Core CAN Frame Model

**Files:**
- Create: `code/tests/CanDataAnalyse.Core.Tests/Domain/CanFrameTests.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanFrame.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanFrameFormat.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanFrameKind.cs`

- [ ] **Step 1: Write failing tests**

Test content:

```csharp
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Domain;

public sealed class CanFrameTests
{
    [Test]
    public void CreateDataFrameRejectsMoreThanEightBytes()
    {
        var data = Enumerable.Range(0, 9).Select(x => (byte)x).ToArray();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanFrame.CreateDataFrame(0.125, 0x123, CanFrameFormat.Standard, data));
    }

    [Test]
    public void CreateDataFrameCopiesPayload()
    {
        var data = new byte[] { 0x11, 0x22 };

        var frame = CanFrame.CreateDataFrame(0.125, 0x123, CanFrameFormat.Standard, data);
        data[0] = 0xFF;

        Assert.That(frame.TimestampSeconds, Is.EqualTo(0.125));
        Assert.That(frame.Id, Is.EqualTo(0x123));
        Assert.That(frame.Format, Is.EqualTo(CanFrameFormat.Standard));
        Assert.That(frame.Kind, Is.EqualTo(CanFrameKind.Data));
        Assert.That(frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
    }
}
```

- [ ] **Step 2: Run tests to verify RED**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore
```

Expected: FAIL because `CanDataAnalyse.Core.Domain` types do not exist.

- [ ] **Step 3: Implement minimal model**

Create:

```csharp
namespace CanDataAnalyse.Core.Domain;

public enum CanFrameFormat
{
    Standard = 0,
    Extended = 1
}
```

```csharp
namespace CanDataAnalyse.Core.Domain;

public enum CanFrameKind
{
    Data = 0,
    Remote = 1,
    Error = 2
}
```

```csharp
namespace CanDataAnalyse.Core.Domain;

public sealed record CanFrame
{
    private CanFrame(
        double timestampSeconds,
        uint id,
        CanFrameFormat format,
        CanFrameKind kind,
        IReadOnlyList<byte> data)
    {
        TimestampSeconds = timestampSeconds;
        Id = id;
        Format = format;
        Kind = kind;
        Data = data;
    }

    public double TimestampSeconds { get; }

    public uint Id { get; }

    public CanFrameFormat Format { get; }

    public CanFrameKind Kind { get; }

    public IReadOnlyList<byte> Data { get; }

    public int Dlc => Data.Count;

    public static CanFrame CreateDataFrame(double timestampSeconds, uint id, CanFrameFormat format, IReadOnlyList<byte> data)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "Classic CAN data length must be 0 to 8 bytes.");
        }

        return new CanFrame(timestampSeconds, id, format, CanFrameKind.Data, data.ToArray());
    }
}
```

- [ ] **Step 4: Run tests to verify GREEN**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj
```

Expected: PASS.

## Task 3: Add DBC Domain Definitions

**Files:**
- Create: `code/tests/CanDataAnalyse.Core.Tests/Domain/CanDatabaseTests.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanDatabase.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanMessageDefinition.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanSignalDefinition.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/CanValueDescription.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/SignalByteOrder.cs`

- [ ] **Step 1: Write failing tests**

Test content:

```csharp
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Domain;

public sealed class CanDatabaseTests
{
    [Test]
    public void DatabaseExposesMessagesAndSignals()
    {
        var signal = new CanSignalDefinition(
            Name: "VehicleSpeed",
            StartBit: 8,
            Length: 16,
            ByteOrder: SignalByteOrder.Intel,
            IsSigned: false,
            Factor: 0.01,
            Offset: 0,
            Minimum: 0,
            Maximum: 250,
            Unit: "km/h",
            Receivers: new[] { "VCU" },
            ValueDescriptions: Array.Empty<CanValueDescription>());

        var message = new CanMessageDefinition(
            Id: 0x123,
            Format: CanFrameFormat.Standard,
            Name: "VehicleStatus",
            Dlc: 8,
            Transmitter: "BMS",
            Signals: new[] { signal });

        var database = new CanDatabase(new[] { message });

        Assert.That(database.Messages, Has.Count.EqualTo(1));
        Assert.That(database.Messages[0].Signals[0].Name, Is.EqualTo("VehicleSpeed"));
    }
}
```

- [ ] **Step 2: Run tests to verify RED**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore
```

Expected: FAIL because DBC domain types do not exist.

- [ ] **Step 3: Implement immutable definitions**

Create concise records for the types named in Step 1. Constructors should copy enumerable inputs to arrays to avoid external mutation.

- [ ] **Step 4: Run tests to verify GREEN**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj
```

Expected: PASS.

## Task 4: Add Project State Model

**Files:**
- Create: `code/tests/CanDataAnalyse.Core.Tests/Domain/AnalysisProjectTests.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/AnalysisProject.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/SelectedSignal.cs`
- Create: `code/src/CanDataAnalyse.Core/Domain/ChartDisplayMode.cs`

- [ ] **Step 1: Write failing tests**

Test content:

```csharp
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Domain;

public sealed class AnalysisProjectTests
{
    [Test]
    public void NewProjectStartsWithEmptySelectionAndOverlayMode()
    {
        var project = AnalysisProject.CreateEmpty();

        Assert.That(project.SelectedSignals, Is.Empty);
        Assert.That(project.DisplayMode, Is.EqualTo(ChartDisplayMode.Overlay));
    }
}
```

- [ ] **Step 2: Run tests to verify RED**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore
```

Expected: FAIL because project state types do not exist.

- [ ] **Step 3: Implement project state records**

Create `ChartDisplayMode` with `Overlay` and `StackedSignals`. Create `SelectedSignal` with message id, signal name, unit, color, and visibility. Create `AnalysisProject.CreateEmpty()` returning no paths, no selected signals, and overlay mode.

- [ ] **Step 4: Run tests to verify GREEN**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj
```

Expected: PASS.

## Task 5: Add First WPF Workbench Shell

**Files:**
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`

- [ ] **Step 1: Build current solution**

Run:

```powershell
dotnet build code/CANDataAnalyse.sln
```

Expected: PASS before UI shell changes.

- [ ] **Step 2: Replace default WPF window with workbench shell**

Use a `DockPanel` root with top toolbar buttons for DBC, log, CSV template, project save/open, generate curve, and export PNG. Add left signal-selection placeholder, center chart placeholder, right selected-signal placeholder, and bottom diagnostics/status area.

- [ ] **Step 3: Build solution**

Run:

```powershell
dotnet build code/CANDataAnalyse.sln
```

Expected: PASS.

## Task 6: Final Verification

**Files:**
- Verify: `code/CANDataAnalyse.sln`

- [ ] **Step 1: Run full tests**

Run:

```powershell
dotnet test code/CANDataAnalyse.sln
```

Expected: all tests pass.

- [ ] **Step 2: Run full build**

Run:

```powershell
dotnet build code/CANDataAnalyse.sln
```

Expected: build exits with code 0.

- [ ] **Step 3: Check git status**

Run:

```powershell
cmd /c "set PATH=D:\software\Git\cmd;%PATH% && git status --short"
```

Expected: only the intended milestone files are changed or untracked.
