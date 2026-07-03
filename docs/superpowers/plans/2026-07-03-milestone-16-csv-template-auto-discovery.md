# Milestone 16 CSV Compatibility and Template Auto-Discovery Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Extend CSV templates with strict text aliases and custom time formats, then automatically discover, score, and select matching templates when a CSV log is loaded.

**Architecture:** Keep `CsvFrameRowParser` as the single row-conversion implementation used by preview, validation, formal parsing, and live following. Add immutable mapping types to `CsvTemplate`, introduce a cheap structural preflight before the existing 1000-row validator, and coordinate automatic discovery through one cancelable App-layer service with stale-result protection. MainWindow consumes discovery state and never implements parsing or ranking itself.

**Tech Stack:** .NET 8, WPF, `System.Text.Json`, existing CSV streaming parsers, NUnit, existing localization resources.

---

## Baseline and Version Management

- Requirements baseline: commit `7b97e82` and `input/CAN数据分析上位机_需求与里程碑.md` sections “里程碑 16” and `13.11`.
- The temporary USBCAN-specific parser/template patch from 2026-07-02 is intentionally reverted. M16 must implement the general template-driven solution instead.
- Finish and commit the current M15 implementation before M16 production coding.
- Merge the accepted M15 branch to local `master`, then create `codex/milestone-16-csv-template-auto-discovery`.
- Commit this plan separately as `milestone 16: define csv template auto discovery plan`.
- Do not push GitHub. Do not commit M16 implementation before review.

## File Structure

Create:

- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvFrameTextMappings.cs`: immutable standard/extended/data/remote/error alias sets and conflict validation.
- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTimestampPatternValidator.cs`: strict custom pattern and sample-value validation.
- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateStructurePreflight.cs`: bounded encoding/delimiter/column/header precheck.
- `code/src/CanDataAnalyse.App/Workspace/CsvTemplateDiscoveryService.cs`: cancelable directory scan, validation, scoring, ranking, and stale-run suppression.
- `code/src/CanDataAnalyse.App/Workspace/CsvTemplateDiscoveryModels.cs`: discovery status, candidate result, progress, tie, and diagnostic models.
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateCandidateSelectionWindow.xaml`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateCandidateSelectionWindow.xaml.cs`
- `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvFrameTextMappingsTests.cs`
- `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTimestampPatternValidatorTests.cs`
- `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateStructurePreflightTests.cs`
- `code/tests/CanDataAnalyse.App.Tests/Workspace/CsvTemplateDiscoveryServiceTests.cs`

Modify:

- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplate.cs`
- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateSerializer.cs`
- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvFrameRowParser.cs`
- `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchValidator.cs`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateLibrary.cs`
- `code/src/CanDataAnalyse.App/Workspace/MainWorkspaceController.cs`
- `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCoordinator.cs`
- `code/src/CanDataAnalyse.App/MainWindow.xaml`
- `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`
- `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`
- existing CSV, Workspace, layout, and localization tests.

## Task 1: Template Alias Model and Backward-Compatible Serialization

**Files:**
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvFrameTextMappings.cs`
- Modify: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplate.cs`
- Modify: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateSerializer.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvFrameTextMappingsTests.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateSerializerTests.cs`

- [ ] **Step 1: Write failing default, round-trip, and conflict tests**

```csharp
[Test]
public void LegacyTemplateGetsDefaultFrameAliases()
{
    var template = new CsvTemplateSerializer().Load(WriteLegacyTemplateJson());

    Assert.Multiple(() =>
    {
        Assert.That(template.EffectiveFrameTextMappings.ParseFormat("standard"),
            Is.EqualTo(CanFrameFormat.Standard));
        Assert.That(template.EffectiveFrameTextMappings.ParseFormat("EXTEND"),
            Is.EqualTo(CanFrameFormat.Extended));
        Assert.That(template.EffectiveFrameTextMappings.ParseKind("data"),
            Is.EqualTo(CanFrameKind.Data));
    });
}

[Test]
public void AliasCannotMapToTwoTargets()
{
    var mappings = CsvFrameTextMappings.Default with
    {
        StandardFrameAliases = ["frame"],
        ExtendedFrameAliases = [" FRAME "]
    };

    Assert.That(
        () => mappings.Validate(),
        Throws.TypeOf<CsvTemplateValidationException>()
            .With.Message.Contains("frame"));
}
```

