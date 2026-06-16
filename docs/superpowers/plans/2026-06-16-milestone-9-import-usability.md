# Milestone 9 Import Usability Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add CSV/template automatic match validation and unified DBC/ASC/CSV import preflight for both file buttons and drag/drop.

**Architecture:** Keep CSV sampling validation in Core so preview, formal parsing, and automatic matching share the same row conversion rules. Add an App workspace import coordinator that classifies files, validates combinations, handles replacement confirmation as an injected decision, and calls the existing workspace controller; WPF buttons and drag/drop both call this same coordinator.

**Tech Stack:** .NET 8, WPF, NUnit, existing Core CSV parser, existing App workspace controller.

---

## File Map

- Create `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchStatus.cs`: automatic CSV/template validation states.
- Create `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchIssue.cs`: aggregated validation error summary.
- Create `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchResult.cs`: immutable validation result.
- Create `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchValidator.cs`: streaming sample validator that reuses `CsvFrameRowParser`.
- Modify `code/src/CanDataAnalyse.Core/CsvTemplates/CsvRowParseException.cs`: expose field name and raw value for aggregation if not already accessible.
- Create `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportFileType.cs`: DBC/log/unsupported file categories.
- Create `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCandidate.cs`: classified file.
- Create `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportPreflightResult.cs`: accepted/rejected import plan and user-facing errors.
- Create `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportPreflight.cs`: file classification, combination validation, existence/read checks.
- Create `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCoordinator.cs`: shared import flow for buttons and drag/drop.
- Modify `code/src/CanDataAnalyse.App/Workspace/MainWorkspaceController.cs`: CSV validation state, generation gate, invalidation rules.
- Modify `code/src/CanDataAnalyse.App/MainWindow.xaml`: allow drag/drop, add overlay, add CSV validation status/actions.
- Modify `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`: call import coordinator from buttons and drag/drop, run/cancel match validation.
- Create `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateMatchValidatorTests.cs`.
- Create `code/tests/CanDataAnalyse.App.Tests/Workspace/WorkspaceImportPreflightTests.cs`.
- Create `code/tests/CanDataAnalyse.App.Tests/Workspace/WorkspaceImportCoordinatorTests.cs`.
- Modify `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWorkspaceControllerTests.cs`.
- Modify `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`.

## Scope Notes

- Do not change signal decoding, chart generation, or ScottPlot behavior.
- Do not replace the CSV template editor preview; automatic validation is a lightweight gate for generation.
- Do not scan full 200 MB CSV files. Sample at most 1000 candidate data rows after headers/blank lines.
- Do not accept folders in drag/drop.
- Do not partially apply a multi-file import if any file fails preflight, user replacement confirmation is canceled, or a load fails.

### Task 1: Core CSV/template match validator

**Files:**
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchStatus.cs`
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchIssue.cs`
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchResult.cs`
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchValidator.cs`
- Modify: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvRowParseException.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateMatchValidatorTests.cs`

- [ ] **Step 1: Write failing tests for pass/fail thresholds**

Create `CsvTemplateMatchValidatorTests` with these tests:

```csharp
[Test]
public void PassesWhenNecessaryFieldsAreValidAndSuccessRateAtLeast95Percent()
{
    var csv = WriteUtf8Csv(string.Join(
        Environment.NewLine,
        "time,id,dlc,data",
        Enumerable.Range(0, 95).Select(i => $"{i},0x123,1,11")
            .Concat(Enumerable.Range(0, 5).Select(i => $"{100 + i},BAD,1,11"))));
    var template = RelativeTemplate();

    var result = new CsvTemplateMatchValidator().Validate(csv, template);

    Assert.Multiple(() =>
    {
        Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Passed));
        Assert.That(result.CandidateRows, Is.EqualTo(100));
        Assert.That(result.SuccessfulRows, Is.EqualTo(95));
        Assert.That(result.SuccessRate, Is.EqualTo(0.95d).Within(0.0001));
    });
}

[Test]
public void FailsWhenSuccessRateBelow95Percent()
{
    var csv = WriteUtf8Csv(string.Join(
        Environment.NewLine,
        "time,id,dlc,data",
        Enumerable.Range(0, 94).Select(i => $"{i},0x123,1,11")
            .Concat(Enumerable.Range(0, 6).Select(i => $"{100 + i},BAD,1,11"))));

    var result = new CsvTemplateMatchValidator().Validate(csv, RelativeTemplate());

    Assert.Multiple(() =>
    {
        Assert.That(result.Status, Is.EqualTo(CsvTemplateMatchStatus.Failed));
        Assert.That(result.FailedRows, Is.EqualTo(6));
        Assert.That(result.Issues[0].FieldName, Is.EqualTo("CAN ID"));
    });
}
```

Add tests that no candidate rows fails, missing necessary field mapping fails before reading rows, and only the first 1000 candidate data rows participate.

- [ ] **Step 2: Run the focused tests and verify red**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore --filter FullyQualifiedName~CsvTemplateMatchValidatorTests
```

Expected: FAIL because match validation types do not exist.

- [ ] **Step 3: Implement public match model**

Use this shape:

```csharp
public enum CsvTemplateMatchStatus
{
    NotValidated,
    Validating,
    Passed,
    Failed,
    Canceled
}

public sealed record CsvTemplateMatchIssue(
    string FieldName,
    string Message,
    int Count);

public sealed record CsvTemplateMatchResult(
    CsvTemplateMatchStatus Status,
    int CandidateRows,
    int SuccessfulRows,
    int FailedRows,
    double SuccessRate,
    IReadOnlyList<CsvTemplateMatchIssue> Issues)
{
    public static CsvTemplateMatchResult NotValidated { get; }
    public static CsvTemplateMatchResult Canceled { get; }
    public static CsvTemplateMatchResult Passed(
        int candidateRows,
        int successfulRows,
        IReadOnlyList<CsvTemplateMatchIssue> issues);
    public static CsvTemplateMatchResult Failed(
        int candidateRows,
        int successfulRows,
        int failedRows,
        IReadOnlyList<CsvTemplateMatchIssue> issues);
}
```

`SuccessRate` is `SuccessfulRows / CandidateRows`; when `CandidateRows == 0`, return `Failed` with issue `CSV 数据行: 没有可参与验证的数据行。`.

- [ ] **Step 4: Implement validator with shared parser**

Add:

```csharp
public sealed class CsvTemplateMatchValidator
{
    public CsvTemplateMatchResult Validate(
        string filePath,
        CsvTemplate template,
        int candidateRowLimit = 1000,
        CancellationToken cancellationToken = default);
}
```

Rules:

- `template.Validate()` must run first.
- Header rows are skipped using `template.HeaderRowCount`.
- Blank lines are skipped and not counted as candidate rows.
- Read until `candidateRowLimit` candidate rows or EOF.
- Each candidate row calls `CsvFrameRowParser.Parse(line, template)`.
- `CanFrameKind.Data` is required; remote/error rows count as failed candidate rows.
- Catch `CsvRowParseException` and aggregate by `(FieldName, Message)`.
- Catch `FormatException` and aggregate as `CSV 行`.
- Return top 5 issues by `Count` descending, then `FieldName`, then `Message`.
- Passed only when all required fields are configured and `SuccessRate >= 0.95`.
- Throw `OperationCanceledException` when cancellation is requested.

- [ ] **Step 5: Run Core CSV validator tests**

Expected: `CsvTemplateMatchValidatorTests` PASS.

### Task 2: Workspace CSV validation state and generation gate

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Workspace/MainWorkspaceController.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWorkspaceControllerTests.cs`

- [ ] **Step 1: Write failing controller tests**

Add tests:

```csharp
[Test]
public void CsvLogRequiresPassedTemplateMatchBeforeGeneration()
{
    var controller = new MainWorkspaceController(new StubChartLoader());
    controller.LoadDatabase("sample.dbc", SuccessfulResult());
    controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
    SelectFirstSignal(controller);

    var ex = Assert.ThrowsAsync<InvalidOperationException>(
        () => controller.GenerateAsync());

    Assert.That(ex!.Message, Does.Contain("CSV 模板匹配验证未通过"));
}

[Test]
public void PassedTemplateMatchAllowsCsvGeneration()
{
    var controller = new MainWorkspaceController(new StubChartLoader());
    controller.LoadDatabase("sample.dbc", SuccessfulResult());
    controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
    controller.UpdateCsvTemplateMatch(CsvTemplateMatchResult.Passed(100, 100, Array.Empty<CsvTemplateMatchIssue>()));
    SelectFirstSignal(controller);

    Assert.That(async () => await controller.GenerateAsync(), Throws.Nothing);
}
```

Also add tests that ASC logs do not require CSV validation, and changing CSV log/template invalidates the previous validation result.

- [ ] **Step 2: Run controller tests and verify red**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter FullyQualifiedName~MainWorkspaceControllerTests
```

Expected: FAIL because controller has no CSV match state.

- [ ] **Step 3: Add CSV validation state to controller**