- [ ] **Step 2: Run the focused tests and verify RED**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.Core.Tests/CanDataAnalyse.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~CsvFrameTextMappingsTests|FullyQualifiedName~CsvTemplateSerializerTests"
```

Expected: compilation fails because mappings and `EffectiveFrameTextMappings` do not exist.

- [ ] **Step 3: Implement immutable alias sets**

Use five lists:

```csharp
public sealed record CsvFrameTextMappings(
    IReadOnlyList<string> StandardFrameAliases,
    IReadOnlyList<string> ExtendedFrameAliases,
    IReadOnlyList<string> DataFrameAliases,
    IReadOnlyList<string> RemoteFrameAliases,
    IReadOnlyList<string> ErrorFrameAliases)
{
    public static CsvFrameTextMappings Default { get; } = new(
        ["标准帧", "standard", "std"],
        ["扩展帧", "extended", "extend", "ext"],
        ["数据帧", "data"],
        ["远程帧", "remote", "rtr"],
        ["错误帧", "error"]);
}
```

Normalize aliases with `Trim()` and `StringComparer.OrdinalIgnoreCase`. Reject empty aliases and aliases assigned to more than one target. Do not use substring matching.

- [ ] **Step 4: Extend `CsvTemplate` without breaking existing files**

Append an optional constructor property:

```csharp
CsvFrameTextMappings? FrameTextMappings = null
```

Expose:

```csharp
public CsvFrameTextMappings EffectiveFrameTextMappings =>
    FrameTextMappings ?? CsvFrameTextMappings.Default;
```

Call `EffectiveFrameTextMappings.Validate()` from `CsvTemplate.Validate()`. Existing `.cantemplate` files without the property must continue to load.

- [ ] **Step 5: Run focused tests and verify GREEN**

- [ ] **Step 6: Commit the model batch**

```powershell
git add code/src/CanDataAnalyse.Core/CsvTemplates code/tests/CanDataAnalyse.Core.Tests/CsvTemplates
git commit -m "milestone 16: add csv frame text mappings"
```

## Task 2: Shared Alias Parsing and Strict Custom Time Format

**Files:**
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTimestampPatternValidator.cs`
- Modify: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvFrameRowParser.cs`
- Modify: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplate.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvPreviewParserTests.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTimestampPatternValidatorTests.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/LogParsing/CsvLogFrameParserTests.cs`

- [ ] **Step 1: Write failing tests for aliases and strict patterns**

Cover:

```csharp
[TestCase(" extend ", CanFrameFormat.Extended)]
[TestCase("STD", CanFrameFormat.Standard)]
public void PreviewUsesTemplateFrameFormatAliases(
    string sourceValue,
    CanFrameFormat expected)
```

```csharp
[Test]
public void PreviewUsesCustomFrameKindAliasesForRemoteAndErrorRows()
```

```csharp
[Test]
public void CustomTimestampPatternDoesNotFallBackToFuzzyParsing()
```

```csharp
[Test]
public void PreviewAndFormalParserProduceSameFrameForCustomMappings()
```

- [ ] **Step 2: Verify RED with CSV parser test filters**

- [ ] **Step 3: Route frame text through template mappings**

Change parser signatures to:

```csharp
private static CanFrameFormat ParseFrameFormat(
    string? value,
    uint id,
    CsvFrameTextMappings mappings)

private static CanFrameKind ParseFrameKind(
    string? value,
    CsvFrameTextMappings mappings)
```

Unknown nonempty values must throw `CsvRowParseException` with the field and original value. Missing format still infers from ID; missing kind still defaults to data.

- [ ] **Step 4: Implement strict pattern validation**

`CsvTimestampPatternValidator.Validate(format, pattern, sample)` must:

- require a nonempty pattern only when the user selects custom parsing;
- call the same exact parse path used by `CsvFrameRowParser`;
- reject invalid .NET format strings;
- reject a sample that does not match;
- never fall back to `DateTime.TryParse` or `TimeSpan.TryParse` when a pattern is present.

Keep existing relative number, Unix timestamp, unit conversion, and preset formats unchanged.

- [ ] **Step 5: Verify GREEN and commit**

```powershell
git commit -m "milestone 16: support strict csv text and time mappings"
```

## Task 3: Structure Preflight and Match Scoring

**Files:**
- Create: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateStructurePreflight.cs`
- Modify: `code/src/CanDataAnalyse.Core/CsvTemplates/CsvTemplateMatchValidator.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateStructurePreflightTests.cs`
- Test: `code/tests/CanDataAnalyse.Core.Tests/CsvTemplates/CsvTemplateMatchValidatorTests.cs`

- [ ] **Step 1: Write failing preflight tests**

Test valid structure and rejection for wrong encoding, delimiter, insufficient columns, excessive header rows, and required mappings beyond available columns.

- [ ] **Step 2: Implement bounded preflight**

Read only enough data to skip configured headers and locate the first nonblank candidate row. Decode with the template encoding, parse with `CsvRecordReader`, and compare field count against the largest required configured column. Return a structured result:

```csharp
public sealed record CsvTemplateStructurePreflightResult(
    bool IsCompatible,
    int DetectedColumnCount,
    string? FailureReason);