Add:

```csharp
public CsvTemplateMatchResult CsvTemplateMatch { get; private set; } =
    CsvTemplateMatchResult.NotValidated;

public bool RequiresCsvTemplateMatch =>
    LogPath is not null &&
    Path.GetExtension(LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase);

public void UpdateCsvTemplateMatch(CsvTemplateMatchResult result);
public void ResetCsvTemplateMatch();
```

`SetLog()` resets match state to `NotValidated` for CSV and to `Passed` or `NotValidated` for ASC so ASC generation remains unblocked. Use `NotValidated` for ASC display if preferred, but `ValidateGenerationPrerequisites()` must only gate CSV.

- [ ] **Step 4: Gate CSV generation**

In `ValidateGenerationPrerequisites()` add:

```csharp
if (RequiresCsvTemplateMatch &&
    CsvTemplateMatch.Status != CsvTemplateMatchStatus.Passed)
{
    throw new InvalidOperationException("CSV 模板匹配验证未通过，不能生成曲线。");
}
```

- [ ] **Step 5: Run workspace controller tests**

Expected: all `MainWorkspaceControllerTests` PASS.

### Task 3: Unified import preflight

**Files:**
- Create: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportFileType.cs`
- Create: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCandidate.cs`
- Create: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportPreflightResult.cs`
- Create: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportPreflight.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/WorkspaceImportPreflightTests.cs`

- [ ] **Step 1: Write failing preflight tests**

Tests must cover:

```csharp
[Test]
public void AcceptsOneDbcAndOneLog()
{
    var dbc = WriteFile("sample.dbc");
    var asc = WriteFile("sample.asc");

    var result = WorkspaceImportPreflight.Analyze(new[] { dbc, asc });

    Assert.Multiple(() =>
    {
        Assert.That(result.IsAccepted, Is.True);
        Assert.That(result.DatabasePath, Is.EqualTo(dbc));
        Assert.That(result.LogPath, Is.EqualTo(asc));
    });
}

[Test]
public void RejectsUnsupportedFilesWithoutPartialPlan()
{
    var txt = WriteFile("sample.txt");

    var result = WorkspaceImportPreflight.Analyze(new[] { txt });

    Assert.Multiple(() =>
    {
        Assert.That(result.IsAccepted, Is.False);
        Assert.That(result.DatabasePath, Is.Null);
        Assert.That(result.Errors.Single(), Does.Contain("不支持"));
    });
}
```

Add tests for multiple DBC files, multiple log files, directories, missing files, unreadable files where possible, case-insensitive extensions, and empty input.

- [ ] **Step 2: Run preflight tests and verify red**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter FullyQualifiedName~WorkspaceImportPreflightTests
```

Expected: FAIL because import preflight types do not exist.

- [ ] **Step 3: Implement preflight models**

Use:

```csharp
public enum WorkspaceImportFileType
{
    Database,
    Log,
    Unsupported
}

public sealed record WorkspaceImportCandidate(
    string FilePath,
    WorkspaceImportFileType FileType,
    string DisplayName);

public sealed record WorkspaceImportPreflightResult(
    bool IsAccepted,
    string? DatabasePath,
    string? LogPath,
    IReadOnlyList<WorkspaceImportCandidate> Candidates,
    IReadOnlyList<string> Errors);
```

- [ ] **Step 4: Implement `WorkspaceImportPreflight.Analyze()`**

Rules:

- Accept `.dbc` as database.
- Accept `.asc` and `.csv` as log.
- Reject folders and unsupported extensions.
- Reject more than one database or more than one log.
- Check `File.Exists`.
- Check readability by opening `FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)`.
- If any error exists, return no `DatabasePath` and no `LogPath`.
- Keep errors in Chinese and include the filename.

- [ ] **Step 5: Run preflight tests**

Expected: all preflight tests PASS.

### Task 4: Shared import coordinator for buttons and drag/drop

**Files:**
- Create: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCoordinator.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/MainWorkspaceController.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/WorkspaceImportCoordinatorTests.cs`

- [ ] **Step 1: Write failing coordinator tests**

Define fakes for:

```csharp
public interface IWorkspaceReplacementPrompt
{
    bool ConfirmReplacement(IReadOnlyList<string> replacementItems);
}

public interface IWorkspaceTemplateSelector
{
    bool TrySelectTemplate(out CsvTemplate? template, out string? templatePath);
}
```

Tests:

- importing new DBC and ASC applies both;
- importing CSV without template calls selector and applies only if template selected;
- importing CSV with existing template reuses it;
- replacing existing DBC/log calls prompt with Chinese replacement summary;
- canceling replacement preserves previous database/log/template/selection/generated chart;
- DBC parse failure rejects whole import and preserves previous state;
- file button paths and drag/drop paths both call the same `ImportAsync()` entry.

Use an injected `IDbcParser` fake and existing `MainWorkspaceController`.

- [ ] **Step 2: Run coordinator tests and verify red**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter FullyQualifiedName~WorkspaceImportCoordinatorTests
```

Expected: FAIL because coordinator does not exist.

- [ ] **Step 3: Implement coordinator**

Use this public shape:

```csharp
public sealed class WorkspaceImportCoordinator
{
    public WorkspaceImportCoordinator(
        MainWorkspaceController controller,
        IDbcParser dbcParser,
        IWorkspaceTemplateSelector templateSelector,
        IWorkspaceReplacementPrompt replacementPrompt);

    public Task<WorkspaceOperationResult> ImportAsync(
        IEnumerable<string> filePaths,
        CancellationToken cancellationToken = default);
}
```

Implementation sequence:

1. Run `WorkspaceImportPreflight.Analyze(filePaths)`.
2. If rejected, return `WorkspaceOperationResult.Failure(string.Join(Environment.NewLine, errors))`.
3. Build replacement summary if `DatabasePath` or `LogPath` would replace existing same type.
4. If prompt returns false, return `WorkspaceOperationResult.Canceled("已取消替换。")`.
5. For CSV log, use existing controller template if present, otherwise call selector.
6. Parse DBC before mutating controller; if parse fails, return failure and mutate nothing.
7. If all required input is ready, apply DBC then log.
8. Clear generated chart through controller state already triggered by `LoadDatabase` and `SetLog`.
9. Return success with warning count if DBC has warnings.

If `WorkspaceOperationResult` lacks a canceled state, add one with `IsCanceled` and keep existing success/failure behavior backward-compatible.

- [ ] **Step 4: Run coordinator tests**

Expected: all coordinator tests PASS.

### Task 5: Automatic CSV/template match validation service

**Files:**
- Create: `code/src/CanDataAnalyse.App/Workspace/CsvTemplateMatchService.cs`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/CsvTemplateMatchServiceTests.cs`

- [ ] **Step 1: Write failing service tests**

Cover:

- starts validation when controller has CSV log and template;
- reports `Validating` immediately;
- updates controller to `Passed` or `Failed`;
- cancel sets state to `Canceled`;
- new validation cancels previous validation;
- ASC log does not start CSV validation.

Use a fake validator delegate:

```csharp
new CsvTemplateMatchService(
    controller,
    (path, template, token) =>
    {
        token.ThrowIfCancellationRequested();
        return CsvTemplateMatchResult.Passed(10, 10, Array.Empty<CsvTemplateMatchIssue>());
    });
```

- [ ] **Step 2: Run service tests and verify red**

Expected: FAIL because service does not exist.

- [ ] **Step 3: Implement service**

Use:

```csharp
public sealed class CsvTemplateMatchService : IDisposable
{
    public event EventHandler<CsvTemplateMatchResult>? MatchChanged;

    public void StartIfNeeded();
    public void Cancel();
    public void Dispose();
}
```

It reads `MainWorkspaceController.LogPath`, `CsvTemplate`, and `RequiresCsvTemplateMatch`; runs the Core validator on a background task; updates controller through `UpdateCsvTemplateMatch`; catches `OperationCanceledException` as `Canceled`; catches IO/template exceptions as `Failed` with one issue.

- [ ] **Step 4: Wire status text and buttons**

In XAML add a compact status row in the bottom status area:

- text block `CsvMatchStatusText`;
- buttons `ValidateCsvTemplateButton`, `ChangeCsvTemplateButton`, `EditCsvTemplateButton`.

Button behavior:

- Revalidate starts the service again.
- Change template opens existing template selector.
- Edit template opens existing editor.

Disable `GenerateChartButton` when `_controller.RequiresCsvTemplateMatch` and match status is not `Passed`.

- [ ] **Step 5: Run App workspace tests**

Expected: service tests and existing workspace tests PASS.

### Task 6: Drag/drop UI and shared import wiring

**Files:**
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Modify: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`

- [ ] **Step 1: Write failing layout tests**

Add tests that:

- main window `AllowDrop` is true;
- drag overlay exists and starts collapsed;
- overlay includes accepted/rejected status text and file list text;
- `OpenDbc_Click`, `OpenLog_Click`, and drop handler call a shared private `ImportFilesAsync` method.

Use reflection to assert private method existence:

```csharp
Assert.That(
    typeof(MainWindow).GetMethod(
        "ImportFilesAsync",
        BindingFlags.Instance | BindingFlags.NonPublic),
    Is.Not.Null);