```

Do not scan the full file.

- [ ] **Step 3: Write failing validator tests for non-data frames**

Assert successfully parsed remote and error frames count as successful match rows, although formal generation still skips them.

- [ ] **Step 4: Update validator scoring**

Remove the current rejection:

```csharp
if (row.Kind != CanFrameKind.Data) { ... continue; }
```

Any row fully parsed by the template increments `successfulRows`. Preserve the 95% threshold, maximum 1000 candidate rows, cancellation, issue aggregation, and no-data failure.

- [ ] **Step 5: Verify GREEN and commit**

```powershell
git commit -m "milestone 16: add csv structure preflight and scoring"
```

## Task 4: Cancelable Template Discovery and Deterministic Ranking

**Files:**
- Create: `code/src/CanDataAnalyse.App/Workspace/CsvTemplateDiscoveryModels.cs`
- Create: `code/src/CanDataAnalyse.App/Workspace/CsvTemplateDiscoveryService.cs`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateLibrary.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/CsvTemplateDiscoveryServiceTests.cs`

- [ ] **Step 1: Define failing service tests**

Cover:

- unique best result;
- lower score loses;
- equal rate but more successful rows wins;
- exact score and successful-row tie returns `ChoiceRequired`;
- below 95% returns `NoMatch`;
- malformed template is recorded and other templates continue;
- cancellation returns `Canceled`;
- a stale earlier run cannot publish after a newer run starts.

- [ ] **Step 2: Define discovery models**

```csharp
public enum CsvTemplateDiscoveryStatus
{
    Idle,
    Searching,
    Matched,
    ChoiceRequired,
    NoMatch,
    Canceled
}

public sealed record CsvTemplateCandidateResult(
    string TemplatePath,
    string TemplateName,
    CsvTemplate? Template,
    bool PassedStructurePreflight,
    CsvTemplateMatchResult? Match,
    string? FailureReason);
```

`CsvTemplateDiscoveryResult` carries status, selected candidate, tied candidates, all diagnostics, completed/total candidate counts, and current candidate name.

- [ ] **Step 3: Implement one orchestration service**

The service must:

1. enumerate only top-level `Templates/*.cantemplate`;
2. record load failures instead of throwing globally;
3. run structure preflight before sampling;
4. validate at most 1000 candidate rows;
5. retain only candidates with passed match results;
6. order by success rate descending, then successful rows descending;
7. return a tie instead of sorting by filename;
8. use cancellation plus monotonically increasing run ID before publishing.

- [ ] **Step 4: Verify GREEN and commit**

```powershell
git commit -m "milestone 16: add csv template discovery service"
```

## Task 5: Workspace State and Import Flow

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Workspace/MainWorkspaceController.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCoordinator.cs`
- Modify or replace: `code/src/CanDataAnalyse.App/Workspace/CsvTemplateMatchService.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWorkspaceControllerTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/WorkspaceImportCoordinatorTests.cs`

- [ ] **Step 1: Write failing state-transition tests**

Verify:

- importing CSV no longer immediately forces manual template selection;
- CSV load sets discovery state to searching and disables generation;
- unique auto match installs template and passed match atomically;
- cancel/no-match keeps CSV but leaves generation blocked;
- manual template selection validates only that template and overrides automatic state;
- changing CSV or template library revision invalidates old discovery;
- ASC flow is unchanged.

- [ ] **Step 2: Add controller state**

Add:

```csharp
public CsvTemplateDiscoveryResult CsvTemplateDiscovery { get; private set; }
public bool IsCsvTemplateResolutionBusy =>
    CsvTemplateDiscovery.Status == CsvTemplateDiscoveryStatus.Searching;