```

- [ ] **Step 2: Run layout tests and verify red**

Expected: FAIL because drag/drop UI and shared import method are absent.

- [ ] **Step 3: Add overlay XAML**

Set `AllowDrop="True"` on `Window`. Add handlers:

```xml
PreviewDragEnter="MainWindow_PreviewDragEnter"
PreviewDragOver="MainWindow_PreviewDragOver"
PreviewDragLeave="MainWindow_PreviewDragLeave"
Drop="MainWindow_Drop"
```

Wrap existing `DockPanel` in a root `Grid` and add top-level overlay:

```xml
<Border x:Name="DragImportOverlay"
        Visibility="Collapsed"
        Background="#CC0F172A"
        Panel.ZIndex="10">
    <StackPanel HorizontalAlignment="Center" VerticalAlignment="Center">
        <TextBlock x:Name="DragImportStatusText" />
        <TextBlock x:Name="DragImportFileListText" />
    </StackPanel>
</Border>
```

- [ ] **Step 4: Replace button-specific loading with shared import**

Create:

```csharp
private Task ImportFilesAsync(IEnumerable<string> filePaths);
```

`OpenDbc_Click` and `OpenLog_Click` only show their file dialogs, then call `ImportFilesAsync`. Drop handler extracts `DataFormats.FileDrop`, shows overlay status during hover using `WorkspaceImportPreflight.Analyze`, and calls the same method on drop.

- [ ] **Step 5: Implement drag hover behavior**

On drag enter/over:

- if no file drop data, hide overlay and set `Effects = DragDropEffects.None`;
- otherwise preflight paths;
- show accepted/rejected text;
- set effects to copy only if accepted.

On leave/drop completion:

- collapse overlay immediately.

- [ ] **Step 6: Run layout and coordinator tests**

Expected: all focused App tests PASS.

### Task 7: End-to-end acceptance and cleanup

**Files:**
- Verify all files touched above.

- [ ] **Step 1: Run focused Core CSV tests**

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~CsvTemplateMatchValidatorTests|FullyQualifiedName~CsvPreviewParserTests|FullyQualifiedName~CsvLogFrameParserTests"
```

Expected: all focused Core CSV tests PASS.

- [ ] **Step 2: Run focused App import tests**

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~WorkspaceImport|FullyQualifiedName~CsvTemplateMatchService|FullyQualifiedName~MainWindowLayout|FullyQualifiedName~MainWorkspaceController"
```

Expected: all focused App import and workspace tests PASS.

- [ ] **Step 3: Run full build and tests**

```powershell
dotnet build code/CANDataAnalyse.sln --no-restore
dotnet test code/CANDataAnalyse.sln --no-build
git diff --check
```

Expected: build succeeds with 0 errors; tests pass; whitespace check is clean.

- [ ] **Step 4: Manual WPF acceptance**

Launch:

```powershell
Start-Process -FilePath 'D:\aTemporaryProject\CANDataAnalyse\code\src\CanDataAnalyse.App\bin\Debug\net8.0-windows10.0.19041.0\CanDataAnalyse.App.exe'
```

Verify:

1. Drag one DBC and one ASC together: both load or both reject.
2. Drag one DBC and one CSV together: template selection/validation flow runs.
3. Drag unsupported file, two DBC files, and two log files: entire drop is rejected and current state stays unchanged.
4. Drag replacement DBC/log over existing state: cancel preserves old state; confirm replaces.
5. CSV/template validation shows validating/pass/fail/canceled states.
6. Failed or canceled CSV validation disables Generate.
7. Passed validation enables Generate once DBC and signals are ready.
8. Button-based import and drag/drop produce the same state and messages.

- [ ] **Step 5: Leave implementation uncommitted until review**

Do not commit implementation code until milestone 9 review passes. Keep this branch local and do not push GitHub.

## Plan Self-Review

- Requirement coverage: CSV automatic validation, validation gate, validation cancellation, drag/drop combinations, replacement confirmation, unified button/drop preflight, and 200 MB sampling boundary are mapped to Tasks 1-7.
- Scope boundary: no chart, signal decoding, or export behavior changes are included.
- Type consistency: Core match result/status types are used by controller, service, and UI tasks; import preflight result is used by coordinator and drag overlay.