```

Expose explicit methods:

```csharp
BeginCsvTemplateDiscovery()
ApplyCsvTemplateDiscoveryResult(result, expectedWorkspaceRevision)
ApplyManualCsvTemplate(template, path)
CancelCsvTemplateDiscovery()
```

Only matching workspace revisions may mutate current template/match state.

- [ ] **Step 3: Remove forced selector from CSV import**

`WorkspaceImportCoordinator.ImportAsync()` must load the CSV path with a null template when no current valid manual template applies. MainWindow then starts discovery. Keep `IWorkspaceTemplateSelector` for explicit manual selection only.

- [ ] **Step 4: Verify Workspace tests and commit**

```powershell
git commit -m "milestone 16: integrate automatic csv template resolution"
```

## Task 6: Template Editor Mapping and Time Validation UI

**Files:**
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml.cs`
- Modify: both localization dictionaries
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizedWindowTests.cs`

- [ ] **Step 1: Write failing editor tests**

Assert the editor exposes:

- five alias inputs;
- conflict validation;
- custom pattern input;
- sample timestamp input;
- immediate valid/invalid result;
- preservation of unsaved values across language switching.

- [ ] **Step 2: Add compact mapping controls**

Use one comma-separated alias input per target value under frame format/type sections. Parse to trimmed nonempty aliases on save. Display inline red validation for conflicts; do not save invalid templates.

- [ ] **Step 3: Add custom time sample validation**

Place pattern and sample fields together. Revalidate when timestamp type, pattern, or sample changes. Show localized success/failure text. Keep the pattern optional for existing fuzzy date/time modes; when a custom pattern is present, parsing is strict.

- [ ] **Step 4: Add bilingual resources and tests**

Add identical keys to Chinese and English dictionaries for mapping labels, examples, conflict messages, discovery state, progress, no-match, tie selection, and diagnostics.

- [ ] **Step 5: Verify editor/localization tests and commit**

```powershell
git commit -m "milestone 16: extend csv template editor"
```

## Task 7: Main Window Discovery UI and Tie Selection

**Files:**
- Create: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateCandidateSelectionWindow.xaml`
- Create: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateCandidateSelectionWindow.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Modify: both localization dictionaries
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/CsvTemplateMatchServiceTests.cs`

- [ ] **Step 1: Write failing UI/state tests**

Verify searching progress, cancel availability, unique auto match text, no-match actions, tie dialog columns, manual override, and generation disabled while unresolved.

- [ ] **Step 2: Connect discovery after both import routes**

File-button and drag/drop imports must call the same `StartCsvTemplateDiscovery()` method. It starts background discovery, captures workspace revision, and updates UI only for the current run.

- [ ] **Step 3: Render states without blocking popups**

- `Searching`: “正在寻找匹配模板：{current} ({completed}/{total})”, cancel enabled.
- `Matched`: template name, success rate, sampled rows; no popup.
- `ChoiceRequired`: open candidate choice window once.
- `NoMatch`: show notification plus existing edit/manual-select buttons.
- `Canceled`: keep CSV, show unresolved state, generation disabled.

- [ ] **Step 4: Re-run after template library changes**

When the editor saves or updates a template and a CSV is loaded, invalidate the previous result and restart discovery. Manual selection remains explicit and validates only the chosen template.

- [ ] **Step 5: Verify UI tests and commit**

```powershell
git commit -m "milestone 16: add csv template discovery ui"
```

## Task 8: Acceptance, Performance, and Regression

**Files:**
- Modify: relevant Core/App tests.
- Add test fixtures under `assets/csv-compatibility/` only when redistribution is permitted; otherwise use generated deterministic fixtures.

- [ ] **Step 1: Add end-to-end fixtures**

Cover comma/semicolon delimiters, header variants, single/multi-column Data, alias casing/whitespace/conflicts/unknowns, full date/time and time-of-day custom patterns, remote/error frames, invalid templates, unique/tied/no matches, manual override, and both import routes.

- [ ] **Step 2: Add the supplied USBCAN dialect as a deterministic generated fixture**

Represent its 21-column structure, bracketed date/time through an explicit custom pattern, `extend`, `data`, prefixed CAN ID, and spaced Data. The compatibility must come from the template mappings and pattern, not hard-coded vendor branches in `CsvFrameRowParser`.

- [ ] **Step 3: Add a large-file discovery test**

Generate a sparse approximately 200 MB CSV and multiple templates. Assert cancellation stops work, memory remains streaming/bounded, and progress advances without requiring the full file in memory. Do not enforce a fixed seconds threshold.

- [ ] **Step 4: Run complete verification**

```powershell
dotnet test D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
dotnet build D:\aTemporaryProject\CANDataAnalyse\code\CANDataAnalyse.sln --no-restore
& 'D:\software\Git\cmd\git.exe' -c safe.directory='D:/aTemporaryProject/CANDataAnalyse' diff --check
```

Expected:

- all Core/App tests pass;
- build has 0 errors;
- no whitespace errors;
- no M15 localization regressions;
- ASC import and parsing remain unchanged.

- [ ] **Step 5: Manual acceptance**

1. Place several valid and invalid templates in the application-root `Templates` folder.
2. Open and drag/drop CSV files with unique, tied, and no matching templates.
3. Confirm cancel, manual override, editor-save re-search, bilingual status, and generation gating.
4. Validate the supplied 21-column CSV using a user-defined template with aliases `extend` and `data` plus its explicit bracketed timestamp pattern.
5. Confirm remote/error rows count toward template matching but do not produce signal curves.

## Non-Goals

- No vendor-specific parser branches or hard-coded filename/header recognition.
- No recursive directory search and no arbitrary external template folders.
- No CAN FD support.
- No ASC behavior changes.
- No fuzzy substring matching for frame descriptions.
- No automatic selection when the top score and successful-row count are exactly tied.
